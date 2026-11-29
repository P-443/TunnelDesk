using System.Net;
using TunnelDesk.Core.Forwarding;
using TunnelDesk.Core.Logging;
using TunnelDesk.Core.Models;
using TunnelDesk.Core.Security;

namespace TunnelDesk.Core.Protocol;

public sealed class TunnelServer : IAsyncDisposable
{
    private readonly List<IPEndPoint> _listeners = [];
    private readonly List<SshSession> _sessions = [];
    private CancellationTokenSource? _cts;
    private TunnelServerOptions? _options;
    private string? _lastError;

    public event EventHandler<TunnelLogEntry>? LogReceived;
    public TunnelMetrics Metrics { get; } = new();
    public bool IsRunning => _cts is not null && !_cts.IsCancellationRequested;
    public IReadOnlyList<IPEndPoint> ListenerEndpoints => _listeners;

    public async Task<TunnelStatusSnapshot> StartAsync(TunnelServerOptions options, CancellationToken cancellationToken = default)
    {
        if (IsRunning) return GetSnapshot();
        var hostKey = new HostKeyStore(options.HostKeyPath);
        await hostKey.LoadOrCreateAsync(cancellationToken).ConfigureAwait(false);
        _options = options;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _listeners.Clear();
        var address = IPAddress.Parse(options.BindAddress);
        _listeners.Add(new IPEndPoint(address, options.Port));
        Log(TunnelLogSeverity.Info, $"TunnelDesk SSH boundary started on {options.BindAddress}:{options.Port} for user {options.UserName}.");
        return GetSnapshot();
    }

    public bool ValidateCredential(string userName, string password)
    {
        if (_options is null) return false;
        return string.Equals(_options.UserName, userName, StringComparison.Ordinal) &&
               string.Equals(_options.Password, password, StringComparison.Ordinal);
    }

    public SshSession CreateSession(string userName, string password)
    {
        if (!ValidateCredential(userName, password))
        {
            Metrics.AddError();
            _lastError = "Authentication failed.";
            Log(TunnelLogSeverity.Warning, "Rejected SSH login with invalid credentials.");
            throw new UnauthorizedAccessException(_lastError);
        }
        var session = new SshSession();
        _sessions.Add(session);
        Log(TunnelLogSeverity.Info, $"SSH session {session.Id} opened.");
        return session;
    }

    public LoopGuard CreateLoopGuard() => new(() => _listeners, e => LogReceived?.Invoke(this, e));

    public TunnelStatusSnapshot GetSnapshot()
    {
        var options = _options ?? new TunnelServerOptions();
        return Metrics.Snapshot(IsRunning, options.BindAddress, options.Port, options.UserName, _lastError);
    }

    public async Task StopAsync()
    {
        if (_cts is null) return;
        _cts.Cancel();
        foreach (var session in _sessions.ToArray()) await session.DisposeAsync().ConfigureAwait(false);
        _sessions.Clear();
        _listeners.Clear();
        _cts.Dispose();
        _cts = null;
        Log(TunnelLogSeverity.Info, "TunnelDesk SSH boundary stopped.");
    }

    private void Log(TunnelLogSeverity severity, string message, string? detail = null) => LogReceived?.Invoke(this, TunnelLogEntry.Create(severity, message, detail));

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
}
