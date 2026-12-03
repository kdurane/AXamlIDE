using System.Net.Sockets;
using System.Text;
using Avalonia.Threading;

namespace AXamlIDE.PreviewHook;

/// <summary>
/// The line of text to the IDE, beside Avalonia's own connection: the IDE listens on a loopback port and passes it and
/// a one-off token in AXAMLIDE_PREVIEW_CHANNEL ("port token"). We connect, send the token, then answer requests one
/// at a time: "id request..." gets "id answer". Requests are answered on the UI thread, where the controls are.
/// </summary>
internal static class PreviewChannel
{
    public static void Start()
    {
        if (Environment.GetEnvironmentVariable("AXAMLIDE_PREVIEW_CHANNEL")?.Split(' ') is not [var port, var token])
            return;
        Environment.SetEnvironmentVariable("AXAMLIDE_PREVIEW_CHANNEL", null);   // not for anything the app starts
        new Thread(() => Run(int.Parse(port), token)) { IsBackground = true, Name = "AXamlIDE preview channel" }.Start();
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
        var answer = "none";
        using var done = new ManualResetEventSlim();
        Dispatcher.UIThread.Post(() =>
        {
            StartupHook.Guard(() => answer = PreviewElements.Answer(request));
            done.Set();
        });
        return done.Wait(TimeSpan.FromSeconds(5)) ? answer : "none";
    }
}
