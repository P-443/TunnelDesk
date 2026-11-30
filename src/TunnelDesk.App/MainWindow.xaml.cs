using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using TunnelDesk.App.Services;
using TunnelDesk.App.ViewModels;

namespace TunnelDesk.App;

public partial class MainWindow : Window
{
    private const int ImmersiveDarkMode = 20;
    private const int ImmersiveDarkModeLegacy = 19;

    private readonly MainWindowViewModel _viewModel;

    public MainWindow(AppLogService logs)
    {
        InitializeComponent();
        _viewModel = new MainWindowViewModel(Dispatcher, logs);
        DataContext = _viewModel;
        UpdateNav();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr handle = new WindowInteropHelper(this).Handle;
        int enabled = 1;
        if (DwmSetWindowAttribute(handle, ImmersiveDarkMode, ref enabled, sizeof(int)) != 0)
        {
            DwmSetWindowAttribute(handle, ImmersiveDarkModeLegacy, ref enabled, sizeof(int));
        }
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        IsEnabled = false;
        await _viewModel.ShutdownAsync();
        await _viewModel.DisposeAsync();
        base.OnClosing(e);
    }

    private void ShowProfile(object sender, RoutedEventArgs e) => MainTabs.SelectedIndex = 0;

    private void ShowAccount(object sender, RoutedEventArgs e) => MainTabs.SelectedIndex = 1;

    private void ShowLogs(object sender, RoutedEventArgs e) => MainTabs.SelectedIndex = 2;

    private void ResetHost(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel && viewModel.HostOptions.Count > 0)
            viewModel.SelectedHost = viewModel.HostOptions[0];
    }

    private void MainTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HeaderTitle is null) return;
        HeaderTitle.Text = MainTabs.SelectedIndex switch
        {
            1 => "Account",
            2 => "Logs",
            _ => "SSH Profile"
        };
        UpdateNav();
    }

    private void UpdateNav()
    {
        if (NavProfile is null || NavAccount is null || NavLogs is null) return;
        NavProfile.Tag = MainTabs.SelectedIndex == 0 ? "active" : null;
        NavAccount.Tag = MainTabs.SelectedIndex == 1 ? "active" : null;
        NavLogs.Tag = MainTabs.SelectedIndex == 2 ? "active" : null;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
