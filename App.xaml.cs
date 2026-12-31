using Microsoft.UI.Xaml;

namespace DeepSeekPeakWarner;

public partial class App : Application
{
    private MainWindow? _window;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();

        // Start minimized to the system tray: create the window (so the
        // tray icon and timer exist) but do not show it.
        _window.StartHiddenToTray();
    }
}
