using System.IO;
using System.Windows;
using System.Windows.Threading;
using TunnelDesk.App.Services;

namespace TunnelDesk.App;

public partial class App : Application
{
    private AppLogService? _logs;

    protected override void OnStartup(StartupEventArgs e)
    {
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        _logs = AppLogService.CreateDefault();
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) => _logs.WriteStartupFailure(args.ExceptionObject as Exception ?? new Exception("Unknown domain failure"));
        TaskScheduler.UnobservedTaskException += (_, args) => { _logs.WriteStartupFailure(args.Exception); args.SetObserved(); };

        try
        {
            base.OnStartup(e);
            var window = new MainWindow(_logs);
            MainWindow = window;
            window.Show();
            _logs.Info("Main window shown.");
        }
        catch (Exception ex)
        {
            string path = _logs.WriteStartupFailure(ex);
            MessageBox.Show($"TunnelDesk could not start.\n\nA startup log was written to:\n{path}\n\n{ex.Message}", "TunnelDesk startup failure", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        string path = _logs?.WriteStartupFailure(e.Exception) ?? Path.Combine(AppLogService.DefaultLogDirectory, "startup.log");
        MessageBox.Show($"TunnelDesk hit an unexpected UI error.\n\nLog: {path}\n\n{e.Exception.Message}", "TunnelDesk", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
