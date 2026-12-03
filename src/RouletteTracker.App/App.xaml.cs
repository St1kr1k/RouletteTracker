using System.Windows;

namespace RouletteTracker.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, ex) =>
        {
            MessageBox.Show(ex.Exception.Message, "Roulette Tracker — ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            ex.Handled = true;
        };
        var main = new MainWindow();
        MainWindow = main;
        main.Show();
    }
}
