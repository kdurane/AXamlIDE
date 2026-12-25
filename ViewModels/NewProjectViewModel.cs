using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using AXamlIDE.Services.Dialogs;
using AXamlIDE.Services.Workspace;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AXamlIDE.ViewModels;

/// <summary>
/// "Create a new project" (Views/NewProjectWindow), in three steps:
///   1. choose a template: the recently used ones on the left; on the right the installed <c>dotnet new</c> project
///      templates (Avalonia's first; Windows-only ones such as WPF left out on Linux and macOS) with a search box and language / platform / project type filters (and a button to
///      install Avalonia's templates when they're missing);
///   2. configure it: project name, location, solution name, and "Place solution and project in the same directory";
///   3. additional information: the framework and the template's own options (skipped when the template's
///      details couldn't be read, as from the plain list).
/// Create runs <c>dotnet new</c> and makes the solution; <see cref="Done"/> is raised with the solution's path.
/// Given an existing solution (the explorer's Add > New Project...), the project is added to it instead: no solution
/// name or folder choice, as "Add a new project" does.
/// </summary>
public sealed partial class NewProjectViewModel(
    string defaultLocation, IDialogService dialogs, string? existingSolution = null, NewProjectHistory? history = null) : ObservableObject
{
    public const string AllLanguages = "All languages";
    public const string AllPlatforms = "All platforms";
    public const string AllProjectTypes = "All project types";

    private readonly IDialogService _dialogs = dialogs;
    private readonly NewProjectHistory _history = history ?? new NewProjectHistory();
    private NewProjectMemory _memory = NewProjectMemory.Empty;
    private IReadOnlyList<ProjectTemplate> _all = [];
    private IReadOnlyList<ProjectTemplate> _hidden = [];
    private CancellationTokenSource? _running;
    private bool _solutionNameEdited;
    private bool _settingSolutionName;

    /// <summary>The solution the new project is added to, or null when a new solution is made with it.</summary>
    public string? ExistingSolution { get; } = existingSolution;

    /// <summary>A new solution is made (File > New Project...), so its name and folder are asked.</summary>
    public bool IsNewSolution => ExistingSolution is null;

    public string WindowTitle => ExistingSolution is { } solution
        ? $"Add a New Project to {Path.GetFileName(solution)}"
        : "Create a New Project";

    /// <summary>The big heading of the step.</summary>
    public string StepTitle => Step switch
    {
        1 => ExistingSolution is null ? "Create a new project" : "Add a new project",
        2 => "Configure your new project",
        _ => "Additional information"
    };

    // ------------------------------------------------------------- step 1: the template

    public ObservableCollection<ProjectTemplate> Templates { get; } = [];

    /// <summary>The templates last used (left column), newest first.</summary>
    public ObservableCollection<ProjectTemplate> RecentTemplates { get; } = [];

    public bool HasRecentTemplates => RecentTemplates.Count > 0;

    public ObservableCollection<string> Languages { get; } = [AllLanguages];
    public ObservableCollection<string> Platforms { get; } = [AllPlatforms];
    public ObservableCollection<string> ProjectTypes { get; } = [AllProjectTypes];

    [ObservableProperty] public partial string LanguageFilter { get; set; } = AllLanguages;
    [ObservableProperty] public partial string PlatformFilter { get; set; } = AllPlatforms;
    [ObservableProperty] public partial string ProjectTypeFilter { get; set; } = AllProjectTypes;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand), nameof(CreateCommand))]
    [NotifyPropertyChangedFor(nameof(HasAdditionalInformation), nameof(IsLastStep), nameof(IsNotLastStep))]
    public partial ProjectTemplate? SelectedTemplate { get; set; }

    /// <summary>A template picked in the recent list: it's selected in the main list, its filters cleared so it shows.</summary>
    [ObservableProperty] public partial ProjectTemplate? SelectedRecentTemplate { get; set; }

    [ObservableProperty] public partial string Search { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChoosingTemplate), nameof(IsConfiguring), nameof(IsAddingInformation), nameof(StepTitle),
        nameof(IsLastStep), nameof(IsNotLastStep), nameof(CanGoBack))]
    [NotifyCanExecuteChangedFor(nameof(NextCommand), nameof(CreateCommand))]
    public partial int Step { get; set; } = 1;

    public bool IsChoosingTemplate => Step == 1;
    public bool IsConfiguring => Step == 2;
    public bool IsAddingInformation => Step == 3;
    public bool CanGoBack => Step > 1;

    /// <summary>The template has frameworks or options to ask about (step 3).</summary>
    public bool HasAdditionalInformation => SelectedTemplate is { Variants.Count: > 0 } template
                                            && (template.Frameworks.Count > 0 || template.Variants.Any(variant => variant.Options.Count > 0));

    /// <summary>Create instead of Next.</summary>
    public bool IsLastStep => Step == 3 || Step == 2 && !HasAdditionalInformation;
    public bool IsNotLastStep => !IsLastStep;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand), nameof(CreateCommand), nameof(InstallAvaloniaTemplatesCommand))]
    public partial bool IsBusy { get; set; }

    /// <summary>No Avalonia templates are installed: offer to install them.</summary>
    [ObservableProperty] public partial bool AvaloniaTemplatesMissing { get; set; }

    /// <summary>What's happening (loading, creating: dotnet's latest line), or what went wrong.</summary>
    [ObservableProperty] public partial string Status { get; set; } = "";

    [ObservableProperty] public partial bool StatusIsError { get; set; }

    partial void OnSearchChanged(string value) => Filter();
    partial void OnLanguageFilterChanged(string value) => Filter();
    partial void OnPlatformFilterChanged(string value) => Filter();
    partial void OnProjectTypeFilterChanged(string value) => Filter();

    partial void OnSelectedRecentTemplateChanged(ProjectTemplate? value)
    {
        if (value is null)
            return;
        if (!Templates.Contains(value))
        {
            (Search, LanguageFilter, PlatformFilter, ProjectTypeFilter) = ("", AllLanguages, AllPlatforms, AllProjectTypes);
            Filter();
        }
        SelectedTemplate = value;
    }

    partial void OnSelectedTemplateChanged(ProjectTemplate? value)
    {
        if (value != SelectedRecentTemplate)
            SelectedRecentTemplate = null;
    }

    /// <summary>List the installed templates (when the window opens).</summary>
    public async Task LoadAsync()
    {
        IsBusy = true;
        StatusIsError = false;
        Status = "Loading the installed templates...";
        var templates = await ProjectTemplates.ListAsync(CancellationToken.None);
        IsBusy = false;
        if (templates is null)
        {
            ShowError("Couldn't list the project templates. Is the .NET SDK installed (dotnet on the PATH)?");
            return;
        }

        Show(templates, _history.Load());
        Status = "";
    }

    /// <summary>Leave out WPF, Windows Forms and other Windows-only templates (off Windows they can't run here).</summary>
    public bool HideWindowsOnly { get; init; } = !OperatingSystem.IsWindows();

    /// <summary>The templates to list and what was remembered (also how the design data fills the window).</summary>
    public void Show(IReadOnlyList<ProjectTemplate> templates, NewProjectMemory memory)
    {
        _memory = memory;
        _hidden = HideWindowsOnly ? [.. templates.Where(template => template.IsWindowsOnly)] : [];
        if (HideWindowsOnly)
            templates = [.. templates.Where(template => !template.IsWindowsOnly)];
        // Avalonia's first (this IDE's focus), then the rest by name, C# before the other languages of one template.
        _all = [.. templates.OrderByDescending(template => template.IsAvalonia)
            .ThenBy(template => template.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(template => template.Language == "C#" ? 0 : 1)
            .ThenBy(template => template.Language, StringComparer.Ordinal)];
        AvaloniaTemplatesMissing = !_all.Any(template => template.IsAvalonia);

        Fill(Languages, AllLanguages, _all.SelectMany(template => template.Languages));
        Fill(Platforms, AllPlatforms, _all.SelectMany(template => template.Platforms));
        Fill(ProjectTypes, AllProjectTypes, _all.SelectMany(template => template.ProjectTypes));
        LanguageFilter = Languages.Contains(LanguageFilter) ? LanguageFilter : AllLanguages;
        PlatformFilter = Platforms.Contains(PlatformFilter) ? PlatformFilter : AllPlatforms;
        ProjectTypeFilter = ProjectTypes.Contains(ProjectTypeFilter) ? ProjectTypeFilter : AllProjectTypes;

        RecentTemplates.Clear();
        foreach (var key in memory.RecentTemplates)
            if (_all.FirstOrDefault(template => template.Key == key) is { } recent)
                RecentTemplates.Add(recent);
        OnPropertyChanged(nameof(HasRecentTemplates));
        Filter();
    }

    /// <summary>Refills a filter's list after its "All ..." entry, which stays (clearing it would drop the selection).</summary>
    private static void Fill(ObservableCollection<string> list, string all, IEnumerable<string> values)
    {
        if (list.Count == 0 || list[0] != all)
            list.Insert(0, all);
        while (list.Count > 1)
            list.RemoveAt(list.Count - 1);
        foreach (var value in values.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
            list.Add(value);
    }

    private void Filter()
    {
        var search = Search.Trim();
        var selected = SelectedTemplate;
        Templates.Clear();
        foreach (var template in _all.Where(template =>
                     (search.Length == 0
                      || template.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                      || template.ShortName.Contains(search, StringComparison.OrdinalIgnoreCase)
                      || template.Description.Contains(search, StringComparison.OrdinalIgnoreCase)
                      || template.Tags.Any(tag => tag.Contains(search, StringComparison.OrdinalIgnoreCase)))
                     && Matches(LanguageFilter, AllLanguages, template.Languages)
                     && Matches(PlatformFilter, AllPlatforms, template.Platforms)
                     && Matches(ProjectTypeFilter, AllProjectTypes, template.ProjectTypes)))
            Templates.Add(template);
        SelectedTemplate = selected is not null && Templates.Contains(selected) ? selected : Templates.FirstOrDefault();

        // Why the list is empty: a search for "wpf" finds only what was left out.
        NoTemplatesText = Templates.Count > 0 || _all.Count == 0 && _hidden.Count == 0
            ? ""
            : search.Length > 0 && _hidden.Any(template => template.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                                                           || template.ShortName.Contains(search, StringComparison.OrdinalIgnoreCase)
                                                           || template.Tags.Any(tag => tag.Contains(search, StringComparison.OrdinalIgnoreCase)))
                ? "WPF and Windows Forms templates aren't listed here: their apps only build and run on Windows."
                : "No templates match.";
    }

    /// <summary>Shown in place of an empty template list ("" when it isn't empty).</summary>
    [ObservableProperty] public partial string NoTemplatesText { get; set; } = "";

    private static bool Matches(string? filter, string all, IEnumerable<string> values)
        => filter is null || filter == all || values.Contains(filter, StringComparer.OrdinalIgnoreCase);

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task InstallAvaloniaTemplates()
    {
        if (!await _dialogs.ConfirmAsync("Install Avalonia Templates",
                $"Install Avalonia's project templates for dotnet new?\n\nThis runs: dotnet new install {ProjectTemplates.AvaloniaTemplatesPackage}",
                "Install"))
            return;

        IsBusy = true;
        StatusIsError = false;
        Status = "Installing the Avalonia templates...";
        try
        {
            await ProjectTemplates.InstallAvaloniaTemplatesAsync(ShowProgress, CancellationToken.None);
        }
        catch (InvalidOperationException ex)
        {
            IsBusy = false;
            ShowError($"Couldn't install the templates: {ex.Message}");
            return;
        }
        IsBusy = false;
        await LoadAsync();
    }

    private bool CanInstall => !IsBusy;

    private bool CanGoNext => !IsBusy && SelectedTemplate is not null && (Step == 1 || Step == 2 && HasAdditionalInformation);

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private void Next()
    {
        if (SelectedTemplate is not { } template)
            return;
        Status = "";
        StatusIsError = false;
        if (Step == 1)
        {
            ProjectName = FirstFreeName(template);
            ShowFrameworks(template);
            Step = 2;
            return;
        }
        if (Request() is { } request && ProjectTemplates.Problem(request) is { } problem)
        {
            ShowError(problem);
            return;
        }
        Step = 3;
    }

    [RelayCommand]
    private void Back()
    {
        if (IsBusy || Step == 1)
            return;
        Step--;
        Status = "";
        StatusIsError = false;
    }

    // ------------------------------------------------------------- step 3: framework and options

    /// <summary>The frameworks the template can target, newest first.</summary>
    public ObservableCollection<FrameworkChoice> Frameworks { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Destination))]
    public partial FrameworkChoice? SelectedFramework { get; set; }

    public bool HasFrameworks => Frameworks.Count > 0;

    /// <summary>The template's options for the chosen framework's version of it.</summary>
    public ObservableCollection<TemplateOptionViewModel> Options { get; } = [];

    public bool HasOptions => Options.Count > 0;

    partial void OnSelectedFrameworkChanged(FrameworkChoice? value) => ShowOptions();

    /// <summary>The template's frameworks, starting on the one picked last time if it has it (and it's still supported), else its own default.</summary>
    private void ShowFrameworks(ProjectTemplate template)
    {
        Frameworks.Clear();
        foreach (var moniker in template.Frameworks)
            Frameworks.Add(new FrameworkChoice(moniker, FrameworkNames.Display(moniker)));
        // Last time's framework, unless it has gone out of support since.
        SelectedFramework = Frameworks.FirstOrDefault(choice => choice.Moniker == _memory.Framework && !choice.Display.EndsWith("(Out of support)", StringComparison.Ordinal))
                            ?? Frameworks.FirstOrDefault(choice => choice.Moniker == template.DefaultFramework)
                            ?? Frameworks.FirstOrDefault();
        OnPropertyChanged(nameof(HasFrameworks));
        ShowOptions();
    }

    /// <summary>The options of the version that makes the chosen framework, keeping what was already set by name.</summary>
    private void ShowOptions()
    {
        var before = Options.ToDictionary(option => option.Name, option => option.Value);
        Options.Clear();
        foreach (var option in SelectedTemplate?.VariantFor(SelectedFramework?.Moniker)?.Options ?? [])
            Options.Add(new TemplateOptionViewModel(option, before.GetValueOrDefault(option.Name)));
        OnPropertyChanged(nameof(HasOptions));
    }

    // ------------------------------------------------------------- step 2: configure

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Destination))]
    public partial string ProjectName { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Destination))]
    public partial string Location { get; set; } = defaultLocation;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Destination))]
    public partial string SolutionName { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Destination), nameof(AskSolutionName))]
    public partial bool SolutionInProjectFolder { get; set; }

    /// <summary>The solution name box: not when the solution goes in the project's folder (it takes the project's name).</summary>
    public bool AskSolutionName => IsNewSolution && !SolutionInProjectFolder;

    /// <summary>The "Project will be created in ..." line, or what's wrong with the names so far.</summary>
    public string Destination => Request() is not { } request
        ? ""
        : ProjectTemplates.Problem(request) ?? $"Project will be created in \"{request.ProjectFolder}\""
            + (ExistingSolution is { } solution ? $" and added to {Path.GetFileName(solution)}" : "");

    partial void OnProjectNameChanged(string value)
    {
        if (_solutionNameEdited)
            return;
        _settingSolutionName = true;
        SolutionName = value;
        _settingSolutionName = false;
    }

    partial void OnSolutionNameChanged(string value)
    {
        if (!_settingSolutionName)
            _solutionNameEdited = true;
    }

    [RelayCommand]
    private async Task BrowseLocation()
    {
        if (await _dialogs.PickFolderAsync() is { } folder)
            Location = folder;
    }

    /// <summary>The solution was created: its path.</summary>
    public event Action<string>? Done;

    private bool CanCreate => !IsBusy && SelectedTemplate is not null && (Step == 3 || Step == 2 && !HasAdditionalInformation);

    [RelayCommand(CanExecute = nameof(CanCreate))]
    private async Task Create()
    {
        if (Request() is not { } request)
            return;
        if (ProjectTemplates.Problem(request) is { } problem)
        {
            ShowError(problem);
            return;
        }

        _running = new CancellationTokenSource();
        IsBusy = true;
        StatusIsError = false;
        Status = $"Creating {request.ProjectName}...";
        try
        {
            var solution = await ProjectTemplates.CreateAsync(request, ShowProgress, _running.Token);
            _history.Used(request.Template.Key, request.Framework);
            Done?.Invoke(solution);
        }
        catch (OperationCanceledException)
        {
            Status = "Cancelled. Anything already created was left in place.";
        }
        catch (InvalidOperationException ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            IsBusy = false;
            _running.Dispose();
            _running = null;
        }
    }

    /// <summary>Stop a create that's running (the window's Cancel while busy); false when none is.</summary>
    public bool CancelCreate()
    {
        if (_running is null)
            return false;
        _running.Cancel();
        return true;
    }

    private NewProjectRequest? Request() => SelectedTemplate is { } template
        ? new NewProjectRequest(template, ProjectName, Location.Trim(), SolutionName, SolutionInProjectFolder, ExistingSolution)
        {
            Framework = SelectedFramework?.Moniker,
            Options = Options.ToDictionary(option => option.Name, option => option.Value)
        }
        : null;

    /// <summary>"AvaloniaApp1", "ConsoleApp1"... for a new project: the first one not taken in the location.</summary>
    private string FirstFreeName(ProjectTemplate template)
    {
        var stem = template.IsAvalonia
            ? "AvaloniaApp"
            : new string([.. template.Name.Where(char.IsLetterOrDigit)]) is { Length: > 0 } letters ? letters : "Project";
        for (var number = 1; ; number++)
        {
            var name = stem + number;
            if (!Directory.Exists(Path.Combine(Location, name)))
                return name;
        }
    }

    private void ShowProgress(string line)
    {
        if (line.Trim().Length > 0)
            Dispatcher.UIThread.Post(() => { if (IsBusy) Status = line.Trim(); });
    }

    private void ShowError(string message)
    {
        StatusIsError = true;
        Status = message;
    }
}

