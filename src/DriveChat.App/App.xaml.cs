using System.Windows;
using DriveChat.Core;

namespace DriveChat.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Until the main window exists, closing the welcome dialog must not end the app.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var settings = LoadSettings() ?? WelcomeDialog.Ask();
        if (settings is null)
        {
            Shutdown();
            return;
        }
        MainWindow = new MainWindow(settings);
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        MainWindow.Show();
    }

    private static Settings? LoadSettings()
    {
        try { return Settings.Load(); }
        catch (Exception e) when (ChatException.IsShown(e))
        {
            MessageBox.Show(e.Message, "DriveChat", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
    }
}
