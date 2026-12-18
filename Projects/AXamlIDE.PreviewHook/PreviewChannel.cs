using System.Net.Sockets;
using System.Text;
using Avalonia.Threading;

namespace AXamlIDE.PreviewHook;

/// <summary>
/// The line of text to the IDE, beside Avalonia's own connection: the IDE listens on a loopback port and passes it and
/// a one-off token in an environment variable ("port token": AXAMLIDE_PREVIEW_CHANNEL in the designer host,
/// AXAMLIDE_LIVE_CHANNEL in an app the IDE runs). We connect, send the token, then answer requests one at a time:
/// "id request..." gets "id answer". Requests are answered on the UI thread, where the controls are.
/// </summary>
internal static class PreviewChannel
{
    private static Func<Dispatcher?> _dispatcher = () => null;
    private static Func<string[], string> _answer = _ => "none";

    /// <param name="dispatcher">The UI thread's dispatcher once it's safe to use (a window has loaded), else null.</param>
    public static void Start(string variable, Func<Dispatcher?> dispatcher, Func<string[], string> answer)
    {
        if (Environment.GetEnvironmentVariable(variable)?.Split(' ') is not [var port, var token])
            return;
        Environment.SetEnvironmentVariable(variable, null);   // not for anything the app starts
        _dispatcher = dispatcher;
        _answer = answer;
        new Thread(() => Run(int.Parse(port), token)) { IsBackground = true, Name = "AXamlIDE channel" }.Start();
    }

    private static void Run(int port, string token)
    {
        try
        {
            using var client = new TcpClient();
            client.Connect(System.Net.IPAddress.Loopback, port);
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, new UTF8Encoding(false));
            using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            writer.WriteLine("hello " + token);
            while (reader.ReadLine() is { } line)
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2)
                    continue;
                writer.WriteLine(parts[0] + " " + OnUiThread(parts[1..]));
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            // The IDE went: nothing more to answer.
        }
    }

    private static string OnUiThread(string[] request)
    {
        // Never Dispatcher.UIThread from here: the first thread to touch it becomes Avalonia's UI thread, and we connect
        // before the host's Main has started Avalonia. Taking it then made the host crash on its first XAML
        // ("a different thread owns it"). Until a preview window has loaded there is nothing to answer anyway.
        if (_dispatcher() is not { } dispatcher)
            return "none";
        var answer = "none";
        var done = new ManualResetEventSlim();   // not disposed: a late answer (after the timeout) still sets it
        dispatcher.Post(() =>
        {
            StartupHook.Guard(() => answer = _answer(request));
            done.Set();
        });
        // A hot reload's first compile loads Avalonia's XAML compiler, which takes a few seconds.
        return done.Wait(TimeSpan.FromSeconds(request[0] is "reload" or "csharp" ? 60 : 5)) ? answer : "none";
    }
}
