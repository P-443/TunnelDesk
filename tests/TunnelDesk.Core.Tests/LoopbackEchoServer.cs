using System.Net;
using System.Net.Sockets;
using System.Text;

namespace TunnelDesk.Core.Tests;

public sealed class LoopbackEchoServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Task> _clients = [];
    private Task? _acceptLoop;

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public void Start()
    {
        _listener.Start();
        _acceptLoop = AcceptLoopAsync(_cts.Token);
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(cancellationToken);
                var task = HandleAsync(client, cancellationToken);
                lock (_clients) _clients.Add(task);
                _ = task.ContinueWith(t => { lock (_clients) _clients.Remove(t); }, TaskScheduler.Default);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (ObjectDisposedException) { }
    }

    private static async Task HandleAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        await using (var stream = client.GetStream())
        {
            var buffer = new byte[4096];
            var pending = new StringBuilder();
            while (true)
            {
                int read = await stream.ReadAsync(buffer, cancellationToken);
                if (read == 0) break;
                pending.Append(Encoding.UTF8.GetString(buffer, 0, read));

                int newline;
                while ((newline = IndexOfNewline(pending)) >= 0)
                {
                    string line = pending.ToString(0, newline);
                    pending.Remove(0, newline + 1);
                    byte[] response = Encoding.UTF8.GetBytes("echo:" + line + "\n");
                    await stream.WriteAsync(response, cancellationToken);
                    await stream.FlushAsync(cancellationToken);
                }
            }
        }
    }

    private static int IndexOfNewline(StringBuilder value)
    {
        string text = value.ToString();
        return text.IndexOf('\n');
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();
        if (_acceptLoop is not null)
        {
            try { await _acceptLoop; } catch { }
        }
        Task[] clients;
        lock (_clients) clients = _clients.ToArray();
        try { await Task.WhenAll(clients).WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
        _cts.Dispose();
    }
}
