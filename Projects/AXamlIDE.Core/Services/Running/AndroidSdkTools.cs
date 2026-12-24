using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AXamlIDE.Models;

namespace AXamlIDE.Services.Running;

/// <summary>An SDK tool (sdkmanager, avdmanager) failed; the message has its error lines.</summary>
public sealed class SdkToolException(string message) : Exception(message);

/// <summary>How a download is going: "Downloading system-images..." and how far, 0 to 100 (null when unknown).</summary>
public sealed record SdkProgress(string Text, double? Percent);

/// <summary>
/// The SDK's command-line tools (the "Android SDK Command-line Tools" package): sdkmanager to list and download
/// packages (system images, the emulator), avdmanager to make and delete emulators. Both are Java programs, so they're
/// run with the JDK <see cref="AndroidSdk"/> found.
/// Nothing here downloads without being asked: <see cref="InstallAsync"/> is only called after the user confirmed, and
/// a licence the SDK hasn't accepted yet goes to the user to accept or decline.
/// </summary>
public sealed class AndroidSdkTools
{
    private readonly AndroidSdk _sdk;
    private readonly string _binFolder;

    private AndroidSdkTools(AndroidSdk sdk, string binFolder)
    {
        _sdk = sdk;
        _binFolder = binFolder;
    }

    /// <summary>The SDK's command-line tools, or null when they aren't installed.</summary>
    public static AndroidSdkTools? For(AndroidSdk sdk)
        => BinFolder(sdk.SdkDirectory) is { } bin ? new AndroidSdkTools(sdk, bin) : null;

    /// <summary>
    /// The tools' bin folder: cmdline-tools/latest, else the newest version folder (cmdline-tools/19.0), else the old
    /// tools/bin.
    /// </summary>
    private static string? BinFolder(string sdkDirectory)
    {
        var cmdlineTools = Path.Combine(sdkDirectory, "cmdline-tools");
        var candidates = new List<string> { Path.Combine(cmdlineTools, "latest", "bin") };
        try
        {
            if (Directory.Exists(cmdlineTools))
                candidates.AddRange(Directory.GetDirectories(cmdlineTools)
                    .OrderByDescending(folder => Version.TryParse(Path.GetFileName(folder), out var version) ? version : new Version(0, 0))
                    .Select(folder => Path.Combine(folder, "bin")));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        candidates.Add(Path.Combine(sdkDirectory, "tools", "bin"));
        return candidates.FirstOrDefault(folder => File.Exists(Path.Combine(folder, ToolFile("sdkmanager"))));
    }

    private static string ToolFile(string tool) => OperatingSystem.IsWindows() ? tool + ".bat" : tool;

    // ---------------------------------------------------------------- listing

    /// <summary>Every system image, installed or downloadable (<c>sdkmanager --list</c>; asks Google's repository).</summary>
    public async Task<IReadOnlyList<AndroidSystemImage>> ListSystemImagesAsync(CancellationToken cancellation = default)
    {
        var result = await RunAsync("sdkmanager", ["--list", "--include_obsolete"], cancellation: cancellation);
        if (result.ExitCode != 0)
            throw new SdkToolException(ErrorText("Listing the system images failed", result.Output));
        return ParseSystemImages(result.Output);
    }

    /// <summary>The hardware profiles emulators can copy (<c>avdmanager list device</c>).</summary>
    public async Task<IReadOnlyList<AndroidDeviceProfile>> ListDeviceProfilesAsync(CancellationToken cancellation = default)
    {
        var result = await RunAsync("avdmanager", ["list", "device"], cancellation: cancellation);
        if (result.ExitCode != 0)
            throw new SdkToolException(ErrorText("Listing the device profiles failed", result.Output));
        return ParseDeviceProfiles(result.Output);
    }

    /// <summary>
    /// The system images in <c>sdkmanager --list</c> output: rows of "path | version | description [| location]" under
    /// "Installed packages:" and "Available Packages:" (an installed image is listed once, as installed).
    /// </summary>
    internal static IReadOnlyList<AndroidSystemImage> ParseSystemImages(string output)
    {
        var images = new Dictionary<string, AndroidSystemImage>(StringComparer.Ordinal);
        bool? installedSection = null;
        foreach (var rawLine in output.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("Installed packages", StringComparison.OrdinalIgnoreCase))
                installedSection = true;
            else if (line.StartsWith("Available Packages", StringComparison.OrdinalIgnoreCase))
                installedSection = false;
            else if (line.StartsWith("Available Updates", StringComparison.OrdinalIgnoreCase))
                installedSection = null;
            if (installedSection is not { } installed || !line.StartsWith("system-images;", StringComparison.Ordinal))
                continue;

            var columns = line.Split('|').Select(column => column.Trim()).ToArray();
            var parts = columns[0].Split(';');
            if (parts.Length != 4 || columns.Length < 3)
                continue;
            if (!installed && images.ContainsKey(columns[0]))
                continue;
            images[columns[0]] = new AndroidSystemImage(columns[0], parts[1], parts[2], parts[3], columns[2], installed);
        }
        return images.Values.ToList();
    }

