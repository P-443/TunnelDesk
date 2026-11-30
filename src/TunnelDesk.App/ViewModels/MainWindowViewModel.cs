using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;
using TunnelDesk.App.Infrastructure;
using TunnelDesk.App.Services;
using TunnelDesk.Core.Logging;
using TunnelDesk.Core.Models;
using TunnelDesk.Core.Networking;
using TunnelDesk.Core.Protocol;
using TunnelDesk.Core.Security;

namespace TunnelDesk.App.ViewModels;

public sealed class MainWindowViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly AppLogService _logs;
    private readonly TunnelServer _server = new();
    private readonly DispatcherTimer _telemetryTimer;
    private TunnelCredential _credential = CredentialGenerator.Create();
    private AccountHost _selectedHost;
    private bool _isRunning;
    private string _status = "Stopped";
    private string _lastError = string.Empty;

    public MainWindowViewModel(Dispatcher dispatcher, AppLogService logs)
    {
        _dispatcher = dispatcher;
        _logs = logs;
        HostOptions = new ObservableCollection<AccountHost>(AccountHosts.List());
        _selectedHost = HostOptions[0];

        _server.LogReceived += (_, entry) =>
        {
            if (_dispatcher.CheckAccess()) AddLog(entry);
            else _dispatcher.Invoke(() => AddLog(entry));
        };

        StartCommand = new AsyncRelayCommand(StartAsync, () => !IsRunning);
        StopCommand = new AsyncRelayCommand(StopAsync, () => IsRunning);
        CopyAccountCommand = new AsyncRelayCommand(() => CopyTextAsync(AccountUrl, "Copied account URL."));
        CopyUserCommand = new AsyncRelayCommand(() => CopyTextAsync(UserName, "Copied username."));
        CopyPasswordCommand = new AsyncRelayCommand(() => CopyTextAsync(Password, "Copied password."));
        CopyHostCommand = new AsyncRelayCommand(() => CopyTextAsync(HostAddress, "Copied host."));
        CopyPortCommand = new AsyncRelayCommand(() => CopyTextAsync(Port.ToString(), "Copied port."));
        CopyDetailsCommand = new AsyncRelayCommand(() => CopyTextAsync(SessionSummary, "Copied session details."));
        CopyLogsCommand = new AsyncRelayCommand(CopyLogsAsync);
        CopyTlsProfileCommand = new AsyncRelayCommand(
            () => CopyTextAsync(TlsProfile, "Copied NetMod TLS/SNI profile."));
        CopyUdpGatewayCommand = new AsyncRelayCommand(
            () => CopyTextAsync(UdpGatewayInfo, "Copied UDP gateway details."));

        _telemetryTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _telemetryTimer.Tick += (_, _) => RaiseTelemetry();
        _telemetryTimer.Start();

        AddLog(TunnelLogEntry.Create(TunnelLogSeverity.Info,
            "Ready. Native SSH2 server on 0.0.0.0:443 with password auth, direct-tcpip and tcpip-forward."));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public AsyncRelayCommand StartCommand { get; }
    public AsyncRelayCommand StopCommand { get; }
    public AsyncRelayCommand CopyAccountCommand { get; }
    public AsyncRelayCommand CopyUserCommand { get; }
    public AsyncRelayCommand CopyPasswordCommand { get; }
    public AsyncRelayCommand CopyHostCommand { get; }
    public AsyncRelayCommand CopyPortCommand { get; }
    public AsyncRelayCommand CopyDetailsCommand { get; }
    public AsyncRelayCommand CopyLogsCommand { get; }
    public AsyncRelayCommand CopyTlsProfileCommand { get; }
    public AsyncRelayCommand CopyUdpGatewayCommand { get; }
    public ObservableCollection<TunnelLogEntry> Logs { get; } = [];
    public ObservableCollection<AccountHost> HostOptions { get; }

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            _isRunning = value;
            OnChanged();
            RefreshCommands();
        }
    }

    public string Status { get => _status; private set { _status = value; OnChanged(); } }
    public string UserName => _credential.UserName;
    public string Password => _credential.Password;
    public string BindAddress => TunnelEndpoint.BindAddress;
    public int Port => TunnelEndpoint.Port;
    public string HostAddress => _selectedHost.Address;
    public string AccountUrl => _credential.AccountUrl(HostAddress, Port);
    public string EndpointLabel => $"{TunnelEndpoint.BindAddress}:{Port}";

    public AccountHost SelectedHost
    {
        get => _selectedHost;
        set
        {
            if (value is null || ReferenceEquals(_selectedHost, value)) return;
            _selectedHost = value;
            OnChanged();
            OnChanged(nameof(HostAddress));
            OnChanged(nameof(AccountUrl));
            OnChanged(nameof(TlsProfile));
            OnChanged(nameof(SessionSummary));
        }
    }

    public string LastError { get => _lastError; private set { _lastError = value; OnChanged(); } }
    public string LogDirectory => _logs.LogDirectory;

    public string UdpGatewayStatus
    {
        get
        {
            var snapshot = _server.GetSnapshot();
            return snapshot.UdpGatewayActive
                ? $"Running on 127.0.0.1:{snapshot.UdpGatewayPort} · ↑{snapshot.UdpPacketsUp} ↓{snapshot.UdpPacketsDown}"
                : $"Stopped · starts with SSH on 127.0.0.1:{UdpGatewayService.DefaultPort}";
        }
    }

    public string UdpGatewayInfo
    {
        get
        {
            var snapshot = _server.GetSnapshot();
            int port = snapshot.UdpGatewayPort > 0 ? snapshot.UdpGatewayPort : UdpGatewayService.DefaultPort;
            return $"UDP gateway: 127.0.0.1:{port}{Environment.NewLine}" +
                   $"Protocol: badvpn PacketProto over SSH direct-tcpip{Environment.NewLine}" +
                   $"State: {(snapshot.UdpGatewayActive ? "Running" : "Stopped")}{Environment.NewLine}" +
                   $"Packets up: {snapshot.UdpPacketsUp}{Environment.NewLine}" +
                   $"Packets down: {snapshot.UdpPacketsDown}";
        }
    }

    public string TransportInfo
    {
        get
        {
            var snapshot = _server.GetSnapshot();
            return $"Raw SSH + TLS/SNI on {EndpointLabel} · TLS sessions: {snapshot.TlsSessions}";
        }
    }

    public string TlsProfile =>
        $"Protocol: SSH (TLS/SNI){Environment.NewLine}" +
        $"Host: {HostAddress}{Environment.NewLine}Port: {Port}{Environment.NewLine}" +
        $"SNI: <educational-domain>{Environment.NewLine}" +
        $"Allow insecure certificate: ON{Environment.NewLine}" +
        $"UDPGW host: 127.0.0.1{Environment.NewLine}" +
        $"UDPGW port: {UdpGatewayService.DefaultPort}{Environment.NewLine}" +
        $"Username: {UserName}{Environment.NewLine}Password: {Password}";

    public string EndpointNote =>
        "Listening on all interfaces. Use 127.0.0.1 from this device, or any LAN IPv4 of this device from another device.";

    public string Instructions =>
        "Paste the account URL into NetMod for raw SSH, or copy the TLS/SNI profile. " +
        "The server auto-detects both on port 443. Enable UDPGW 7300 for DNS, UDP and games. " +
        "The account is fixed for this session — copy it after Start.";

    public string SessionSummary =>
        $"Protocol: SSH (raw + TLS/SNI auto-detect){Environment.NewLine}" +
        $"Host: {HostAddress}{Environment.NewLine}Port: {Port}{Environment.NewLine}" +
        $"Username: {UserName}{Environment.NewLine}Password: {Password}{Environment.NewLine}" +
        $"Raw account: {AccountUrl}{Environment.NewLine}{Environment.NewLine}" +
        $"{TlsProfile}{Environment.NewLine}{Environment.NewLine}{UdpGatewayInfo}";

    public int ActiveTunnels => _server.GetSnapshot().ActiveTunnelCount;
    public long BytesSent => _server.GetSnapshot().BytesSent;
    public long BytesReceived => _server.GetSnapshot().BytesReceived;

    public async Task StartAsync()
    {
        try
        {
            if (!await ReservePortAsync()) return;

            var options = new TunnelServerOptions
            {
                BindAddress = TunnelEndpoint.BindAddress,
                Port = TunnelEndpoint.Port,
                UserName = UserName,
                Password = Password
            };

            await _server.StartAsync(options);
            IsRunning = true;
            Status = $"Running on {EndpointLabel}";
            LastError = string.Empty;
            AddLog(TunnelLogEntry.Create(TunnelLogSeverity.Info, Status));
            AddLog(TunnelLogEntry.Create(TunnelLogSeverity.Info, "Active account (stable): " + AccountUrl));
            AddLog(TunnelLogEntry.Create(TunnelLogSeverity.Info,
                "UDP gateway on 127.0.0.1:7300 is ready. TLS/SNI is auto-detected on the same port."));
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Status = "Start failed";
            AddLog(TunnelLogEntry.Create(TunnelLogSeverity.Error, "Start failed.", ex.Message));
        }
    }

    private async Task<bool> ReservePortAsync()
    {
        var owner = WindowsPortOwner.Find(Port);
        if (owner is null) return true;

        string detail = string.IsNullOrWhiteSpace(owner.Path) ? string.Empty : $"\nPath: {owner.Path}";
        var answer = MessageBox.Show(
            $"Port {Port} is in use by {owner.ProcessName} (PID {owner.ProcessId}).{detail}\n\n" +
            "TunnelDesk will stop that process and take port 443. No other port will be used.\n\nContinue?",
            "Port 443 is in use", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes)
        {
            string message = $"Start cancelled: port {Port} is used by {owner.ProcessName} (PID {owner.ProcessId}).";
            LastError = message;
            Status = "Port busy";
            AddLog(TunnelLogEntry.Create(TunnelLogSeverity.Warning, message));
            return false;
        }

        var release = PortReleaser.Release(owner);
        AddLog(TunnelLogEntry.Create(release.Released ? TunnelLogSeverity.Warning : TunnelLogSeverity.Error,
            release.Message));
        if (!release.Released)
        {
            LastError = release.Message;
            Status = "Port busy";
            return false;
        }

        for (int attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                var probe = new TcpListener(IPAddress.Any, Port);
                probe.Start();
                probe.Stop();
                return true;
            }
            catch (SocketException)
            {
                await Task.Delay(150);
            }
        }

        throw new IOException($"Port {Port} is still busy after stopping {owner.ProcessName}.");
    }

    public async Task StopAsync()
    {
        await _server.StopAsync();
        IsRunning = false;
        Status = "Stopped";
        RaiseTelemetry();
    }

    public async Task ShutdownAsync() => await StopAsync();

    private Task CopyTextAsync(string value, string message)
    {
        Clipboard.SetText(value);
        AddLog(TunnelLogEntry.Create(TunnelLogSeverity.Info, message));
        return Task.CompletedTask;
    }

    private Task CopyLogsAsync()
    {
        string text = string.Join(Environment.NewLine, Logs.Select(entry =>
            $"[{entry.Timestamp:u}] {entry.Severity}: {entry.Message} {entry.Detail}"));
        return CopyTextAsync(text, "Copied logs.");
    }

    private void AddLog(TunnelLogEntry entry)
    {
        Logs.Insert(0, entry);
        while (Logs.Count > 300) Logs.RemoveAt(Logs.Count - 1);
        _logs.Write(entry);
        RaiseTelemetry();
    }

    private void RaiseTelemetry()
    {
        OnChanged(nameof(ActiveTunnels));
        OnChanged(nameof(BytesSent));
        OnChanged(nameof(BytesReceived));
        OnChanged(nameof(UdpGatewayStatus));
        OnChanged(nameof(UdpGatewayInfo));
        OnChanged(nameof(TransportInfo));
    }

    private void RefreshCommands()
    {
        StartCommand.RaiseCanExecuteChanged();
        StopCommand.RaiseCanExecuteChanged();
    }

    private void OnChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public async ValueTask DisposeAsync()
    {
        _telemetryTimer.Stop();
        await _server.DisposeAsync();
    }
}
