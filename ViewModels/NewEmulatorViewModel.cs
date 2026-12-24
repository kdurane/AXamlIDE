using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AXamlIDE.Models;
using AXamlIDE.Services.Running;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AXamlIDE.ViewModels;

/// <summary>
/// The New Emulator window (from the Android Emulators window): the hardware to copy, the Android system image (ones
/// not downloaded yet are offered too, marked as downloads), and the common settings. Create downloads the image first
/// when it has to (the button says so), showing progress; a licence the SDK hasn't accepted yet is shown in the window
/// to accept or decline. Then avdmanager makes the emulator and the settings are written to its config.ini.
/// </summary>
public sealed partial class NewEmulatorViewModel : ObservableObject
{
    private readonly AndroidSdkTools? _tools;
    private readonly HashSet<string> _existingNames;
    private IReadOnlyList<AndroidSystemImage> _allImages = [];
    private CancellationTokenSource? _working;
    private TaskCompletionSource<bool>? _licenceAnswer;
    private bool _nameEdited;
    private bool _settingName;

    /// <param name="tools">The SDK's command-line tools; null in the designer.</param>
    /// <param name="existingNames">The AVD names already taken.</param>
    public NewEmulatorViewModel(AndroidSdkTools? tools, IEnumerable<string> existingNames)
    {
        _tools = tools;
        _existingNames = new HashSet<string>(existingNames, StringComparer.OrdinalIgnoreCase);
        Settings = new AvdSettingsEditor(AvdSettingsEditor.NewDefaults(""));
        Settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AvdSettingsEditor.DisplayName))
            {
                if (!_settingName)
                    _nameEdited = true;
                OnPropertyChanged(nameof(NameProblem));
                CreateCommand.NotifyCanExecuteChanged();
            }
        };
    }

    public ObservableCollection<AndroidDeviceProfile> Profiles { get; } = [];
    public ObservableCollection<AndroidSystemImage> Images { get; } = [];
    public AvdSettingsEditor Settings { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    public partial AndroidDeviceProfile? Profile { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    [NotifyPropertyChangedFor(nameof(CreateText), nameof(NeedsDownload))]
    public partial AndroidSystemImage? Image { get; set; }

    /// <summary>Also list images for other CPUs (slow here) and SDK-extension variants.</summary>
    [ObservableProperty] public partial bool ShowAllImages { get; set; }

    /// <summary>Reading the profiles and images from the SDK tools.</summary>
    [ObservableProperty] public partial bool IsLoading { get; set; }

    /// <summary>Downloading or creating: the choices are locked meanwhile.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    public partial bool IsWorking { get; set; }

    public bool IsIdle => !IsWorking;

    /// <summary>The download's progress, 0 to 100; null shows a moving bar.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProgressKnown))]
    public partial double? Progress { get; set; }

    public bool IsProgressKnown => Progress is not null;

    /// <summary>What's happening ("Downloading...", "Creating..."), or what went wrong.</summary>
    [ObservableProperty] public partial string Status { get; set; } = "";

    [ObservableProperty] public partial bool StatusIsError { get; set; }

    /// <summary>A licence waiting for the user's answer (shown in the window), or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAskingLicence))]
    public partial string? Licence { get; set; }

    public bool IsAskingLicence => Licence is not null;

    /// <summary>The image has to be downloaded before the emulator can be made.</summary>
    public bool NeedsDownload => Image is { IsInstalled: false } || NeedsEmulator;

    /// <summary>The SDK's emulator package isn't installed: Create downloads it too.</summary>
    public bool NeedsEmulator => _tools is not null && !_tools.IsInstalled("emulator");

    public string CreateText => NeedsDownload ? "Download and Create" : "Create";

    /// <summary>Why the name can't be used (empty, taken), or null.</summary>
    public string? NameProblem
    {
        get
        {
            var name = AndroidEmulator.ToAvdName(Settings.DisplayName);
            if (name.Trim('_').Length == 0)
                return "Give it a name.";
            return _existingNames.Contains(name) ? "There's already an emulator with this name." : null;
        }
    }

    /// <summary>The created emulator's AVD name.</summary>
    public event Action<string>? Done;

    partial void OnProfileChanged(AndroidDeviceProfile? value) => FilterImages();
    partial void OnShowAllImagesChanged(bool value) => FilterImages();
    partial void OnImageChanged(AndroidSystemImage? value) => SuggestName();

    // ---------------------------------------------------------------- choices

    /// <summary>The window opened: read the hardware profiles and system images from the SDK tools.</summary>
    public async Task LoadAsync()
    {
        if (_tools is null || IsLoading || Profiles.Count > 0)
            return;
        IsLoading = true;
        Status = "Reading the device profiles and system images...";
        try
        {
            var profiles = _tools.ListDeviceProfilesAsync();
            var images = _tools.ListSystemImagesAsync();
            SetChoices(await profiles, await images);
            Status = "";
        }
        catch (SdkToolException ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>Fill the lists: phones and tablets first; the generic medium phone chosen to start with.</summary>
    public void SetChoices(IReadOnlyList<AndroidDeviceProfile> profiles, IReadOnlyList<AndroidSystemImage> images)
    {
        _allImages = images;
        Profiles.Clear();
        foreach (var profile in profiles.OrderBy(p => p.IsPhoneOrTablet ? 0 : 1).ThenBy(p => p.Kind).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase))
            Profiles.Add(profile);
        Profile = Profiles.FirstOrDefault(p => p.Id == "medium_phone") ?? Profiles.FirstOrDefault(p => p.IsPhoneOrTablet) ?? Profiles.FirstOrDefault();
    }

    /// <summary>
    /// The images that fit the hardware and run well here (this machine's CPU, no extension variants unless asked),
    /// newest first, installed ones before downloads of the same level. Keeps the chosen one if it's still listed,
    /// else picks the newest installed, else the newest with Google APIs.
    /// </summary>
    private void FilterImages()
    {
        var chosen = Image?.Package;
        var images = _allImages
            .Where(image => Profile is null || Profile.Fits(image))
            .Where(image => ShowAllImages || (AndroidSdkTools.RunsWell(image) && !image.IsExtension && image.ApiNumber > 0))
            .OrderByDescending(image => image.ApiNumber)
            .ThenBy(image => image.IsInstalled ? 0 : 1)
            .ThenBy(image => image.Tag == "google_apis" ? 0 : image.Tag == "google_apis_playstore" ? 1 : 2)
            .ThenBy(image => image.Abi == "x86" ? 1 : 0)
            .ToList();
        Images.Clear();
        foreach (var image in images)
            Images.Add(image);
        Image = Images.FirstOrDefault(image => image.Package == chosen)
                ?? Images.FirstOrDefault(image => image.IsInstalled)
                ?? Images.FirstOrDefault(image => image.Tag == "google_apis")
                ?? Images.FirstOrDefault();
        SuggestName();
    }

    /// <summary>Until the name is typed: "Medium Phone API 36", following the choices.</summary>
    private void SuggestName()
    {
        if (_nameEdited || Profile is null)
            return;
        var name = Image is { } image ? $"{Profile.Name} API {image.ApiLevel}" : Profile.Name;
        var unique = name;
        for (var n = 2; _existingNames.Contains(AndroidEmulator.ToAvdName(unique)); n++)
            unique = $"{name} ({n})";
        _settingName = true;
        Settings.DisplayName = unique;
        _settingName = false;
    }

    // ---------------------------------------------------------------- creating

    private bool CanCreate => !IsWorking && Profile is not null && Image is not null && NameProblem is null && _tools is not null;

    [RelayCommand(CanExecute = nameof(CanCreate))]
    private async Task Create()
    {
        if (_tools is null || Profile is not { } profile || Image is not { } image)
            return;
        var settings = Settings.ToSettings();
        var avdName = AndroidEmulator.ToAvdName(settings.DisplayName);

        _working = new CancellationTokenSource();
        IsWorking = true;
        StatusIsError = false;
        try
        {
            if (NeedsEmulator)
            {
                Status = "Downloading the Android Emulator...";
                Progress = null;
                if (!await _tools.InstallAsync("emulator", OnProgress, AskLicenceAsync, _working.Token))
                {
                    Status = "The licence wasn't accepted, so nothing was downloaded.";
                    return;
                }
                OnPropertyChanged(nameof(NeedsEmulator));
                OnPropertyChanged(nameof(NeedsDownload));
                OnPropertyChanged(nameof(CreateText));
            }
            if (!image.IsInstalled && !_tools.IsInstalled(image.Package))
            {
                Status = $"Downloading {image.DisplayName}...";
                Progress = null;
                var installed = await _tools.InstallAsync(image.Package, OnProgress, AskLicenceAsync, _working.Token);
                if (!installed)
                {
                    Status = "The licence wasn't accepted, so nothing was downloaded.";
                    return;
                }
                MarkInstalled(image);
            }

            Status = $"Creating {settings.DisplayName}...";
            Progress = null;
            await _tools.CreateVirtualDeviceAsync(avdName, image.Package, profile.Id, _working.Token);
            if (AndroidEmulator.ListVirtualDevices().FirstOrDefault(avd => avd.Name == avdName) is { } created)
            {
                var config = AvdConfigFile.Load(created.Folder);
                settings.Apply(config);
                config.Save();
            }
            Done?.Invoke(avdName);
        }
        catch (OperationCanceledException)
        {
            Status = "Cancelled.";
        }
        catch (Exception ex) when (ex is SdkToolException or System.IO.IOException or UnauthorizedAccessException)
        {
            ShowError(ex.Message);
        }
        finally
        {
            Licence = null;
            Progress = null;
            IsWorking = false;
            _working.Dispose();
            _working = null;
        }
    }

    /// <summary>sdkmanager's progress (from its output thread): shown on the UI thread.</summary>
    private void OnProgress(SdkProgress progress) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (!IsWorking)
            return;
        Progress = progress.Percent;
        if (progress.Text.Length > 0)
            Status = progress.Percent is { } percent ? $"{progress.Text} ({percent:0}%)" : progress.Text;
    });

    /// <summary>sdkmanager asks about a licence: show it here and wait for Accept or Decline.</summary>
    private Task<bool> AskLicenceAsync(string licence)
    {
        _licenceAnswer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Avalonia.Threading.Dispatcher.UIThread.Post(() => Licence = licence);
        return _licenceAnswer.Task;
    }

    [RelayCommand]
    private void AcceptLicence() => AnswerLicence(true);

    [RelayCommand]
    private void DeclineLicence() => AnswerLicence(false);

    private void AnswerLicence(bool accepted)
    {
        Licence = null;
        _licenceAnswer?.TrySetResult(accepted);
        _licenceAnswer = null;
    }

    /// <summary>The image is downloaded now: it's listed as installed.</summary>
    private void MarkInstalled(AndroidSystemImage image)
    {
        var installed = image with { IsInstalled = true };
        _allImages = _allImages.Select(i => i.Package == image.Package ? installed : i).ToList();
        var index = Images.IndexOf(image);
        if (index >= 0)
            Images[index] = installed;
        Image = installed;
    }

    /// <summary>Stop a download or creation that's going (the window's Cancel); false when none is.</summary>
    public bool CancelWork()
    {
        if (_working is null)
            return false;
        _licenceAnswer?.TrySetResult(false);
        _working.Cancel();
        return true;
    }

    private void ShowError(string message)
    {
        StatusIsError = true;
        Status = message;
    }
}
