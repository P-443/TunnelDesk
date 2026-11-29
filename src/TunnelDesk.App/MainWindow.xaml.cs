using System.Windows;
using TunnelDesk.App.ViewModels;

namespace TunnelDesk.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow()
    {
        InitializeComponent();
        _viewModel = new MainViewModel(Dispatcher);
        DataContext = _viewModel;
    }

    protected override async void OnClosed(EventArgs e)
    {
        await _viewModel.StopAsync().ConfigureAwait(false);
        base.OnClosed(e);
    }
}
