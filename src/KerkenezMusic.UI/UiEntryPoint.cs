using System.Windows;
using KerkenezMusic.Core.Services;

namespace KerkenezMusic.UI;

public static class UiEntryPoint
{
    [STAThread]
    public static int Run(string[] args)
    {
        var app = new Application
        {
            ShutdownMode = ShutdownMode.OnMainWindowClose
        };

        app.DispatcherUnhandledException += (_, e) =>
        {
            AppLogger.Error("UI", $"Unhandled UI exception: {e.Exception.Message}");
            e.Handled = true;
        };

        var themeUri = new Uri("pack://application:,,,/KerkenezMusic.UI;component/Theme/FrostedDarkTheme.xaml", UriKind.Absolute);
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = themeUri });

        var mainWindow = new MainWindow();
        app.MainWindow = mainWindow;
        mainWindow.Show();

        return app.Run();
    }
}
