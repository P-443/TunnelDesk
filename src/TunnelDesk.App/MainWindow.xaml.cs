using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using TunnelDesk.App.Services;
using TunnelDesk.App.ViewModels;

namespace TunnelDesk.App;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel;

    public MainWindow(AppLogService logs)
    {
        InitializeComponent();
        _viewModel = new MainWindowViewModel(Dispatcher, logs);
        DataContext = _viewModel;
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
    }
}
