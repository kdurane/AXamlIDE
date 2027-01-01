using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AXamlIDE.Services.Publishing;
using AXamlIDE.Services.Running;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AXamlIDE.ViewModels;

/// <summary>One entry on the wizard's first page: a publish target, or Import Profile (no target).</summary>
public sealed record PublishTargetChoice(PublishTarget? Target, string Name, string Description, string Icon)
{
    public bool IsImport => Target is null;
}

/// <summary>
/// The Publish wizard (Views/PublishWizardWindow), the one "Add a publish profile" opens:
///
///   Target      Where are you publishing today?   [Folder] [Import Profile] (and any later PublishTargets)
///   Location    Profile name: [FolderProfile]   Folder location: [bin/Release/net10.0/publish/] [Browse...]
///               Android (offered for an Android app): the package and signing key too (AndroidSigningViewModel)
///
/// The name box comes first, so a new profile needn't start as FolderProfile, FolderProfile1... and be renamed after.
/// It starts as that default (an import's own file name) and follows the target / file until the user types a name.
///
/// Back / Next / Finish / Cancel along the bottom. ClickOnce isn't offered (a Windows-only installer).
/// Finish is allowed once <see cref="Validate"/> is happy; <see cref="Result"/> is then what to create.
/// </summary>
public sealed partial class PublishWizardViewModel : ObservableObject
{
    private readonly string _projectPath;
    private readonly IReadOnlyList<string> _targetFrameworks;

