using System.Threading.Tasks;
using AXamlIDE.Services.Agents;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AXamlIDE.ViewModels;

/// <summary>
/// Keeping the IDE's copy of Claude up to date: new models (and fixes) come with new releases of claude-agent-acp
/// and the Claude Code inside it, and the copy downloaded once would otherwise stay as it was. When Claude starts,
/// GitHub is asked for the newest release (once per run of the IDE); if it's newer than the copy, a bar over the
/// conversation says so. Nothing is downloaded until its Update button is clicked: that stops Claude, downloads the
/// release over the old copy and starts it again (the chat stays in Chat History). A copy that isn't the IDE's
/// (AXAMLIDE_CLAUDE_ACP, or one on the PATH) is left to whoever installed it.
/// </summary>
public sealed partial class AgentChatViewModel
{
    private bool _updateChecked;

    /// <summary>"Claude 0.120.1 is available (you have 0.107.2)"; empty when there's no update to show.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate))]
    [NotifyCanExecuteChangedFor(nameof(UpdateCommand))]
    public partial string UpdateText { get; set; } = "";

    public bool HasUpdate => UpdateText.Length > 0;

    /// <summary>Asks GitHub for the newest release; quietly does nothing when it can't be reached.</summary>
    private async Task CheckForUpdateAsync()
    {
        if (_updateChecked || ClaudeAgentInstall.InstalledVersion() is not { } installed)
            return;
        _updateChecked = true;
        try
        {
            var latest = await ClaudeAgentInstall.FindLatestReleaseAsync();
            if (!ClaudeAgentInstall.IsNewer(latest.Version, installed))
                return;
            _release = latest;
            UpdateText = $"Claude {latest.Version} is available (you have {installed}).";
        }
        catch (System.Exception ex) when (ex is System.Net.Http.HttpRequestException or System.InvalidOperationException
                                              or System.PlatformNotSupportedException or System.Text.Json.JsonException
                                              or TaskCanceledException)
        {
            _updateChecked = false;   // try again next time it starts
        }
    }

    /// <summary>The bar's Update button: stop Claude, download the new release, start it.</summary>
    [RelayCommand(CanExecute = nameof(CanUpdate))]
    private async Task Update()
    {
        UpdateText = "";
        CancelSignIn();
        DropClient();
        ClearConversation();
        await DownloadAndStartAsync(update: true);
    }

    private bool CanUpdate() => HasUpdate && !IsTurnRunning
                                && State is AgentChatState.Ready or AgentChatState.Failed or AgentChatState.SignIn;

    /// <summary>The bar's close button: not now (asked again the next time the IDE runs).</summary>
    [RelayCommand]
    private void DismissUpdate() => UpdateText = "";
}
