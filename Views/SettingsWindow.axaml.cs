using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using AXamlIDE.ViewModels;

namespace AXamlIDE.Views;

public partial class SettingsWindow : Window
{
    private static readonly TimeSpan FoundHighlight = TimeSpan.FromSeconds(1.5);
    private List<SettingSearchResult>? _index;

    public SettingsWindow()
    {
        InitializeComponent();
    }

    /// <param name="page">The page to open on (its header), e.g. "IntelliSense"; null for the first.</param>
    /// <param name="option">A setting's name (a check box's text) to go to: Search Everywhere's options.</param>
    public SettingsWindow(SettingsViewModel viewModel, string? page = null, string? option = null) : this()
    {
        DataContext = viewModel;
        if (Pages.Items.OfType<TabItem>().FirstOrDefault(tab => tab.Header as string == page) is { } tab)
            Pages.SelectedItem = tab;
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (option is not null && Index().FirstOrDefault(entry => entry.Name == option) is { } found)
                GoTo(found);
            else
                SearchBox.Focus();   // as VS Code's Settings: type to find one
        }, DispatcherPriority.Loaded);
    }

    // ------------------------------------------------------------ search

    private void OnSearchChanged(object? sender, TextChangedEventArgs e)
    {
        var query = SearchBox.Text?.Trim() ?? "";
        SearchResults.IsVisible = query.Length > 0;
        if (query.Length == 0)
            return;
        var results = SettingSearch.Find(Index(), query);
        ResultsList.ItemsSource = results;
        ResultsList.SelectedIndex = results.Count > 0 ? 0 : -1;
        NoResults.IsVisible = results.Count == 0;
        ResultsList.IsVisible = results.Count > 0;
    }

    /// <summary>Down goes into the results, Enter opens the first (or selected), Escape clears the search.</summary>
    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (!SearchResults.IsVisible)
            return;
        switch (e.Key)
        {
            case Key.Down when ResultsList.ItemCount > 0:
                ResultsList.SelectedIndex = Math.Min(ResultsList.SelectedIndex + 1, ResultsList.ItemCount - 1);
                (ResultsList.ContainerFromIndex(ResultsList.SelectedIndex) as Control)?.Focus();
                e.Handled = true;
                break;
            case Key.Enter when ResultsList.SelectedItem is SettingSearchResult result:
                GoTo(result);
                e.Handled = true;
                break;
            case Key.Escape:
                SearchBox.Text = "";
                e.Handled = true;   // clears the search; a second Escape closes the window
                break;
        }
    }

    private void OnResultsKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter when ResultsList.SelectedItem is SettingSearchResult result:
                GoTo(result);
                e.Handled = true;
                break;
            case Key.Escape:
                SearchBox.Focus();
                e.Handled = true;
                break;
        }
    }

    private void OnResultTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Control)?.DataContext is SettingSearchResult result)
            GoTo(result);
    }

    /// <summary>The settings on every page, read off the controls the first time it's searched.</summary>
    private List<SettingSearchResult> Index() => _index ??= SettingSearch.Index(Pages);

    /// <summary>To the setting: its page, scrolled to it, focused (the focus ring shows) and lit for a moment.</summary>
    private void GoTo(SettingSearchResult result)
    {
        SearchBox.Text = "";
        Pages.SelectedItem = result.Page;
        Dispatcher.UIThread.Post(() =>
        {
            var target = result.Target;
            target.BringIntoView();
            target.Focus(NavigationMethod.Tab);   // Tab: shows the focus ring, so it stands out
            target.Classes.Add("found");
            DispatcherTimer.RunOnce(() => target.Classes.Remove("found"), FoundHighlight);
        }, DispatcherPriority.Loaded);
    }
}

/// <summary>One setting the search can find: its name, where it is (page and heading), and its description.</summary>
public sealed class SettingSearchResult(string name, TabItem page, string? heading, Control target)
{
    public string Name { get; } = name;
    public TabItem Page { get; } = page;
    public string? Heading { get; } = heading;
    public string? Hint { get; set; }
    public Control Target { get; } = target;

    public string Where => Heading is null ? $"{Page.Header}" : $"{Page.Header} › {Heading}";
}

/// <summary>
/// The Settings window's search: every setting read off its pages (see the comment at the top of
/// SettingsWindow.axaml for how a page lays one out), and the ones a query's words are all in.
/// </summary>
public static class SettingSearch
{
    public static List<SettingSearchResult> Index(TabControl pages)
    {
        var entries = new List<SettingSearchResult>();
        foreach (var page in pages.Items.OfType<TabItem>())
        {
            if (page.Content is not Control content)
                continue;
            string? heading = null;
            SettingSearchResult? last = null;
            foreach (var node in content.GetSelfAndLogicalDescendants())
            {
                if (node.GetLogicalAncestors().Any(ancestor => ancestor is ComboBox or DataGrid))
                    continue;   // inside a list's templates: not settings
                switch (node)
                {
                    case TextBlock { Text: { Length: > 0 } text } block when block.Classes.Contains("SettingsHeading"):
                        heading = text;
                        last = null;
                        break;
                    case TextBlock { Text: { Length: > 0 } hint } block when block.Classes.Contains("SettingHint"):
                        if (last is { Hint: null })
                            last.Hint = hint;
                        break;
                    case CheckBox { Content: string name } checkBox:
                        entries.Add(last = new SettingSearchResult(name, page, heading, checkBox));
                        break;
                    case ComboBox comboBox:
                        // Its label is the TextBlock above it in its StackPanel; else the heading names it (Debugger).
                        var label = comboBox.Parent is StackPanel { Children: [TextBlock { Classes.Count: 0, Text: { Length: > 0 } labelText }, ..] }
                            ? labelText
                            : heading ?? $"{page.Header}";
                        entries.Add(last = new SettingSearchResult(label, page, heading, comboBox));
                        break;
                    case TextBox { PlaceholderText: { Length: > 0 } placeholder } textBox:
                        entries.Add(last = new SettingSearchResult(placeholder, page, heading, textBox));
                        break;
                }
            }
        }
        return entries;
    }

    /// <summary>
    /// The settings with every word of <paramref name="query"/> in their name, place or description; those with more
    /// of the words in the name first, then in page order.
    /// </summary>
    public static List<SettingSearchResult> Find(IReadOnlyList<SettingSearchResult> index, string query)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return [.. index
            .Select((entry, order) => (Entry: entry, Order: order, Text: $"{entry.Name} {entry.Where} {entry.Hint}"))
            .Where(x => words.All(word => x.Text.Contains(word, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(x => words.Count(word => x.Entry.Name.Contains(word, StringComparison.OrdinalIgnoreCase)))
            .ThenBy(x => x.Order)
            .Select(x => x.Entry)];
    }
}