    public PublishWizardViewModel(string projectPath, IReadOnlyList<string> targetFrameworks, AndroidPasswordMemory passwords)
    {
        _targetFrameworks = targetFrameworks;
        Signing = new AndroidSigningViewModel(projectPath, null, passwords);
        Signing.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AndroidSigningViewModel.Error))
                Validate();
        };
        _projectPath = projectPath;
        ProjectName = Path.GetFileNameWithoutExtension(projectPath);
        Targets =
        [
            .. PublishTargets.For(targetFrameworks).Select(target => new PublishTargetChoice(target, target.Name, target.Description, target.Icon)),
            new PublishTargetChoice(null, "Import Profile", "Import your publish settings from a .pubxml file.", "Icon.OpenInApp")
        ];
        SelectedTarget = Targets[0];   // fills in the default ProfileName too
        Location = _defaultLocation = DefaultLocation();
    }

    public string ProjectName { get; }
    public IReadOnlyList<PublishTargetChoice> Targets { get; }

    /// <summary>An Android profile's package and key.</summary>
    public AndroidSigningViewModel Signing { get; }

    [ObservableProperty] public partial PublishTargetChoice? SelectedTarget { get; set; }

    /// <summary>On the second page (Location / Profile), not the first (Target).</summary>
    [ObservableProperty] public partial bool IsSecondStep { get; set; }

    /// <summary>The folder to publish to: relative to the project, or a full path.</summary>
    [ObservableProperty] public partial string Location { get; set; } = "";

    /// <summary>Import Profile: the .pubxml to copy in.</summary>
    [ObservableProperty] public partial string ImportPath { get; set; } = "";

    /// <summary>What the new (or imported) profile is called: its .pubxml file's name.</summary>
    [ObservableProperty] public partial string ProfileName { get; set; } = "";

    /// <summary>The name last filled in for the user; <see cref="ProfileName"/> follows it until edited.</summary>
    private string _defaultName = "";

    /// <summary>Why Finish isn't allowed yet ("" when it is, or on the first page).</summary>
    [ObservableProperty] public partial string Error { get; set; } = "";

    public PublishWizardResult? Result { get; private set; }

    public bool IsImport => SelectedTarget?.IsImport == true;
    public bool IsFirstStep => !IsSecondStep;
    public bool ShowsLocation => IsSecondStep && !IsImport;
    public bool ShowsImport => IsSecondStep && IsImport;
    public bool IsAndroid => SelectedTarget?.Target?.Id == PublishTargets.AndroidId;

    /// <summary>The second step's name in the list on the left.</summary>
    public string SecondStepName => IsImport ? "Profile" : "Location";

    public string Heading => !IsSecondStep
        ? "Where are you publishing today?"
        : IsImport ? "Choose a publish profile to import" : "Where do you want to publish to?";

    public string LocationPrompt => SelectedTarget?.Target?.LocationPrompt ?? "Folder location";

    public bool CanFinish => IsSecondStep && Error.Length == 0;

    partial void OnSelectedTargetChanged(PublishTargetChoice? value)
    {
        OnPropertyChanged(nameof(IsImport));
        OnPropertyChanged(nameof(IsAndroid));
        OnPropertyChanged(nameof(SecondStepName));
        OnPropertyChanged(nameof(LocationPrompt));
        OnPropertyChanged(nameof(ShowsLocation));
        OnPropertyChanged(nameof(ShowsImport));
        OnPropertyChanged(nameof(Heading));
        NextCommand.NotifyCanExecuteChanged();
        UpdateDefaultName();
        var location = DefaultLocation();   // a project for several platforms: the folder names the chosen one
        if (Location == _defaultLocation)
            Location = location;
        _defaultLocation = location;
    }

    private string _defaultLocation = "";

    private string DefaultLocation() => PublishProfileStore.DefaultLocation("Release", TargetFramework, null);

    /// <summary>The framework the new profile builds: an Android one for Android, else the project's first.</summary>
    private string? TargetFramework => IsAndroid ? AndroidDeploy.AndroidTargetFramework(_targetFrameworks) : _targetFrameworks.FirstOrDefault();

    partial void OnIsSecondStepChanged(bool value)
    {
        OnPropertyChanged(nameof(CanFinish));   // Error may not change (a valid default), so this can't wait for it
        OnPropertyChanged(nameof(IsFirstStep));
        OnPropertyChanged(nameof(ShowsLocation));
        OnPropertyChanged(nameof(ShowsImport));
        OnPropertyChanged(nameof(Heading));
        Validate();
        BackCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
    }

    partial void OnLocationChanged(string value) => Validate();
    partial void OnImportPathChanged(string value)
    {
        UpdateDefaultName();
        Validate();
    }

    partial void OnProfileNameChanged(string value) => Validate();

    /// <summary>The name the profile would get by default; replaces <see cref="ProfileName"/> unless the user changed it.</summary>
    private void UpdateDefaultName()
    {
        var importName = Path.GetFileNameWithoutExtension(ImportPath.Trim());
        var next = IsImport
            ? importName.Length == 0 ? "" : PublishProfileStore.UniqueName(_projectPath, importName)
            : SelectedTarget?.Target is { } target ? PublishProfileStore.DefaultName(_projectPath, target) : "";
        if (ProfileName == _defaultName)
            ProfileName = next;
        _defaultName = next;
    }
    partial void OnErrorChanged(string value) => OnPropertyChanged(nameof(CanFinish));

    [RelayCommand(CanExecute = nameof(IsSecondStep))]
    private void Back() => IsSecondStep = false;

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private void Next() => IsSecondStep = true;

    private bool CanGoNext() => IsFirstStep && SelectedTarget is not null;

    /// <summary>A folder picked with Browse: kept relative when it's inside the project.</summary>
    public void UsePickedFolder(string folder) => Location = PublishProfileStore.LocationFor(_projectPath, folder);

    /// <summary>Finish: true (and <see cref="Result"/> set) when everything's filled in.</summary>
    public bool Accept()
    {
        Validate();
        if (!CanFinish)
            return false;
        Result = IsImport
            ? new PublishWizardResult(null, null, ImportPath.Trim(), ProfileName.Trim())
            : new PublishWizardResult(SelectedTarget!.Target, Location.Trim(), null, ProfileName.Trim(),
                IsAndroid ? Signing.Packaging : null, TargetFramework);
        return true;
    }

    private void Validate()
    {
        if (!IsSecondStep)
            Error = "";
        else if (IsImport)
            Error = ImportPath.Trim() switch
            {
                "" => "Choose the .pubxml file to import.",
                var path when !path.EndsWith(PublishProfileStore.Extension, StringComparison.OrdinalIgnoreCase) => "A publish profile is a .pubxml file.",
                var path when !File.Exists(path) => "That file doesn't exist.",
                _ => ""
            };
        else
            Error = Location.Trim() switch
            {
                "" => "Enter the folder to publish to.",
                var path when path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 => "That isn't a valid folder path.",
                _ => ""
            };

        if (Error.Length == 0 && IsSecondStep && IsAndroid)
            Error = Signing.Error;
        if (Error.Length == 0 && IsSecondStep)
            Error = PublishProfileStore.ValidateName(_projectPath, ProfileName.Trim()) ?? "";
    }
}
