using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AXamlIDE.Models;
using AXamlIDE.Services.Publishing;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AXamlIDE.ViewModels;

/// <summary>
/// What an Android publish asks each time (Views/AndroidPublishWindow):
///
///   Version name [1.2]    Version code [7] [+1]
///   Keystore password [****]   [ ] The key has its own password [****]
///
/// Publish checks the passwords with keytool first, so a typo shows here and not after minutes of building.
/// </summary>
public sealed partial class AndroidPublishViewModel : ObservableObject
{
    private readonly string _projectPath;
    private readonly PublishProfile _profile;
    private readonly AndroidPackaging _packaging;
    private readonly AndroidPasswordMemory _passwords;
    private readonly string _keyStorePath;
    private readonly CancellationTokenSource _closed = new();
    private AndroidVersionInfo? _version;

    public AndroidPublishViewModel(string projectPath, PublishProfile profile, AndroidPasswordMemory passwords)
    {
        _projectPath = projectPath;
        _profile = profile;
        _packaging = profile.Android ?? throw new ArgumentException("Not an Android profile.", nameof(profile));
        _passwords = passwords;
        _keyStorePath = AndroidPublish.KeyStorePath(projectPath, _packaging.KeyStore);
        if (passwords.Find(_keyStorePath) is { } known)
        {
            StorePassword = known.Store;
            HasKeyPassword = known.Key != known.Store;
            KeyPassword = HasKeyPassword ? known.Key : "";
        }
    }

    /// <summary>The passwords are right: <see cref="Result"/> is set.</summary>
    public event Action? Accepted;

    public AndroidPublishInput? Result { get; private set; }

    public string Heading => $"{Path.GetFileNameWithoutExtension(_projectPath)}: {AndroidPublish.DisplayName(_packaging.Kind)}";
    public string KeyText => _keyStorePath.Length == 0 ? "No key chosen yet" : $"{_packaging.KeyAlias} in {_keyStorePath}";

    /// <summary>The project's version is still being read.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PublishCommand))]
    public partial bool IsLoading { get; set; } = true;

    [ObservableProperty] public partial string VersionName { get; set; } = "";
    [ObservableProperty] public partial string VersionCode { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(IncreaseCodeCommand))]
    public partial bool CanEditVersion { get; set; }

    /// <summary>What the code is for, or why the version can't be changed here.</summary>
    [ObservableProperty] public partial string VersionHint { get; set; } = CodeHint;

    private const string CodeHint = "Use a higher version code for each release: Android won't install an update with a lower one.";

    [ObservableProperty] public partial string StorePassword { get; set; } = "";
    [ObservableProperty] public partial bool HasKeyPassword { get; set; }
    [ObservableProperty] public partial string KeyPassword { get; set; } = "";

    [ObservableProperty] public partial string Error { get; set; } = "";

    public async Task LoadAsync()
    {
        try
        {
            _version = await Task.Run(() => AndroidVersionFile.ReadAsync(_projectPath, _profile, _closed.Token));
            VersionName = _version.Name;
            VersionCode = _version.Code;
            CanEditVersion = _version.ReadOnlyReason is null;
            VersionHint = _version.ReadOnlyReason ?? CodeHint;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            VersionHint = $"Couldn't read the version: {ex.Message}";
        }
        IsLoading = false;
    }

    [RelayCommand(CanExecute = nameof(CanEditVersion))]
    private void IncreaseCode()
    {
        if (ParseCode() is { } code and < int.MaxValue)
            VersionCode = (code + 1).ToString(CultureInfo.InvariantCulture);
    }

    private bool CanPublish() => !IsLoading;

    [RelayCommand(CanExecute = nameof(CanPublish))]
    private async Task PublishAsync()
    {
        Error = Validate();
        if (Error.Length > 0)
            return;

        var typed = new AndroidKeyPasswords(StorePassword, HasKeyPassword ? KeyPassword : StorePassword);
        AndroidKeyCheck check;
        try
        {
            check = await Task.Run(() => AndroidKeyTool.Find().CheckAsync(_keyStorePath, _packaging.KeyAlias, typed, _closed.Token));
        }
        catch (OperationCanceledException)
        {
            return;   // the dialog was closed
        }
        if (check.Error is not null || check.Passwords is not { } passwords)
        {
            Error = check.Error ?? "";
            return;
        }

        _passwords.Remember(_keyStorePath, passwords);
        var changed = CanEditVersion && (VersionName.Trim() != _version?.Name || VersionCode.Trim() != _version?.Code);
        Result = new AndroidPublishInput(passwords, changed ? new AndroidAppVersion(VersionName.Trim(), ParseCode()!.Value) : null);
        Accepted?.Invoke();
    }

    private string Validate()
        => _keyStorePath.Length == 0 ? "Choose a signing key first: Show all settings on the Publish page."
            : !File.Exists(_keyStorePath) ? $"The keystore {_keyStorePath} doesn't exist."
            : CanEditVersion && VersionName.Trim().Length == 0 ? "Enter the version name."
            : CanEditVersion && ParseCode() is not > 0 ? "The version code has to be a whole number, 1 or more."
            : StorePassword.Length == 0 ? "Enter the keystore password."
            : HasKeyPassword && KeyPassword.Length == 0 ? "Enter the key password."
            : "";

    private int? ParseCode()
        => int.TryParse(VersionCode.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var code) ? code : null;

    public void Cancel() => _closed.Cancel();
}
