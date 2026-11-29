using System.ComponentModel;
using System.Windows;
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
}
