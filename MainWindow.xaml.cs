using System.Diagnostics;
using System.Windows.Input;
using H.NotifyIcon;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;
using Windows.Graphics;

namespace DeepSeekPeakWarner;

public sealed partial class MainWindow : Window
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan WarnCooldown = TimeSpan.FromMinutes(30);
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "DeepSeekPeakWarner";

    private readonly DispatcherTimer _timer = new() { Interval = CheckInterval };
    private DateTime _lastWarned = DateTime.MinValue;
    private bool _exiting;

    public ICommand ShowWindowCommand { get; }

    public MainWindow()
    {
        ShowWindowCommand = new RelayCommand(ShowWindow);
        InitializeComponent();

        AppWindow.Resize(new SizeInt32(520, 560));
        AppWindow.Closing += OnAppWindowClosing;

        StartupToggle.IsOn = IsStartupEnabled();

        _timer.Tick += (_, _) => Check();
        _timer.Start();
        Check();
    }

    /// <summary>Creates the tray icon and timer without showing the window.</summary>
    public void StartHiddenToTray()
    {
        // Force the XAML tree (and therefore the TaskbarIcon) to load,
        // then keep the window hidden. The tray icon stays visible.
        Activate();
        AppWindow.Hide();
    }

    private void ShowWindow()
    {
        AppWindow.Show();
        Activate();
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        // Closing the window hides to tray; Exit from the tray menu quits.
        if (!_exiting)
        {
            args.Cancel = true;
            AppWindow.Hide();
        }
    }

    private void Check()
    {
        bool isPeak = Service_PeakTime.IsPeakNow();
        bool vsCodeOpen = Process.GetProcessesByName("Code").Length > 0;

        if (isPeak)
        {
            DateTime peakEnds = Service_PeakTime.CurrentPeakEndLocal();
            StatusText.Text = "PEAK pricing now (double)";
            DetailText.Text = $"Peak ends {peakEnds:h:mm tt} local. VS Code is {(vsCodeOpen ? "open" : "not open")}.";
            TrayIcon.ToolTipText = $"DeepSeek PEAK until {peakEnds:h:mm tt}";
        }
        else
        {
            DateTime nextPeak = Service_PeakTime.NextPeakStartLocal();
            StatusText.Text = "Off-peak (half price)";
            DetailText.Text = $"Next peak starts {nextPeak:ddd h:mm tt} local. VS Code is {(vsCodeOpen ? "open" : "not open")}.";
            TrayIcon.ToolTipText = $"DeepSeek off-peak. Next peak {nextPeak:ddd h:mm tt}";
        }

        if (isPeak && vsCodeOpen && WarnToggle.IsOn
            && DateTime.Now - _lastWarned >= WarnCooldown)
        {
            _lastWarned = DateTime.Now;
            DateTime peakEnds = Service_PeakTime.CurrentPeakEndLocal();
            TrayIcon.ShowNotification(
                "DeepSeek Peak Time Warning",
                $"VS Code is open during DeepSeek PEAK pricing (double) until {peakEnds:h:mm tt}. " +
                "Consider pausing long Copilot agent runs until peak ends.");
        }
    }

    private void OnShowClicked(object sender, RoutedEventArgs e) => ShowWindow();

    private void OnHideClicked(object sender, RoutedEventArgs e) => AppWindow.Hide();

    private void OnCheckNowClicked(object sender, RoutedEventArgs e) => Check();

    private void OnExitClicked(object sender, RoutedEventArgs e)
    {
        _exiting = true;
        _timer.Stop();
        TrayIcon.Dispose();
        Close();
    }

    private void OnStartupToggled(object sender, RoutedEventArgs e)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null)
            {
                return;
            }

            if (StartupToggle.IsOn)
            {
                string exePath = Environment.ProcessPath ?? string.Empty;
                key.SetValue(RunValueName, $"\"{exePath}\"");
            }
            else
            {
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
            }
        }
        catch
        {
            // Registry write failed; leave the toggle as the user set it
            // and let the next launch re-read the real state.
        }
    }

    private static bool IsStartupEnabled()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
        return key?.GetValue(RunValueName) is not null;
    }

    private sealed class RelayCommand(Action execute) : ICommand
    {
        event EventHandler? ICommand.CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => execute();
    }
}
