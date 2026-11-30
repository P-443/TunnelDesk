using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;
using TunnelDesk.App.Infrastructure;
using TunnelDesk.App.Services;
using TunnelDesk.Core.Logging;
using TunnelDesk.Core.Models;
using TunnelDesk.Core.Protocol;
using TunnelDesk.Core.Security;

namespace TunnelDesk.App.ViewModels;

public sealed record BindOption(string Display, string Address);

public sealed class MainWindowViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly AppLogService _logs;
    private readonly TunnelServer _server = new();
    private readonly DispatcherTimer _telemetryTimer;
    private TunnelCredential _credential = CredentialGenerator.Create();
    private BindOption _selectedBindOption;
    private int _port = 2222;
    private bool _isRunning;
    private string _status = "Stopped";
    private string _lastError = string.Empty;

    public MainWindowViewModel(Dispatcher dispatcher, AppLogService logs)
    {
        _dispatcher = dispatcher;
        _logs = logs;
        BindOptions = BuildBindOptions();
        _selectedBindOption = BindOptions[0];

        _server.LogReceived += (_, entry) =>
        {
            if (_dispatcher.CheckAccess()) AddLog(entry);
            else _dispatcher.Invoke(() => AddLog(entry));
        };

        StartCommand = new AsyncRelayCommand(StartAsync, () => !IsRunning);
        StopCommand = new AsyncRelayCommand(StopAsync, () => IsRunning);
        CopyAccountCommand = new AsyncRelayCommand(CopyAccountAsync);
        CopyUserCommand = new AsyncRelayCommand(CopyTextAsync(UserName));
        CopyPasswordCommand = new AsyncRelayCommand(CopyTextAsync(Password));

        _telemetryTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _telemetryTimer.Tick += (_, _) => RaiseTelemetry();
        _telemetryTimer.Start();

        AddLog(TunnelLogEntry.Create(TunnelLogSeverity.Info,
            "Ready. Native SSH2 server with password auth, direct-tcpip and tcpip-forward."));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public AsyncRelayCommand StartCommand { get; }
    public AsyncRelayCommand StopCommand { get; }
    public AsyncRelayCommand CopyAccountCommand { get; }
    public AsyncRelayCommand CopyUserCommand { get; }
    public AsyncRelayCommand CopyPasswordCommand { get; }
    public ObservableCollection<TunnelLogEntry> Logs { get; } = [];
    public ObservableCollection<BindOption> BindOptions { get; }

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            _isRunning = value;
            OnChanged();
            OnChanged(nameof(CanEdit));
            RefreshCommands();
        }
    }

    public bool CanEdit => !IsRunning;
    public string Status { get => _status; private set { _status = value; OnChanged(); } }
    public string UserName => _credential.UserName;
    public string Password => _credential.Password;
    public string BindAddress => SelectedBindOption.Address;
    public string AccountUrl => _credential.AccountUrl(BindAddress, Port);

    public BindOption SelectedBindOption
    {
        get => _selectedBindOption;
        set
        {
            if (value is null || ReferenceEquals(_selectedBindOption, value)) return;
            _selectedBindOption = value;
            OnChanged();
            OnChanged(nameof(BindAddress));
            OnChanged(nameof(AccountUrl));
            OnChanged(nameof(FirewallWarning));
        }
    }

    public int Port
    {
        get => _port;
        set
        {
            _port = value;
            OnChanged();
            OnChanged(nameof(AccountUrl));
        }
    }

    public string LastError { get => _lastError; private set { _lastError = value; OnChanged(); } }
    public string LogDirectory => _logs.LogDirectory;

    public string Instructions =>
        "Paste the account URL into NetMod. Protocol: SSH. Server: native SSH2 (RFC 4253). " +
        "Auth: password. Forwarding: direct-tcpip + tcpip-forward. No SOCKS proxy port is exposed.";

    public int ActiveTunnels => _server.GetSnapshot().ActiveTunnelCount;
    public long BytesSent => _server.GetSnapshot().BytesSent;
    public long BytesReceived => _server.GetSnapshot().BytesReceived;

    public string FirewallWarning => BindAddress == "127.0.0.1"
        ? "Loopback mode accepts same-machine clients only."
        : "This address is reachable from your network. Open Windows Firewall only for trusted networks.";

    public async Task StartAsync()
    {
        try
        {
            if (Port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(Port), "Port must be 1-65535.");

            _credential = CredentialGenerator.Create();
            OnChanged(nameof(UserName));
            OnChanged(nameof(Password));
            OnChanged(nameof(AccountUrl));

            var options = new TunnelServerOptions
            {
                BindAddress = BindAddress,
                Port = Port,
                UserName = UserName,
                Password = Password
            };

            await _server.StartAsync(options);
            var endpoint = _server.ListenerEndpoints.FirstOrDefault();
            if (endpoint is not null) Port = endpoint.Port;

            IsRunning = true;
            Status = $"Running on {BindAddress}:{Port}";
            LastError = string.Empty;
            AddLog(TunnelLogEntry.Create(TunnelLogSeverity.Info, Status));
            AddLog(TunnelLogEntry.Create(TunnelLogSeverity.Info, "Account: " + AccountUrl));
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            AddLog(TunnelLogEntry.Create(TunnelLogSeverity.Error, "Start failed.", ex.Message));
        }
    }

    public async Task StopAsync()
    {
        await _server.StopAsync();
        IsRunning = false;
        Status = "Stopped";
        RaiseTelemetry();
    }

    public async Task ShutdownAsync() => await StopAsync();

    private Task CopyAccountAsync()
    {
        Clipboard.SetText(AccountUrl);
        AddLog(TunnelLogEntry.Create(TunnelLogSeverity.Info, "Copied SSH account URL."));
        return Task.CompletedTask;
    }

    private Func<Task> CopyTextAsync(string value) => () =>
    {
        Clipboard.SetText(value);
        AddLog(TunnelLogEntry.Create(TunnelLogSeverity.Info, "Copied credential field."));
        return Task.CompletedTask;
    };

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
    }

    private void RefreshCommands()
    {
        StartCommand.RaiseCanExecuteChanged();
        StopCommand.RaiseCanExecuteChanged();
    }

    private static ObservableCollection<BindOption> BuildBindOptions()
    {
        var options = new ObservableCollection<BindOption>
        {
            new("Loopback — 127.0.0.1 (same machine only)", "127.0.0.1"),
            new("All interfaces — 0.0.0.0", "0.0.0.0")
        };

        try
        {
            foreach (var address in Dns.GetHostAddresses(Dns.GetHostName())
                         .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
                         .Distinct()
                         .OrderBy(a => a.ToString()))
            {
                options.Add(new BindOption($"LAN IPv4 — {address}", address.ToString()));
            }
        }
        catch (SocketException)
        {
            // LAN addresses are optional; loopback and 0.0.0.0 remain available.
        }

        return options;
    }

    private void OnChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public async ValueTask DisposeAsync()
    {
        _telemetryTimer.Stop();
        await _server.DisposeAsync();
    }
}
