using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Input;
using H.NotifyIcon;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Win32;
using Windows.Graphics;

namespace DeepSeekPeakWarner;

public sealed partial class MainWindow : Window
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "DeepSeekPeakWarner";

    private readonly ObservableCollection<PeakWindowRow> _peakWindowRows = [];
    private readonly DispatcherTimer _timer = new();
    private readonly BitmapImage _peakTrayIcon;
    private readonly BitmapImage _offPeakTrayIcon;
    private AppSettings _settings;
    private DateTime _lastWarned = DateTime.MinValue;
    private bool _exiting;
    private bool? _currentPeakState;

    public ICommand ShowWindowCommand { get; }

    public bool StartMinimizedToTray => _settings.StartMinimizedToTray;

    public MainWindow()
    {
        ShowWindowCommand = new RelayCommand(ShowWindow);
        InitializeComponent();

        _peakTrayIcon = new BitmapImage(new Uri("ms-appx:///Assets/TrayIconPeak.ico"));
        _offPeakTrayIcon = new BitmapImage(new Uri("ms-appx:///Assets/TrayIconOffPeak.ico"));

        AppWindow.Resize(new SizeInt32(860, 920));
        AppWindow.Closing += OnAppWindowClosing;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));

        _settings = AppSettings.Load();
        if (!File.Exists(AppSettings.SettingsPath))
        {
            _settings.StartWithWindows = IsStartupEnabled();
            _settings.Save();
        }

        PopulateSettingsControls();

        TrayIcon.Loaded += (_, _) => Check();
        _timer.Tick += (_, _) => Check();
        ApplyRuntimeSettings();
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

    private void ApplyRuntimeSettings()
    {
        _timer.Stop();
        _timer.Interval = TimeSpan.FromSeconds(_settings.CheckIntervalSeconds);
        _timer.Start();

        ApplyStartupRegistry(_settings.StartWithWindows);
        Check();
    }

    private void Check()
    {
        bool isPeak = Service_PeakTime.IsPeakNow(_settings);
        string processName = _settings.WatchedProcessName;
        bool processOpen = IsProcessRunning(processName);
        string processLabel = GetProcessLabel(processName);

        UpdateStatusVisuals(isPeak);

        if (isPeak)
        {
            DateTime peakEnds = Service_PeakTime.CurrentPeakEndLocal(_settings);
            StatusText.Text = "Peak pricing is active";
            DetailText.Text = $"DeepSeek peak rates are in effect until {peakEnds:h:mm tt} local. {processLabel} is {(processOpen ? "running" : "not running")}.";
            TrayIcon.ToolTipText = $"DeepSeek PEAK until {peakEnds:h:mm tt}";
        }
        else
        {
            DateTime nextPeak = Service_PeakTime.NextPeakStartLocal(_settings);
            string nextPeakText = nextPeak == DateTime.MaxValue
                ? "No upcoming peak window"
                : $"Next peak starts {nextPeak:ddd h:mm tt} local";
            StatusText.Text = "Off-peak pricing";
            DetailText.Text = $"DeepSeek off-peak rates apply. {nextPeakText}. {processLabel} is {(processOpen ? "running" : "not running")}.";
            TrayIcon.ToolTipText = nextPeak == DateTime.MaxValue
                ? "DeepSeek off-peak"
                : $"DeepSeek off-peak. Next peak {nextPeak:ddd h:mm tt}";
        }

        bool shouldWarn = isPeak
            && _settings.WarningsEnabled
            && (!_settings.WarnOnlyWhenProcessOpen || processOpen);
        TimeSpan cooldown = TimeSpan.FromMinutes(_settings.WarnCooldownMinutes);

        if (TrayIcon.IsCreated && shouldWarn && DateTime.Now - _lastWarned >= cooldown)
        {
            _lastWarned = DateTime.Now;
            DateTime peakEnds = Service_PeakTime.CurrentPeakEndLocal(_settings);
            string message = _settings.WarnOnlyWhenProcessOpen
                ? $"{processLabel} is running during DeepSeek PEAK pricing (double) until {peakEnds:h:mm tt}. Consider pausing long agent runs until peak ends."
                : $"DeepSeek PEAK pricing (double) is active until {peakEnds:h:mm tt}. Consider pausing long agent runs until peak ends.";
            TrayIcon.ShowNotification("DeepSeek Peak Time Warning", message);
        }
    }

    private void UpdateStatusVisuals(bool isPeak)
    {
        if (_currentPeakState == isPeak)
        {
            return;
        }

        _currentPeakState = isPeak;
        if (isPeak)
        {
            StatusCard.Background = new SolidColorBrush(ColorHelper.FromArgb(40, 220, 38, 38));
            StatusCard.BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(170, 239, 68, 68));
            StatusDot.Background = new SolidColorBrush(ColorHelper.FromArgb(255, 239, 68, 68));
            StatusBadge.Background = new SolidColorBrush(ColorHelper.FromArgb(255, 220, 38, 38));
            StatusBadgeText.Text = "PEAK 2×";
            TrayIcon.IconSource = _peakTrayIcon;
        }
        else
        {
            StatusCard.Background = new SolidColorBrush(ColorHelper.FromArgb(40, 13, 148, 136));
            StatusCard.BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(170, 20, 184, 166));
            StatusDot.Background = new SolidColorBrush(ColorHelper.FromArgb(255, 20, 184, 166));
            StatusBadge.Background = new SolidColorBrush(ColorHelper.FromArgb(255, 13, 148, 136));
            StatusBadgeText.Text = "OFF-PEAK";
            TrayIcon.IconSource = _offPeakTrayIcon;
        }
    }

    private void PopulateSettingsControls()
    {
        WarningsToggle.IsOn = _settings.WarningsEnabled;
        WarnOnlyWhenOpenRadio.IsChecked = _settings.WarnOnlyWhenProcessOpen;
        WarnAlwaysRadio.IsChecked = !_settings.WarnOnlyWhenProcessOpen;
        ProcessNameBox.Text = _settings.WatchedProcessName;
        CooldownBox.Value = _settings.WarnCooldownMinutes;
        IntervalBox.Value = _settings.CheckIntervalSeconds;
        StartMinimizedToggle.IsOn = _settings.StartMinimizedToTray;
        StartupToggle.IsOn = _settings.StartWithWindows;

        foreach (PeakWindowRow row in _peakWindowRows)
        {
            row.PropertyChanged -= OnPeakWindowRowChanged;
        }

        _peakWindowRows.Clear();
        foreach (PeakWindow window in _settings.PeakWindows)
        {
            AddPeakWindowRow(new PeakWindowRow(window));
        }

        PeakWindowsList.ItemsSource = _peakWindowRows;
        UpdateLocalSchedulePreview();
    }

    private void AddPeakWindowRow(PeakWindowRow row)
    {
        row.PropertyChanged += OnPeakWindowRowChanged;
        _peakWindowRows.Add(row);
    }

    private void OnPeakWindowRowChanged(object? sender, PropertyChangedEventArgs e) => UpdateLocalSchedulePreview();

    private void UpdateLocalSchedulePreview()
    {
        var preview = new AppSettings
        {
            PeakWindows = _peakWindowRows.Select(row => row.ToModel()).ToList(),
        };
        LocalScheduleText.Text = Service_PeakTime.DescribeLocalSchedule(preview);
    }

    private void OnSaveSettingsClicked(object sender, RoutedEventArgs e)
    {
        if (!TryReadSettingsFromControls(out AppSettings candidate, out string error))
        {
            ShowValidationError(error);
            return;
        }

        try
        {
            candidate.Save();
        }
        catch (Exception ex)
        {
            ShowValidationError($"Could not save settings: {ex.Message}");
            return;
        }

        _settings = candidate;
        ValidationText.Visibility = Visibility.Collapsed;
        SettingsStatusText.Text = "Settings saved.";
        ProcessNameBox.Text = _settings.WatchedProcessName;
        ApplyRuntimeSettings();
    }

    private bool TryReadSettingsFromControls(out AppSettings settings, out string error)
    {
        settings = new AppSettings();

        if (!TryGetWholeNumber(CooldownBox.Value, 1, 1440, out int cooldown))
        {
            error = "Warning cooldown must be a whole number of minutes between 1 and 1440.";
            return false;
        }

        if (!TryGetWholeNumber(IntervalBox.Value, 5, 3600, out int interval))
        {
            error = "Check interval must be a whole number of seconds between 5 and 3600.";
            return false;
        }

        settings.WarningsEnabled = WarningsToggle.IsOn;
        settings.WarnCooldownMinutes = cooldown;
        settings.CheckIntervalSeconds = interval;
        settings.StartWithWindows = StartupToggle.IsOn;
        settings.StartMinimizedToTray = StartMinimizedToggle.IsOn;
        settings.WarnOnlyWhenProcessOpen = WarnAlwaysRadio.IsChecked != true;
        settings.WatchedProcessName = ProcessNameBox.Text;
        settings.PeakWindows = _peakWindowRows.Select(row => row.ToModel()).ToList();
        return settings.TryValidate(out error);
    }

    private static bool TryGetWholeNumber(double value, int min, int max, out int result)
    {
        result = 0;
        if (double.IsNaN(value) || double.IsInfinity(value) || value < min || value > max)
        {
            return false;
        }

        if (Math.Abs(value - Math.Round(value)) > 0.0001)
        {
            return false;
        }

        result = (int)Math.Round(value);
        return true;
    }

    private void ShowValidationError(string message)
    {
        ValidationText.Text = message;
        ValidationText.Visibility = Visibility.Visible;
        SettingsStatusText.Text = "Settings not saved.";
    }

    private void OnAddPeakWindowClicked(object sender, RoutedEventArgs e)
    {
        AddPeakWindowRow(new PeakWindowRow(PeakWindow.Default(12, 14)));
        UpdateLocalSchedulePreview();
    }

    private void OnRemovePeakWindowClicked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PeakWindowRow row })
        {
            row.PropertyChanged -= OnPeakWindowRowChanged;
            _peakWindowRows.Remove(row);
            UpdateLocalSchedulePreview();
        }
    }

    private void OnResetPeakWindowsClicked(object sender, RoutedEventArgs e)
    {
        foreach (PeakWindowRow row in _peakWindowRows)
        {
            row.PropertyChanged -= OnPeakWindowRowChanged;
        }

        _peakWindowRows.Clear();
        foreach (PeakWindow window in AppSettings.CreateDefaultPeakWindows())
        {
            AddPeakWindowRow(new PeakWindowRow(window));
        }

        ValidationText.Visibility = Visibility.Collapsed;
        SettingsStatusText.Text = "Peak windows reset to defaults. Save to apply.";
        UpdateLocalSchedulePreview();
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

    private void ApplyStartupRegistry(bool enabled)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null)
            {
                return;
            }

            if (enabled)
            {
                string exePath = Environment.ProcessPath ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(exePath))
                {
                    key.SetValue(RunValueName, $"\"{exePath}\"");
                }
            }
            else
            {
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
            }
        }
        catch
        {
            // Registry access is best effort; the settings file remains the source of truth.
        }
    }

    private static bool IsStartupEnabled()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
        return key?.GetValue(RunValueName) is not null;
    }

    private static bool IsProcessRunning(string processName)
    {
        string name = AppSettings.NormalizeProcessName(processName);
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        Process[] processes = Process.GetProcessesByName(name);
        try
        {
            return processes.Length > 0;
        }
        finally
        {
            foreach (Process process in processes)
            {
                process.Dispose();
            }
        }
    }

    private static string GetProcessLabel(string processName)
    {
        string name = AppSettings.NormalizeProcessName(processName);
        return name.Equals("Code", StringComparison.OrdinalIgnoreCase) ? "VS Code" : name;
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
