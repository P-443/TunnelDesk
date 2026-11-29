using System.Net;
using System.Net.Sockets;
using System.Text;
using TunnelDesk.Core.Configuration;
using TunnelDesk.Core.Diagnostics;
using TunnelDesk.Core.Ssh;

namespace TunnelDesk.Core.Tests;

internal static class TestInfrastructure
{
    public static async Task<RunningServer> StartServerAsync(string password = "correct-password")
    {
        var log = new TunnelLog();
        var metrics = new TunnelMetrics();
        var server = new SshServer(new InMemoryHostKeyProvider(), log, metrics);
        await server.StartAsync(new TunnelSettings(IPAddress.Loopback, 0, "tester", password)).ConfigureAwait(false);
        return new RunningServer(server, log, metrics, server.LocalEndpoint ?? throw new InvalidOperationException("No endpoint."));
    }

    public static Task<RunningEcho> StartEchoAsync()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var cts = new CancellationTokenSource();
        var task = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    var client = await listener.AcceptTcpClientAsync(cts.Token).ConfigureAwait(false);
                    _ = Task.Run(async () =>
                    {
                        using var _ = client;
                        var stream = client.GetStream();
                        var buffer = new byte[8192];
                        while (!cts.IsCancellationRequested)
                        {
                            var read = await stream.ReadAsync(buffer, cts.Token).ConfigureAwait(false);
                            if (read == 0)
                            {
                                break;
                            }

                            var prefix = Encoding.UTF8.GetBytes("echo:");
                            await stream.WriteAsync(prefix, cts.Token).ConfigureAwait(false);
                            await stream.WriteAsync(buffer.AsMemory(0, read), cts.Token).ConfigureAwait(false);
                        }
                    }, cts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
            }
        }, cts.Token);
        return Task.FromResult(new RunningEcho(listener, cts, task, (IPEndPoint)listener.LocalEndpoint));
    }
}

internal sealed record RunningServer(SshServer Server, TunnelLog Log, TunnelMetrics Metrics, IPEndPoint Endpoint) : IAsyncDisposable
{
    public async ValueTask DisposeAsync() => await Server.DisposeAsync().ConfigureAwait(false);
}

internal sealed record RunningEcho(TcpListener Listener, CancellationTokenSource Cancellation, Task Task, IPEndPoint Endpoint) : IAsyncDisposable
{
    public async ValueTask DisposeAsync()
    {
        Cancellation.Cancel();
        Listener.Stop();
        try
        {
            await Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        Cancellation.Dispose();
    }
}
