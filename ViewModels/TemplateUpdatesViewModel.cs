using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AXamlIDE.Messages;
using AXamlIDE.Services.Workspace;
using AXamlIDE.Shell;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;

namespace AXamlIDE.ViewModels;

/// <summary>
/// The "updates available" balloon for the dotnet new templates: at startup (Settings > Environment > Startup)
/// and from Tools > Check for Template Updates, asks NuGet whether an installed template package (Avalonia.Templates...)
/// has a newer version, and shows a notice in the corner of the start and main windows offering to update. Update
/// installs the new versions; Skip This Version doesn't offer those versions again; the X just closes it.
/// </summary>
public sealed partial class TemplateUpdatesViewModel(SettingsViewModel settings, IMessenger messenger) : ObservableObject
{
    private readonly SettingsViewModel _settings = settings;
    private readonly IMessenger _messenger = messenger;
    private bool _checkedAtStartup;

    /// <summary>The packages with a newer version, as the notice offers them.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(Details), nameof(UpdateTip))]
    [NotifyCanExecuteChangedFor(nameof(UpdateCommand), nameof(SkipCommand))]
    public partial IReadOnlyList<TemplateUpdate> Updates { get; set; } = [];

    [ObservableProperty]
    public partial bool IsNoticeOpen { get; set; }

    /// <summary>Checking or updating (the buttons wait).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowActions))]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand), nameof(UpdateCommand), nameof(SkipCommand))]
    public partial bool IsBusy { get; set; }

    /// <summary>Once updated, the notice says so and keeps only its X.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(ShowActions))]
    public partial bool IsDone { get; set; }

    /// <summary>What's going on, or what went wrong, under the details ("Updating...").</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    public partial string Status { get; set; } = "";

    [ObservableProperty]
    public partial bool StatusIsError { get; set; }

    public string Title => IsDone
        ? Updates.Count == 1 ? "Template updated" : "Templates updated"
        : Updates.Count == 1 ? "A template update is available" : "Template updates are available";

    /// <summary>"Avalonia.Templates 12.1.4 → 12.2.1", a line each.</summary>
    public string Details => string.Join("\n", Updates.Select(update => $"{update.Package}  {update.Current} → {update.Latest}"));

    /// <summary>The Update button's tooltip: what it runs.</summary>
    public string UpdateTip => "Runs: " + string.Join("; ", Updates.Select(update => $"dotnet new install {update.Key}"));

    public bool HasStatus => Status.Length > 0;

    public bool ShowActions => !IsBusy && !IsDone;

    /// <summary>The startup check, once, if Settings allows it. Runs in the background: the notice appears when NuGet answers.</summary>
    public void CheckAtStartup()
    {
        if (_checkedAtStartup || !_settings.CheckTemplateUpdates)
            return;
        _checkedAtStartup = true;
        CheckLaterAsync().Forget();
    }

    // A few seconds in, so dotnet and NuGet don't compete with opening the solution and starting the language server.
    private async Task CheckLaterAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(3));
        if (!IsBusy && !IsNoticeOpen)
            await CheckAsync(manual: false);
    }

    /// <summary>Tools > Check for Template Updates: says so when they're all up to date, and offers skipped versions again.</summary>
    [RelayCommand(CanExecute = nameof(CanCheck))]
    private Task CheckForUpdates() => CheckAsync(manual: true);

    private bool CanCheck => !IsBusy;

    private async Task CheckAsync(bool manual)
    {
        IsBusy = true;
        if (manual)
            _messenger.Send(new StatusMessage("Checking for template updates..."));
        IReadOnlyList<TemplateUpdate>? found;
        try
        {
            found = await ProjectTemplates.CheckUpdatesAsync(CancellationToken.None);
        }
        finally
        {
            IsBusy = false;
        }

        if (found is null)
        {
            // Offline or no SDK: quiet at startup, said when asked.
            if (manual)
                _messenger.Send(new StatusMessage("Couldn't check for template updates (dotnet new update --check-only failed)."));
            return;
        }

        var offered = manual ? found : [.. found.Where(update => !_settings.SkippedTemplateUpdates.Contains(update.Key))];
        if (offered.Count == 0)
        {
            if (manual)
                _messenger.Send(new StatusMessage("The project templates are up to date."));
            return;
        }

        IsDone = false;
        Status = "";
        StatusIsError = false;
        Updates = offered;
        IsNoticeOpen = true;
    }

    /// <summary>Install the newer versions (dotnet new install Package@Latest).</summary>
    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task Update()
    {
        IsBusy = true;
        StatusIsError = false;
        Status = "Updating...";
        try
        {
            await ProjectTemplates.UpdateAsync(Updates, _ => { }, CancellationToken.None);
        }
        catch (InvalidOperationException ex)
        {
            IsBusy = false;
            StatusIsError = true;
            Status = $"Couldn't update: {ex.Message}";
            return;
        }

        IsBusy = false;
        Status = "";
        IsDone = true;
        _messenger.Send(new StatusMessage($"Updated {string.Join(", ", Updates.Select(update => $"{update.Package} to {update.Latest}"))}."));
    }

    /// <summary>Don't offer these versions at startup again (a later version will be).</summary>
    [RelayCommand(CanExecute = nameof(CanAct))]
    private void Skip()
    {
        _settings.SkippedTemplateUpdates = [.. _settings.SkippedTemplateUpdates.Union(Updates.Select(update => update.Key))];
        IsNoticeOpen = false;
    }

    private bool CanAct => !IsBusy && Updates.Count > 0;

    /// <summary>For the previewer: the notice open with these updates.</summary>
    internal void ShowForDesign(IReadOnlyList<TemplateUpdate> updates)
    {
        Updates = updates;
        IsNoticeOpen = true;
    }

    [RelayCommand]
    private void Dismiss() => IsNoticeOpen = false;
}
