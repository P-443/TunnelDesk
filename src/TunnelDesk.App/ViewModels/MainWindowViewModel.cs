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
    private TunnelCredential _credential = CredentialGenerator.Create();
    private AccountHost _selectedHost;
    private OutboundInterfaceOption _selectedOutboundInterface = null!;
    private bool _isRunning;
    private string _status = "Stopped";
    private string _lastError = string.Empty;

    public MainWindowViewModel(Dispatcher dispatcher, AppLogService logs)
    {
        _dispatcher = dispatcher;
        _logs = logs;
        HostOptions = new ObservableCollection<AccountHost>(AccountHosts.List());
        _selectedHost = HostOptions[0];
        OutboundInterfaceOptions = new ObservableCollection<OutboundInterfaceOption>();
        RefreshOutboundInterfaces();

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
    public ObservableCollection<OutboundInterfaceOption> OutboundInterfaceOptions { get; }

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

    public OutboundInterfaceOption SelectedOutboundInterface
    {
        get => _selectedOutboundInterface;
        set
        {
            if (value is null || ReferenceEquals(_selectedOutboundInterface, value)) return;
            _selectedOutboundInterface = value;
            OnChanged();
            OnChanged(nameof(SessionSummary));
            OnChanged(nameof(UdpGatewayInfo));
            if (IsRunning)
            {
                AddLog(TunnelLogEntry.Create(TunnelLogSeverity.Warning,
                    "Outbound interface selection will apply next time you press Start."));
            }
        }
    }

    public string LastError { get => _lastError; private set { _lastError = value; OnChanged(); } }
    public string LogDirectory => _logs.LogDirectory;

    public string OutboundInterfaceStatus => _server.IsRunning
        ? _server.OutboundInterface.Description
        : SelectedOutboundInterface.Display;

    public string SamePcWarning =>
        "لو هتختبر SNI تعليمي/zero-rated على نفس الـ ISP ونفس الجهاز: NetMod هيمرر SSH local، " +
        "لكن الترافيك الخارجي هيطلع من كرت النت الأساسي المختار. فلترة SNI/whitelist قرار الشبكة/الـ ISP مش TunnelDesk.";

    public string UdpGatewayInfo
    {
        get
        {
            var snapshot = _server.GetSnapshot();
            int port = snapshot.UdpGatewayPort > 0 ? snapshot.UdpGatewayPort : UdpGatewayService.DefaultPort;
            string outbound = IsRunning ? _server.OutboundInterface.Description : SelectedOutboundInterface.Display;
            return $"UDP gateway: 127.0.0.1:{port}{Environment.NewLine}" +
                   $"Protocol: badvpn PacketProto over SSH direct-tcpip{Environment.NewLine}" +
                   $"State: {(snapshot.UdpGatewayActive ? "Running" : "Stopped")}{Environment.NewLine}" +
                   $"Outbound NIC: {outbound}";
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

    public string SessionSummary =>
        $"Protocol: SSH (raw + TLS/SNI auto-detect){Environment.NewLine}" +
        $"Host: {HostAddress}{Environment.NewLine}Port: {Port}{Environment.NewLine}" +
        $"Username: {UserName}{Environment.NewLine}Password: {Password}{Environment.NewLine}" +
        $"Raw account: {AccountUrl}{Environment.NewLine}" +
        $"Outbound NIC: {(IsRunning ? _server.OutboundInterface.Description : SelectedOutboundInterface.Display)}{Environment.NewLine}{Environment.NewLine}" +
        $"{TlsProfile}{Environment.NewLine}{Environment.NewLine}{UdpGatewayInfo}";

    public async Task StartAsync()
    {
        try
        {
            if (!await ReservePortAsync()) return;
            RefreshOutboundInterfaces();

            var options = new TunnelServerOptions
            {
                BindAddress = TunnelEndpoint.BindAddress,
                Port = TunnelEndpoint.Port,
                UserName = UserName,
                Password = Password,
                OutboundInterfaceName = SelectedOutboundInterface.IsAutomatic
                    ? null
                    : SelectedOutboundInterface.Name
            };

            await _server.StartAsync(options);
            IsRunning = true;
            Status = $"Running on {EndpointLabel}";
            LastError = string.Empty;
            OnChanged(nameof(OutboundInterfaceStatus));
            OnChanged(nameof(SessionSummary));
            OnChanged(nameof(UdpGatewayInfo));
            AddLog(TunnelLogEntry.Create(TunnelLogSeverity.Info, Status));
            AddLog(TunnelLogEntry.Create(TunnelLogSeverity.Info,
                $"Outbound NIC: {_server.OutboundInterface.Description}."));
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
        OnChanged(nameof(OutboundInterfaceStatus));
        OnChanged(nameof(SessionSummary));
        OnChanged(nameof(UdpGatewayInfo));
    }

    private void RefreshOutboundInterfaces()
    {
        string selected = _selectedOutboundInterface?.Name ?? OutboundRouting.AutoName;
        var interfaces = OutboundRouting.ListInterfaces(includeVirtual: true);
        OutboundInterface? detected = OutboundRouting.Detect();

        OutboundInterfaceOptions.Clear();
        OutboundInterfaceOptions.Add(new OutboundInterfaceOption(
            OutboundRouting.AutoName,
            detected is null || detected.IsAutomatic
                ? "Automatic (primary internet NIC)"
                : $"Automatic ({detected.Description})",
            true,
            detected?.IsAutomatic != false && OutboundRouting.IsVirtualName(detected?.Name ?? string.Empty)));

        foreach (OutboundInterface nic in interfaces)
        {
            bool virtualNic = OutboundRouting.IsVirtualName(nic.Name);
            string suffix = virtualNic ? " [virtual/VPN]" : string.Empty;
            OutboundInterfaceOptions.Add(new OutboundInterfaceOption(
                nic.Name, $"{nic.Description}{suffix}", false, virtualNic));
        }

        SelectedOutboundInterface =
            OutboundInterfaceOptions.FirstOrDefault(i =>
                i.Name.Equals(selected, StringComparison.OrdinalIgnoreCase)) ??
            OutboundInterfaceOptions[0];
        OnChanged(nameof(OutboundInterfaceStatus));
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
        await _server.DisposeAsync();
    }
}

public sealed record OutboundInterfaceOption(
    string Name, string Display, bool IsAutomatic, bool IsVirtual);