    /// <summary>
    /// The profiles in <c>avdmanager list device</c> output:
    /// <code>
    /// id: 39 or "pixel_7"
    ///     Name: Pixel 7
    ///     OEM : Google
    ///     Tag : android-wear      (only for non-phones)
    /// ---------
    /// </code>
    /// </summary>
    internal static IReadOnlyList<AndroidDeviceProfile> ParseDeviceProfiles(string output)
    {
        var profiles = new List<AndroidDeviceProfile>();
        string? id = null, name = null, oem = null, tag = null;
        foreach (var rawLine in output.Split('\n').Append("---------"))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("id:", StringComparison.Ordinal))
            {
                Flush();
                var open = line.IndexOf('"');
                var close = line.LastIndexOf('"');
                id = open >= 0 && close > open ? line[(open + 1)..close] : null;
            }
            else if (line.StartsWith("---", StringComparison.Ordinal))
                Flush();
            else if (Value(line, "Name") is { } n)
                name = n;
            else if (Value(line, "OEM") is { } o)
                oem = o;
            else if (Value(line, "Tag") is { } t)
                tag = t;
        }
        return profiles;

        void Flush()
        {
            if (id is not null)
                profiles.Add(new AndroidDeviceProfile(id, name ?? id, oem ?? "", tag));
            id = name = oem = tag = null;
        }

        static string? Value(string line, string key)
        {
            if (!line.StartsWith(key, StringComparison.Ordinal))
                return null;
            var colon = line.IndexOf(':');
            return colon > 0 && line[..colon].Trim() == key ? line[(colon + 1)..].Trim() : null;
        }
    }

    // ---------------------------------------------------------------- installing

    /// <summary>The package is downloaded (its folder in the SDK has a package.xml or source.properties).</summary>
    public bool IsInstalled(string package)
    {
        var folder = Path.Combine(_sdk.SdkDirectory, package.Replace(';', Path.DirectorySeparatorChar));
        return File.Exists(Path.Combine(folder, "package.xml")) || File.Exists(Path.Combine(folder, "source.properties"));
    }

    /// <summary>
    /// Download and install an SDK package (<c>sdkmanager --install</c>), reporting progress. When the SDK hasn't
    /// accepted the package's licence yet, sdkmanager shows it and asks: <paramref name="acceptLicence"/> gets the
    /// licence's text and says whether the user accepted it. Returns false when they declined (nothing installed).
    /// </summary>
    public async Task<bool> InstallAsync(string package, Action<SdkProgress> progress, Func<string, Task<bool>> acceptLicence,
        CancellationToken cancellation)
    {
        var declined = false;
        var result = await RunAsync("sdkmanager", ["--install", package], OnChunk, cancellation);
        if (declined)
            return false;
        if (result.ExitCode != 0 || !IsInstalled(package))
            throw new SdkToolException(ErrorText($"Installing {package} failed", result.Output));
        return true;

        async Task<string?> OnChunk(string pendingLine, IReadOnlyList<string> recentLines)
        {
            if (ParseProgress(pendingLine) is { } shown)
                progress(shown);
            if (!pendingLine.TrimEnd().EndsWith("(y/N):", StringComparison.Ordinal))
                return null;
            var accepted = await acceptLicence(LicenceText(recentLines));
            declined |= !accepted;
            return accepted ? "y" : "n";
        }
    }

    /// <summary>
    /// The licence sdkmanager is asking about: the lines from its "License NAME:" heading to the prompt, without the
    /// dashed rules.
    /// </summary>
    internal static string LicenceText(IReadOnlyList<string> lines)
    {
        var start = 0;
        for (var i = lines.Count - 1; i >= 0; i--)
            if (lines[i].TrimStart().StartsWith("License ", StringComparison.Ordinal))
            {
                start = i;
                break;
            }
        return string.Join(Environment.NewLine, lines.Skip(start).Where(line => !line.Trim().All(c => c == '-') || line.Trim().Length == 0)).Trim();
    }

    /// <summary>
    /// sdkmanager's progress line: "[=====       ] 25% Downloading x86_64-36_r07.zip..." (redrawn in place), as text
    /// and percent. Null for other lines.
    /// </summary>
    internal static SdkProgress? ParseProgress(string line)
    {
        var text = line.Trim();
        if (!text.StartsWith('['))
            return null;
        var close = text.IndexOf(']');
        if (close < 0)
            return null;
        var rest = text[(close + 1)..].Trim();
        var percentSign = rest.IndexOf('%');
        double? percent = percentSign > 0 && double.TryParse(rest[..percentSign], System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : null;
        var description = percentSign >= 0 ? rest[(percentSign + 1)..].Trim() : rest;
        return new SdkProgress(description, percent);
    }

    // ---------------------------------------------------------------- emulators

    /// <summary>
    /// Make an emulator (<c>avdmanager create avd</c>) from a system image and a hardware profile. avdmanager's
    /// "custom hardware profile?" question is answered no: settings are changed in its config.ini afterwards.
    /// </summary>
    public async Task CreateVirtualDeviceAsync(string name, string imagePackage, string profileId, CancellationToken cancellation)
    {
        var result = await RunAsync("avdmanager", ["create", "avd", "--name", name, "--package", imagePackage, "--device", profileId],
            (pending, _) => Task.FromResult<string?>(pending.Contains("custom hardware profile", StringComparison.OrdinalIgnoreCase) ? "no" : null),
            cancellation);
        if (result.ExitCode != 0)
            throw new SdkToolException(ErrorText($"Creating the emulator {name} failed", result.Output));
    }

    /// <summary>Delete an emulator and its data (<c>avdmanager delete avd</c>).</summary>
    public async Task DeleteVirtualDeviceAsync(string name)
    {
        var result = await RunAsync("avdmanager", ["delete", "avd", "--name", name]);
        if (result.ExitCode != 0)
            throw new SdkToolException(ErrorText($"Deleting the emulator {name} failed", result.Output));
    }

    /// <summary>
    /// The emulator's host CPU images: x86_64 (and x86) on Intel and AMD machines, arm64-v8a on ARM ones. Others run
    /// far too slowly (or not at all).
    /// </summary>
    public static bool RunsWell(AndroidSystemImage image) => RuntimeInformation.OSArchitecture switch
    {
        Architecture.Arm64 => image.Abi == "arm64-v8a",
        _ => image.Abi is "x86_64" or "x86"
    };

    // ---------------------------------------------------------------- running

    private sealed record ToolResult(int ExitCode, string Output);

    /// <summary>
    /// Run a tool and collect its output (stdout and stderr). <paramref name="answer"/> sees the line being written
    /// (prompts don't end with a newline) and the lines before it, and returns what to type, or null.
    /// </summary>
    private async Task<ToolResult> RunAsync(string tool, IReadOnlyList<string> arguments,
        Func<string, IReadOnlyList<string>, Task<string?>>? answer = null, CancellationToken cancellation = default)
    {
        var start = new ProcessStartInfo(Path.Combine(_binFolder, ToolFile(tool)))
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        if (tool == "sdkmanager")
            start.ArgumentList.Add($"--sdk_root={_sdk.SdkDirectory}");
        start.Environment["ANDROID_HOME"] = _sdk.SdkDirectory;
        start.Environment["ANDROID_SDK_ROOT"] = _sdk.SdkDirectory;
        if (_sdk.JavaDirectory is { } java)
            start.Environment["JAVA_HOME"] = java;

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new SdkToolException($"{tool} didn't start.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new SdkToolException($"{tool} couldn't be started: {ex.Message}");
        }

        using (process)
        {
            var output = new StringBuilder();
            var errors = process.StandardError.ReadToEndAsync(cancellation);
            try
            {
                await ReadOutputAsync(process, output, answer, cancellation);
                await process.WaitForExitAsync(cancellation);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                }
                throw;
            }
            output.Append(await errors);
            return new ToolResult(process.ExitCode, output.ToString());
        }
    }

    /// <summary>
    /// Read the tool's output as it comes, not by line: progress is redrawn with \r, and prompts have no newline, so
    /// the line being written is shown to <paramref name="answer"/> after every read too.
    /// </summary>
    private static async Task ReadOutputAsync(Process process, StringBuilder output,
        Func<string, IReadOnlyList<string>, Task<string?>>? answer, CancellationToken cancellation)
    {
        var buffer = new char[4096];
        var lines = new List<string>();
        var pending = new StringBuilder();
        int read;
        while ((read = await process.StandardOutput.ReadAsync(buffer.AsMemory(), cancellation)) > 0)
        {
            for (var i = 0; i < read; i++)
            {
                var c = buffer[i];
                if (c is not ('\n' or '\r'))
                {
                    pending.Append(c);
                    continue;
                }
                if (pending.Length == 0)
                    continue;
                var line = pending.ToString();
                pending.Clear();
                if (!await AnswerAsync(line) && ParseProgress(line) is null)   // progress redraws aren't kept
                {
                    lines.Add(line);
                    output.Append(line).Append('\n');
                }
            }

            if (pending.Length > 0 && await AnswerAsync(pending.ToString()))
                pending.Clear();
        }
        if (pending.Length > 0)
            output.Append(pending);

        // Shows the line to answer; types its reply if it has one (and keeps the prompt in the output). True if it did.
        async Task<bool> AnswerAsync(string line)
        {
            if (answer is null || await answer(line, lines) is not { } reply)
                return false;
            lines.Add(line);
            output.Append(line).Append(' ').Append(reply).Append('\n');
            await process.StandardInput.WriteLineAsync(reply);
            await process.StandardInput.FlushAsync(cancellation);
            return true;
        }
    }

    /// <summary>A failure's message: what failed, then the tool's lines that say "Error" (or its last lines).</summary>
    private static string ErrorText(string what, string output)
    {
        var lines = output.Split('\n').Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith("Warning: This version only understands", StringComparison.Ordinal))
            .ToList();
        var errors = lines.Where(line => line.Contains("Error", StringComparison.OrdinalIgnoreCase) || line.Contains("Exception", StringComparison.Ordinal)).ToList();
        var shown = (errors.Count > 0 ? errors : lines).TakeLast(6).ToList();
        if (lines.Any(line => line.Contains("UnsupportedClassVersionError", StringComparison.Ordinal)))
            shown.Add("The command-line tools need a newer JDK (17 or later): set JAVA_HOME to one.");
        return shown.Count == 0 ? what + "." : what + ":" + Environment.NewLine + string.Join(Environment.NewLine, shown);
    }
}
