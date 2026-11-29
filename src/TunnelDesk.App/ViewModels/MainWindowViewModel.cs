using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net;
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

public sealed class MainWindowViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly AppLogService _logs;
    private readonly TunnelServer _server = new();
    private TunnelCredential _credential = CredentialGenerator.Create();
    private TunnelBindMode _bindMode = TunnelBindMode.Loopback;
    private int _port = 2222;
    private bool _isRunning;
    private string _status = "Stopped";
    private string _lastError = string.Empty;

    public MainWindowViewModel(Dispatcher dispatcher, AppLogService logs)
    {
        _dispatcher = dispatcher;
        _logs = logs;
        _server.LogReceived += (_, entry) => _dispatcher.Invoke(() => AddLog(entry));
        StartCommand = new AsyncRelayCommand(StartAsync, () => !IsRunning);
        StopCommand = new AsyncRelayCommand(StopAsync, () => IsRunning);
        CopyCommand = new AsyncRelayCommand(CopyInstructionsAsync);
        AddLog(TunnelLogEntry.Create(TunnelLogSeverity.Info, "Ready. Use ssh -D on your SSH client to create SOCKS5."));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public AsyncRelayCommand StartCommand { get; }
    public AsyncRelayCommand StopCommand { get; }
    public AsyncRelayCommand CopyCommand { get; }
    public ObservableCollection<TunnelLogEntry> Logs { get; } = [];

    public bool IsRunning { get => _isRunning; private set { _isRunning = value; OnChanged(); OnChanged(nameof(CanEdit)); RefreshCommands(); } }
    public bool CanEdit => !IsRunning;
    public string Status { get => _status; private set { _status = value; OnChanged(); } }
    public string UserName => _credential.UserName;
    public string Password => _credential.Password;
    public string BindAddress => BindMode == TunnelBindMode.AllInterfaces ? "0.0.0.0" : "127.0.0.1";
    public TunnelBindMode BindMode { get => _bindMode; set { _bindMode = value; OnChanged(); OnChanged(nameof(BindModeName)); OnChanged(nameof(BindAddress)); OnChanged(nameof(Instructions)); RaiseTelemetry(); } }
    public string BindModeName
    {
        get => BindMode.ToString();
        set
        {
            if (Enum.TryParse<TunnelBindMode>(value, out var mode)) BindMode = mode;
        }
    }
    public int Port { get => _port; set { _port = value; OnChanged(); OnChanged(nameof(Instructions)); } }
    public string LastError { get => _lastError; private set { _lastError = value; OnChanged(); } }
    public string LogDirectory => _logs.LogDirectory;
    public string Instructions => $"SSH client owns SOCKS5: ssh -N -D 127.0.0.1:1080 {UserName}@{BindAddress} -p {Port}";
    public int ActiveTunnels => _server.GetSnapshot().ActiveTunnelCount;
    public long BytesSent => _server.GetSnapshot().BytesSent;
    public long BytesReceived => _server.GetSnapshot().BytesReceived;
    public string FirewallWarning => BindMode == TunnelBindMode.AllInterfaces ? "All-interface mode exposes the SSH port to your network. Allow Windows Firewall only for trusted networks." : "Loopback mode accepts same-machine clients only.";

    public async Task StartAsync()
    {
        try
        {
            _credential = CredentialGenerator.Create();
            OnChanged(nameof(UserName)); OnChanged(nameof(Password)); OnChanged(nameof(Instructions));
            var options = new TunnelServerOptions { BindMode = BindMode, BindAddress = BindAddress, Port = Port, UserName = UserName, Password = Password };
            await _server.StartAsync(options);
            IsRunning = true;
            Status = $"Running on {BindAddress}:{Port}";
            LastError = string.Empty;
            AddLog(TunnelLogEntry.Create(TunnelLogSeverity.Info, Status));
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

    private Task CopyInstructionsAsync()
    {
        Clipboard.SetText(Instructions + Environment.NewLine + $"Password: {Password}");
        AddLog(TunnelLogEntry.Create(TunnelLogSeverity.Info, "Copied SSH instructions and password to clipboard."));
        return Task.CompletedTask;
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
        OnChanged(nameof(ActiveTunnels)); OnChanged(nameof(BytesSent)); OnChanged(nameof(BytesReceived)); OnChanged(nameof(FirewallWarning));
    }

    private void RefreshCommands()
    {
        StartCommand.RaiseCanExecuteChanged();
        StopCommand.RaiseCanExecuteChanged();
    }

    private void OnChanged([CallerMemberName] string? propertyName = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    public async ValueTask DisposeAsync() => await _server.DisposeAsync();
}
