using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AXamlIDE.Models;
using AXamlIDE.Services.Publishing;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AXamlIDE.ViewModels;

/// <summary>Keystore passwords typed since the IDE started, by keystore path. In memory only: never written anywhere.</summary>
public sealed class AndroidPasswordMemory
{
    private readonly Dictionary<string, AndroidKeyPasswords> _passwords = new(StringComparer.Ordinal);

    public AndroidKeyPasswords? Find(string keyStorePath) => _passwords.GetValueOrDefault(keyStorePath);

    public void Remember(string keyStorePath, AndroidKeyPasswords passwords) => _passwords[keyStorePath] = passwords;
}

/// <summary>A package choice as the drop-down shows it.</summary>
public sealed record AndroidPackageChoice(AndroidPackageKind Kind)
{
    public override string ToString() => AndroidPublish.DisplayName(Kind);
}

/// <summary>
/// An Android profile's own settings (Views/AndroidSigningView, in the Publish wizard and Profile settings):
///
///   Package    [APK (.apk) v]
///   Keystore   [/home/me/keys/app.keystore] [Browse...] [New key...]
///   Key alias  [app]
/// </summary>
public sealed partial class AndroidSigningViewModel : ObservableObject
{
    private readonly string _projectPath;
    private readonly AndroidPasswordMemory _passwords;

    public AndroidSigningViewModel(string projectPath, AndroidPackaging? packaging, AndroidPasswordMemory passwords)
    {
        _projectPath = projectPath;
        _passwords = passwords;
        Package = Packages.First(choice => choice.Kind == (packaging?.Kind ?? AndroidPackageKind.Apk));
        KeyStore = packaging?.KeyStore ?? "";
        KeyAlias = packaging?.KeyAlias ?? "";
    }

    public IReadOnlyList<AndroidPackageChoice> Packages { get; } = [.. Enum.GetValues<AndroidPackageKind>().Select(kind => new AndroidPackageChoice(kind))];

    public string AppName => Path.GetFileNameWithoutExtension(_projectPath);

    [ObservableProperty] public partial AndroidPackageChoice Package { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error))]
    public partial string KeyStore { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error))]
    public partial string KeyAlias { get; set; }

    /// <summary>What's still missing, or "".</summary>
    public string Error => AndroidPublish.KeyStorePath(_projectPath, KeyStore) is var path && path.Length == 0 ? "Choose the keystore to sign with, or make a new key."
        : !File.Exists(path) ? "That keystore doesn't exist."
        : KeyAlias.Trim().Length == 0 ? "Enter the key's alias."
        : "";

    public AndroidPackaging Packaging => new(Package.Kind, KeyStore.Trim(), KeyAlias.Trim());

    /// <summary>Fill in a key just made, and remember its password so the first publish doesn't ask for it again.</summary>
    public void UseNewKey(NewAndroidKey key)
    {
        KeyStore = key.KeyStore;
        KeyAlias = key.Alias;
        _passwords.Remember(key.KeyStore, new AndroidKeyPasswords(key.Password, key.Password));
    }
}
