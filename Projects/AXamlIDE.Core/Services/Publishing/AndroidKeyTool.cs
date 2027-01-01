using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AXamlIDE.Services.Running;

namespace AXamlIDE.Services.Publishing;

/// <summary>
/// What <see cref="AndroidKeyTool.CheckAsync"/> found: an error to show, or the key's SHA-256 fingerprint and the
/// passwords to sign with.
/// </summary>
public sealed record AndroidKeyCheck(string? Error, string? Fingerprint = null, AndroidKeyPasswords? Passwords = null);

/// <summary>
/// The JDK's keytool: make a signing key, and check the passwords before a build that takes minutes. Passwords are
/// passed in environment variables, as anyone on the machine can read a command line.
/// </summary>
public sealed class AndroidKeyTool(string keyToolPath)
{
    private const string StoreVariable = "AXAMLIDE_STORE_PASSWORD";
    private const string KeyVariable = "AXAMLIDE_KEY_PASSWORD";

    /// <summary>30 years: an app can only ever be updated with the same key, so it has to outlive the app.</summary>
    private const int ValidityDays = 10950;

    public const int MinimumPasswordLength = 6;   // keytool's own rule

    /// <summary>keytool from the JDK the Android build uses, else the one on the PATH.</summary>
    public static AndroidKeyTool Find()
    {
        var file = OperatingSystem.IsWindows() ? "keytool.exe" : "keytool";
        var inJdk = AndroidSdk.Find()?.JavaDirectory is { } java ? Path.Combine(java, "bin", file) : null;
        return new AndroidKeyTool(inJdk is not null && File.Exists(inJdk) ? inJdk : file);
    }

    /// <summary>Make a keystore with one key in it; the error to show, or null. Never touches an existing file.</summary>
    public async Task<string?> CreateAsync(string keyStore, string alias, string password, string owner,
        CancellationToken cancellation = default)
    {
        if (File.Exists(keyStore))
            return "That file already exists. Choose another name, so no key is lost.";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(keyStore)!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }

        var (exitCode, output) = await RunAsync(
            ["-genkeypair", "-storetype", "PKCS12", "-keystore", keyStore, "-alias", alias, "-keyalg", "RSA", "-keysize", "2048",
             "-validity", ValidityDays.ToString(), "-dname", "CN=" + EscapeName(owner), "-storepass:env", StoreVariable],
            new AndroidKeyPasswords(password, password), cancellation);
        if (exitCode != 0)
            return ErrorText(output);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(keyStore, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        return null;
    }

    /// <summary>Whether the passwords open the keystore and the key in it.</summary>
    public async Task<AndroidKeyCheck> CheckAsync(string keyStore, string alias, AndroidKeyPasswords passwords,
        CancellationToken cancellation = default)
    {
        string[] store = ["-keystore", keyStore, "-storepass:env", StoreVariable];
        var (exitCode, output) = await RunAsync(["-list", .. store], passwords, cancellation);
        if (exitCode != 0)
            return new AndroidKeyCheck(output.Contains("password was incorrect", StringComparison.OrdinalIgnoreCase)
                ? "The keystore password is wrong."
                : ErrorText(output));

        var keys = ParseKeys(output);
        if (!keys.TryGetValue(alias, out var fingerprint))
            return new AndroidKeyCheck(keys.Count == 0
                ? "The keystore has no signing keys in it."
                : $"The keystore has no key called {alias}. It has: {string.Join(", ", keys.Keys)}.");

        // A certificate request needs the private key, so it only works with the key's own password.
        (exitCode, output) = await RunAsync(["-certreq", "-alias", alias, .. store, "-keypass:env", KeyVariable], passwords, cancellation);
        if (exitCode != 0)
            return new AndroidKeyCheck(output.Contains("Cannot recover key", StringComparison.OrdinalIgnoreCase)
                ? "The key password is wrong."
                : ErrorText(output));

        // A PKCS12 keystore has one password for everything: keytool ignores another one, but the signing tools don't.
        var ignored = output.Contains("Ignoring user-specified -keypass", StringComparison.OrdinalIgnoreCase);
        return new AndroidKeyCheck(null, fingerprint, ignored ? passwords with { Key = passwords.Store } : passwords);
    }

    /// <summary>
    /// The signing keys in <c>keytool -list</c> output, with their fingerprints (aliases aren't case-sensitive):
    /// <code>
    /// myapp, 1 Jan 2027, PrivateKeyEntry,
    /// Certificate fingerprint (SHA-256): E1:24:...
    /// </code>
    /// </summary>
    internal static IReadOnlyDictionary<string, string> ParseKeys(string output)
    {
        var keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? alias = null;
        foreach (var line in output.Split('\n').Select(line => line.Trim()))
        {
            if (line.Contains(", PrivateKeyEntry", StringComparison.Ordinal))
                keys[alias = line[..line.IndexOf(", ", StringComparison.Ordinal)]] = "";
            else if (alias is not null && line.StartsWith("Certificate fingerprint", StringComparison.Ordinal))
            {
                keys[alias] = line[(line.IndexOf(": ", StringComparison.Ordinal) + 2)..];
                alias = null;
            }
        }
        return keys;
    }

    /// <summary>A name as a certificate's CN: the characters that separate its parts are escaped.</summary>
    internal static string EscapeName(string name)
        => string.Concat(name.Trim().Select(c => c is ',' or '+' or '"' or '\\' or '<' or '>' or ';' or '=' or '#' ? "\\" + c : c.ToString()));

    private static string ErrorText(string output)
    {
        var line = output.Split('\n').Select(line => line.Trim()).FirstOrDefault(line => line.StartsWith("keytool error:", StringComparison.Ordinal));
        if (line is null)
            return output.Trim() is { Length: > 0 } text ? text : "keytool failed.";
        var message = line["keytool error:".Length..].Trim();
        var exception = message.IndexOf("Exception: ", StringComparison.Ordinal);
        return exception < 0 ? message : message[(exception + "Exception: ".Length)..];
    }

    private async Task<(int ExitCode, string Output)> RunAsync(IReadOnlyList<string> arguments, AndroidKeyPasswords passwords,
        CancellationToken cancellation)
    {
        var start = new ProcessStartInfo(keyToolPath)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.ArgumentList.Add("-J-Duser.language=en");   // its messages are read above
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        start.Environment[StoreVariable] = passwords.Store;
        start.Environment[KeyVariable] = passwords.Key;

        try
        {
            using var process = Process.Start(start)!;
            process.StandardInput.Close();   // it must never wait for an answer
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(cancellation);
                var error = process.StandardError.ReadToEndAsync(cancellation);
                await process.WaitForExitAsync(cancellation);
                return (process.ExitCode, await output + "\n" + await error);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                throw;
            }
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return (-1, "keytool wasn't found. It comes with a JDK: install JDK 21, or set JAVA_HOME to one.");
        }
    }
}
