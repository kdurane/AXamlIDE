using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AXamlIDE.Shell;

namespace AXamlIDE.Services.Preview;

/// <summary>
/// Our line to the preview hook (Projects/AXamlIDE.PreviewHook) inside a designer host, beside Avalonia's own BSON
/// connection, which only carries XAML, input and frames. We listen on a loopback port; the host is started with
/// <see cref="EnvironmentVariable"/> = <see cref="EnvironmentValue"/>, and the hook connects and sends the token.
/// Requests are one line each ("hit 120 40"), answered with one line; see PreviewElements in the hook.
/// </summary>
public sealed class PreviewHookChannel : IDisposable
{
    public const string EnvironmentVariable = "AXAMLIDE_PREVIEW_CHANNEL";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly string _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
    private readonly ConcurrentDictionary<int, TaskCompletionSource<string>> _pending = new();
    private readonly CancellationTokenSource _closed = new();
    private StreamWriter? _writer;
    private int _nextId;

    public PreviewHookChannel()
    {
        _listener.Start(1);
        AcceptAsync().Forget();
    }

    /// <summary>"port token", for the host's environment.</summary>
    public string EnvironmentValue => $"{((IPEndPoint)_listener.LocalEndpoint).Port} {_token}";

    /// <summary>The hook's answer, or null when it isn't connected (yet) or doesn't answer in time.</summary>
    public async Task<string?> RequestAsync(string request, TimeSpan? timeout = null)
    {
        if (_writer is not { } writer)
            return null;
        var id = Interlocked.Increment(ref _nextId);
        var answer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = answer;
        try
        {
            lock (writer)
                writer.WriteLine(id + " " + request);
            return await answer.Task.WaitAsync(timeout ?? Timeout, _closed.Token);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or TimeoutException or OperationCanceledException)
        {
            return null;
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    public void Dispose()
    {
        _closed.Cancel();
        _listener.Stop();
        _writer?.Dispose();
    }

    /// <summary>Takes the first connection that knows the token (anything else on the port is dropped), then reads its answers.</summary>
    private async Task AcceptAsync()
    {
        try
        {
            while (!_closed.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_closed.Token);
                var stream = client.GetStream();
                var reader = new StreamReader(stream, new UTF8Encoding(false));
                var hello = await reader.ReadLineAsync(_closed.Token).AsTask().WaitAsync(Timeout, _closed.Token);
                if (hello != "hello " + _token)
                {
                    client.Dispose();
                    continue;
                }
                _listener.Stop();
                _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
                while (await reader.ReadLineAsync(_closed.Token) is { } line)
                {
                    var space = line.IndexOf(' ');
                    if (space > 0 && int.TryParse(line.AsSpan(0, space), out var id) && _pending.TryGetValue(id, out var answer))
                        answer.TrySetResult(line[(space + 1)..]);
                }
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException or TimeoutException)
        {
            Debug.WriteLine($"[preview] Hook channel closed: {ex.Message}");
        }
    }
}
