using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;
using TunnelDesk.App.Commands;
using TunnelDesk.App.Infrastructure;
using TunnelDesk.Core.Configuration;
using TunnelDesk.Core.Diagnostics;
using TunnelDesk.Core.Security;
using TunnelDesk.Core.Ssh;

namespace TunnelDesk.App.ViewModels;

public sealed class MainViewModel : INotifyPropertyChanged
{
    private readonly Dispatcher _dispatcher;
    private readonly JsonSettingsStore _settingsStore = new();
    private readonly TunnelLog _log = new();
    private readonly TunnelMetrics _metrics = new();
    private readonly DispatcherTimer _timer;
    private SshServer? _server;
    private bool _running;
    private string _state = "Stopped";
    private string _host = IPAddress.Loopback.ToString();
    private string _actualPort = "2222";
    private string _password = string.Empty;
    private int _port = 2222;
    private string? _outboundSourceAddress;
    private BindingAddressOption _selectedBindAddress;

    public MainViewModel(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        BindAddresses = new ObservableCollection<BindingAddressOption>(BindingAddressCatalog.ListUsableAddresses());
        var settings = _settingsStore.Load();
        _port = settings.Port;
        _outboundSourceAddress = settings.OutboundSourceAddress;
        _selectedBindAddress = BindAddresses.FirstOrDefault(item => item.Address.ToString() == settings.BindAddress) ?? BindAddresses[0];
        var credentials = CredentialGenerator.Create();
        Username = credentials.Username;
        Password = credentials.Password;
        LogEvents = new ObservableCollection<TunnelLogEvent>();
        _log.EventWritten += (_, item) => _dispatcher.Invoke(() => LogEvents.Add(item));
        StartStopCommand = new AsyncCommand(StartStopAsync);
        CopyHostCommand = new AsyncCommand(() => CopyAsync(Host));
        CopyPortCommand = new AsyncCommand(() => CopyAsync(ActualPort));
        CopyUsernameCommand = new AsyncCommand(() => CopyAsync(Username));
        CopyPasswordCommand = new AsyncCommand(() => CopyAsync(Password));
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => RefreshMetrics(), dispatcher);
        _timer.Start();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<BindingAddressOption> BindAddresses { get; }
    public ObservableCollection<TunnelLogEvent> LogEvents { get; }
    public AsyncCommand StartStopCommand { get; }
    public AsyncCommand CopyHostCommand { get; }
    public AsyncCommand CopyPortCommand { get; }
    public AsyncCommand CopyUsernameCommand { get; }
    public AsyncCommand CopyPasswordCommand { get; }
    public string Username { get; }

    public BindingAddressOption SelectedBindAddress
    {
        get => _selectedBindAddress;
        set
        {
            _selectedBindAddress = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ExposureWarning));
        }
    }

    public int Port
    {
        get => _port;
        set => SetField(ref _port, value);
    }

    public string? OutboundSourceAddress
    {
        get => _outboundSourceAddress;
        set => SetField(ref _outboundSourceAddress, value);
    }

    public string Password
    {
        get => _password;
        private set => SetField(ref _password, value);
    }

    public string State
    {
        get => _state;
        private set => SetField(ref _state, value);
    }

    public string Host
    {
        get => _host;
        private set => SetField(ref _host, value);
    }

    public string ActualPort
    {
        get => _actualPort;
        private set => SetField(ref _actualPort, value);
    }

    public string Endpoint => $"{Host}:{ActualPort}";
    public bool IsStopped => !_running;
    public string StartStopText => _running ? "Stop" : "Start";
    public string ExposureWarning => SelectedBindAddress.ExposesNetwork ? "This binding can expose TunnelDesk beyond this PC. Permit the port in Windows Firewall only when intended." : "Loopback-only: safest default for same-machine NetMod/OpenSSH clients.";
    public string ActiveConnections => $"Active connections: {_metrics.ActiveConnections}";
    public string ActiveChannels => $"Active tunnels: {_metrics.ActiveChannels}";
    public string BytesFromClient => $"Bytes from client: {_metrics.BytesFromClient:N0}";
    public string BytesToClient => $"Bytes to client: {_metrics.BytesToClient:N0}";

    public async Task StopAsync()
    {
        if (_server is not null)
        {
            State = "Stopping";
            await _server.StopAsync().ConfigureAwait(false);
            _server = null;
        }

        _running = false;
        State = "Stopped";
        RaiseState();
    }

    private async Task StartStopAsync()
    {
        if (_running)
        {
            await StopAsync().ConfigureAwait(true);
            return;
        }

        var credentials = CredentialGenerator.Create();
        Password = credentials.Password;
        IPAddress? source = string.IsNullOrWhiteSpace(OutboundSourceAddress) ? null : IPAddress.Parse(OutboundSourceAddress);
        var settings = new TunnelSettings(SelectedBindAddress.Address, Port, Username, Password, source);
        _settingsStore.Save(new AppSettings { BindAddress = SelectedBindAddress.Address.ToString(), Port = Port, OutboundSourceAddress = OutboundSourceAddress });
        _server = new SshServer(new WindowsHostKeyProvider(), _log, _metrics);
        State = "Starting";
        await _server.StartAsync(settings).ConfigureAwait(true);
        var endpoint = _server.LocalEndpoint!;
        Host = endpoint.Address.ToString();
        ActualPort = endpoint.Port.ToString();
        _running = true;
        State = "Running";
        RaiseState();
    }

    private static Task CopyAsync(string value)
    {
        Clipboard.SetText(value);
        return Task.CompletedTask;
    }

    private void RefreshMetrics()
    {
        OnPropertyChanged(nameof(ActiveConnections));
        OnPropertyChanged(nameof(ActiveChannels));
        OnPropertyChanged(nameof(BytesFromClient));
        OnPropertyChanged(nameof(BytesToClient));
        OnPropertyChanged(nameof(Endpoint));
    }

    private void RaiseState()
    {
        OnPropertyChanged(nameof(IsStopped));
        OnPropertyChanged(nameof(StartStopText));
        OnPropertyChanged(nameof(Endpoint));
        StartStopCommand.RaiseCanExecuteChanged();
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