/// <summary>A framework in step 3's list: "net10.0" shown as ".NET 10.0 (Long Term Support)".</summary>
public sealed record FrameworkChoice(string Moniker, string Display)
{
    public override string ToString() => Display;
}

/// <summary>One of a template's options in step 3: a check box, a list or a text box, starting on its default.</summary>
public sealed partial class TemplateOptionViewModel : ObservableObject
{
    public TemplateOptionViewModel(TemplateOption option, string? value = null)
    {
        Option = option;
        value ??= option.Default;
        IsChecked = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
        SelectedChoice = option.Choices.FirstOrDefault(choice => string.Equals(choice.Value, value, StringComparison.OrdinalIgnoreCase))
                         ?? option.Choices.FirstOrDefault();
        Text = option.Kind == TemplateOptionKind.Text && value != option.Default ? value : "";   // empty shows the default as the placeholder
    }

    public TemplateOption Option { get; }
    public string Name => Option.Name;
    public string Label => Option.Label;
    public string Description => Option.Description;
    public IReadOnlyList<TemplateChoice> Choices => Option.Choices;
    public bool IsBool => Option.Kind == TemplateOptionKind.Bool;
    public bool IsChoice => Option.Kind == TemplateOptionKind.Choice;
    public bool IsText => Option.Kind == TemplateOptionKind.Text;

    /// <summary>A check box's description shows as its tooltip when the label is a separate name.</summary>
    public string? ToolTip => Description.Length > 0 && Description != Label ? Description : null;

    [ObservableProperty] public partial bool IsChecked { get; set; }
    [ObservableProperty] public partial TemplateChoice? SelectedChoice { get; set; }
    [ObservableProperty] public partial string Text { get; set; }

    /// <summary>What dotnet new is given ("true", "CommunityToolkit", "12.2.2").</summary>
    public string Value => Option.Kind switch
    {
        TemplateOptionKind.Bool => IsChecked ? "true" : "false",
        TemplateOptionKind.Choice => SelectedChoice?.Value ?? Option.Default,
        _ => Text.Trim().Length > 0 ? Text.Trim() : Option.Default
    };
}
