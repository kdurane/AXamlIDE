using System;
using System.IO;
using System.Threading.Tasks;
using AXamlIDE.Models;
using AXamlIDE.Services.Publishing;
using AXamlIDE.Services.Running;

namespace AXamlIDE.ViewModels;

/// <summary>
/// Publish: run one publish profile (the Publish page's button, PublishDockable), with its output in the Output
/// panel like a build's. Busy with a build or another publish = nothing happens.
/// </summary>
public sealed partial class RunViewModel
{
    /// <summary>Publish <paramref name="projectPath"/> with <paramref name="profile"/>; true if it succeeded.</summary>
    /// <param name="android">For an Android profile: the passwords, and the new version if it's to change.</param>
    public async Task<bool> PublishAsync(string projectPath, PublishProfile profile, AndroidPublishInput? android = null)
    {
        if (IsBusy || !await _saver.SaveAllAsync())   // like a build: save everything first
            return false;

        var folder = PublishCommandLine.PublishFolder(projectPath, profile);
        BeginBuildOutput($"Publishing {Path.GetFileNameWithoutExtension(projectPath)} with {profile.Name} ({profile.Configuration}) to {folder}");
        IsBusy = true;
        try
        {
            if (profile.DeleteExistingFiles && Directory.Exists(folder))
            {
                if (PublishCommandLine.WhyNotClear(folder, projectPath) is { } reason)
                {
                    AppendBuildOutput($"Publish cancelled: \"Delete all existing files\" is on, and {reason} Choose another target location.");
                    return false;
                }
                AppendBuildOutput("Deleting the existing files...");
                await Task.Run(() => PublishCommandLine.ClearFolder(folder));
            }

            var exitCode = android is null
                ? await _projectRunner.PublishAsync(projectPath, PublishCommandLine.Arguments(projectPath, profile))
                : await PublishAndroidAsync(projectPath, profile, android);
            AppendBuildOutput(exitCode == 0
                ? $"Publish succeeded: {folder}"
                : $"Publish failed with exit code {exitCode}.");
            return exitCode == 0;
        }
        catch (Exception ex)
        {
            AppendBuildOutput($"Publish failed: {ex.Message}");
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<int> PublishAndroidAsync(string projectPath, PublishProfile profile, AndroidPublishInput input)
    {
        if (await Task.Run(AndroidSdk.Find) is not { } sdk)
            throw new InvalidOperationException("no Android SDK was found. Install Android Studio (its SDK goes in ~/Android/Sdk), "
                                                + "or set ANDROID_HOME to the SDK's folder.");
        if (input.NewVersion is { } version)
        {
            AndroidVersionFile.Write(projectPath, version);   // after the save above, so it changes the newest text
            AppendBuildOutput($"Version set to {version.Name} ({version.Code}) in {Path.GetFileName(projectPath)}.");
        }

        var arguments = AndroidPublish.Arguments(projectPath, profile, sdk);
        var environment = AndroidPublish.Environment(sdk, input.Passwords);
        var exitCode = await _projectRunner.PublishAsync(projectPath, arguments, environment);
        if (exitCode != 0 && BuildNeededAndroidWorkload() && await InstallAndroidWorkloadAsync(projectPath))
        {
            BeginBuildOutput($"Publishing {Path.GetFileNameWithoutExtension(projectPath)} with {profile.Name}");
            exitCode = await _projectRunner.PublishAsync(projectPath, arguments, environment);
        }
        return exitCode;
    }
}
