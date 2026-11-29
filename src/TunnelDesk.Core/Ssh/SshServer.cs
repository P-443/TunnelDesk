using System.Net;
using System.Net.Sockets;
using TunnelDesk.Core.Configuration;
using TunnelDesk.Core.Diagnostics;
using TunnelDesk.Core.Networking;
using TunnelDesk.Core.Security;

namespace TunnelDesk.Core.Ssh;

public sealed class SshServer : IAsyncDisposable
{
    private readonly IHostKeyProvider _hostKeyProvider;
    private readonly TunnelLog _log;
    private readonly TunnelMetrics _metrics;
    private readonly List<Task> _sessions = [];
    private readonly object _gate = new();
    private CancellationTokenSource? _cancellation;
    private TcpListener? _listener;
    private ForwardingRegistry? _forwarding;

    public SshServer(IHostKeyProvider hostKeyProvider, TunnelLog? log = null, TunnelMetrics? metrics = null)
    {
        _hostKeyProvider = hostKeyProvider;
        _log = log ?? new TunnelLog();
        _metrics = metrics ?? new TunnelMetrics();
    }

    public TunnelLog Log => _log;
    public TunnelMetrics Metrics => _metrics;
    public IPEndPoint? LocalEndpoint => _listener?.LocalEndpoint as IPEndPoint;

    public Task StartAsync(TunnelSettings settings, CancellationToken cancellationToken = default)
    {
        settings.Validate();
        if (_listener is not null)
        {
            throw new InvalidOperationException("Server is already running.");
        }

        _hostKeyProvider.LoadOrCreate().Dispose();
        _cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _listener = new TcpListener(settings.BindAddress, settings.Port);
        _listener.Start();
        _forwarding = new ForwardingRegistry(_log);
        var actualEndpoint = (IPEndPoint)_listener.LocalEndpoint;
        var policy = new ConnectionPolicy(actualEndpoint, () => _forwarding.ActiveEndpoints, _log)
        {
            OutboundSourceAddress = settings.OutboundSourceAddress
        };
        _ = Task.Run(() => AcceptLoopAsync(settings, policy, _cancellation.Token));
        _log.Info("server", $"TunnelDesk listening on {actualEndpoint.Address}:{actualEndpoint.Port}.");
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        var cancellation = _cancellation;
        if (cancellation is null)
        {
            return;
        }

        cancellation.Cancel();
        _listener?.Stop();
        if (_forwarding is not null)
        {
            await _forwarding.DisposeAsync().ConfigureAwait(false);
        }

        Task[] sessions;
        lock (_gate)
        {
            sessions = _sessions.ToArray();
        }

        await Task.WhenAll(sessions).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        cancellation.Dispose();
        _cancellation = null;
        _listener = null;
        _forwarding = null;
        _log.Info("server", "TunnelDesk stopped.");
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private async Task AcceptLoopAsync(TunnelSettings settings, ConnectionPolicy policy, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested && _listener is not null && _forwarding is not null)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                var connection = new SshConnection(client, settings, policy, _forwarding, _log, _metrics);
                var task = connection.RunAsync(cancellationToken);
                lock (_gate)
                {
                    _sessions.Add(task);
                }

                _ = task.ContinueWith(completed =>
                {
                    lock (_gate)
                    {
                        _sessions.Remove(completed);
                    }
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.Error("server", $"Accept loop failed: {ex.Message}");
            }
        }
    }
}
