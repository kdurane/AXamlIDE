using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AXamlIDE.Services.Publishing;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AXamlIDE.ViewModels;

/// <summary>A key made by the New signing key dialog.</summary>
public sealed record NewAndroidKey(string KeyStore, string Alias, string Password);

/// <summary>
/// New signing key (Views/NewAndroidKeyWindow): a keystore file with one key in it. Raises <see cref="Done"/> once
/// keytool has made it.
/// </summary>
public sealed partial class NewAndroidKeyViewModel : ObservableObject
{
    private readonly CancellationTokenSource _closed = new();

    public NewAndroidKeyViewModel(string appName)
    {
        var name = appName.EndsWith(".Android", StringComparison.OrdinalIgnoreCase) ? appName[..^".Android".Length] : appName;
        // The home folder, not the project's: a key in the repository gets committed.
        KeyStore = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AndroidKeys", name + ".keystore");
        Alias = name.ToLowerInvariant();
        Owner = name;
    }

    public event Action<NewAndroidKey>? Done;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Problem))]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    public partial string KeyStore { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Problem))]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    public partial string Alias { get; set; }

    /// <summary>The name in the key's certificate (a person or company).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Problem))]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    public partial string Owner { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Problem))]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    public partial string Password { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Problem))]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    public partial string ConfirmPassword { get; set; } = "";

    /// <summary>What keytool said went wrong, or "".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Problem))]
    public partial string Failure { get; set; } = "";

    /// <summary>What's still to fill in, or the last failure.</summary>
    public string Problem => Missing.Length > 0 ? Missing : Failure;

    private string Missing =>
        !Path.IsPathFullyQualified(KeyStore.Trim()) ? "Enter the full path of the file to make."
        : File.Exists(KeyStore.Trim()) ? "That file already exists. Choose another name, so no key is lost."
        : Alias.Trim().Length == 0 ? "Enter an alias for the key."
        : Owner.Trim().Length == 0 ? "Enter your name or company."
        : Password.Length < AndroidKeyTool.MinimumPasswordLength ? $"The password needs at least {AndroidKeyTool.MinimumPasswordLength} characters."
        : Password != ConfirmPassword ? "The passwords don't match."
        : "";

    private bool CanCreate() => Missing.Length == 0;

    [RelayCommand(CanExecute = nameof(CanCreate))]
    private async Task CreateAsync()
    {
        var key = new NewAndroidKey(KeyStore.Trim(), Alias.Trim(), Password);
        var owner = Owner;
        Failure = "";
        try
        {
            var error = await Task.Run(() => AndroidKeyTool.Find().CreateAsync(key.KeyStore, key.Alias, key.Password, owner, _closed.Token));
            if (error is null)
                Done?.Invoke(key);
            else
                Failure = error;
        }
        catch (OperationCanceledException)
        {
            // The dialog was closed.
        }
    }

    public void Cancel() => _closed.Cancel();
}
