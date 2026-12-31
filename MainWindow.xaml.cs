using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using H.NotifyIcon;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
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
    private readonly DispatcherTimer _moneyTimer = new();
    private readonly BitmapImage _peakTrayIcon;
    private readonly BitmapImage _offPeakTrayIcon;
    private AppSettings _settings;
    private DateTime _lastWarned = DateTime.MinValue;
    private DateTime _lastLowBalanceWarning = DateTime.MinValue;
    private bool _exiting;
    private bool _closeDialogOpen;
    private bool? _currentPeakState;
    private string _currentPage = "Dashboard";

    private BalanceSnapshot? _balance;
    private BalanceStatus _balanceStatus = BalanceStatus.NoKey;
    private string _balanceMessage = string.Empty;
    private DateTimeOffset? _lastBalanceCheck;
    private UsageResult? _usage;
    private bool _usageLoading;
    private bool _balanceLoading;
    private int _balanceRequestVersion;
    private int _usageRequestVersion;
    private DateRange _usageRange;
    private bool _usageRangeSet;
    private Dictionary<DateTime, decimal>? _dashboardPlatformDailyCosts;
    private HourlyUsageResult? _todayHourlyUsage;
    private DateRange _selectedRange = new(RangeKind.Week, DateTime.Today.AddDays(-6), DateTime.Today);
    private double _balanceBarPercent;
    private bool _apiKeyReplaced;
    private bool _sessionTokenReplaced;
    private Button? _hoveredNav;
    private Button? _pressedNav;

    public ICommand ShowWindowCommand { get; }

    public bool StartMinimizedToTray => _settings.StartMinimizedToTray;

    public MainWindow()
    {
        ShowWindowCommand = new RelayCommand(ShowWindow);
        InitializeComponent();
        InitializeNumberBoxes();
        HookNavButtons();
        InitializeSearch();
        ConfigureTitleBar();

        _peakTrayIcon = new BitmapImage(new Uri("ms-appx:///Assets/TrayIconPeak.ico"));
        _offPeakTrayIcon = new BitmapImage(new Uri("ms-appx:///Assets/TrayIconOffPeak.ico"));

        AppWindow.Resize(new SizeInt32(1220, 960));
        AppWindow.Closing += OnAppWindowClosing;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));

        PageScroll.SizeChanged += (_, _) => UpdatePageHostMinHeight();
        UpdatePageHostMinHeight();

        _settings = AppSettings.Load();
        if (!File.Exists(AppSettings.SettingsPath))
        {
            _settings.StartWithWindows = IsStartupEnabled();
            _settings.Save();
        }

        StartDatePicker.Date = new DateTimeOffset(DateTime.Today.AddDays(-6));
        EndDatePicker.Date = new DateTimeOffset(DateTime.Today);

        PopulateSettingsControls();
        UpdateRangeButtonVisuals();
        _currentPage = "Dashboard";
        ApplyPageVisibility();

        TrayIcon.Loaded += (_, _) => Check();
        _timer.Tick += (_, _) => Check();
        _moneyTimer.Tick += async (_, _) => await RefreshBalanceAsync();
        ApplyRuntimeSettings();

        _ = RefreshAllAsync();
    }

    /// <summary>Creates the tray icon and timer without showing the window.</summary>
    public void StartHiddenToTray()
    {
        Activate();
        AppWindow.Hide();
    }

    private void ConfigureTitleBar()
    {
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            AppWindow.TitleBar.IconShowOptions = IconShowOptions.HideIconAndSystemMenu;
            AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Standard;
        }
    }

    private void UpdateTitleBarStatus(bool isPeak)
    {
        if (TitleBarSubtitleText is null)
        {
            return;
        }

        string subtitle = isPeak ? "Expensive pricing now" : "Cheap pricing now";
        if (_balance is not null)
        {
            subtitle += $" · {FormatMoney(_balance.Total, _balance.Symbol)} left";
        }

        TitleBarSubtitleText.Text = subtitle;

        if (isPeak)
        {
            TitleBarPill.Background = (Brush)Application.Current.Resources["RedSoftBrush"];
            TitleBarDot.Fill = (Brush)Application.Current.Resources["RedBrush"];
            TitleBarStatusText.Foreground = (Brush)Application.Current.Resources["RedBrush"];
            TitleBarStatusText.Text = "EXPENSIVE";
        }
        else
        {
            TitleBarPill.Background = (Brush)Application.Current.Resources["TealSoftBrush"];
            TitleBarDot.Fill = (Brush)Application.Current.Resources["TealBrush"];
            TitleBarStatusText.Foreground = (Brush)Application.Current.Resources["TealBrush"];
            TitleBarStatusText.Text = "CHEAP";
        }
    }

    private void OnCloseChoiceKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape)
        {
            CloseChoiceDialog.Hide();
            e.Handled = true;
        }
    }

    private void OnCloseChoiceEscapeInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        CloseChoiceDialog.Hide();
        args.Handled = true;
    }

    private void ShowWindow()
    {
        AppWindow.Show();
        Activate();
        if (_currentPage == "Balance")
        {
            _ = RefreshBalanceAsync();
            _ = RefreshUsageAsync();
        }
    }

    private async void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_exiting)
        {
            return;
        }

        args.Cancel = true;
        if (_closeDialogOpen)
        {
            return;
        }

        if (_settings.CloseBehavior == AppSettings.CloseBehaviorKeepInTray)
        {
            AppWindow.Hide();
            return;
        }

        if (_settings.CloseBehavior == AppSettings.CloseBehaviorCloseEntirely)
        {
            ExitApplication();
            return;
        }

        _closeDialogOpen = true;
        RememberCloseChoiceCheckBox.IsChecked = false;
        CloseChoiceDialog.XamlRoot = RootGrid.XamlRoot;
        try
        {
            await CloseChoiceDialog.ShowAsync();
        }
        finally
        {
            _closeDialogOpen = false;
        }
    }

    private void OnKeepInTrayClicked(object sender, RoutedEventArgs e)
    {
        if (RememberCloseChoiceCheckBox.IsChecked == true)
        {
            SaveCloseBehavior(AppSettings.CloseBehaviorKeepInTray);
        }

        CloseChoiceDialog.Hide();
        AppWindow.Hide();
    }

    private void OnCloseEntirelyClicked(object sender, RoutedEventArgs e)
    {
        if (RememberCloseChoiceCheckBox.IsChecked == true)
        {
            SaveCloseBehavior(AppSettings.CloseBehaviorCloseEntirely);
        }

        CloseChoiceDialog.Hide();
        ExitApplication();
    }

    private void OnCancelCloseChoiceClicked(object sender, RoutedEventArgs e) => CloseChoiceDialog.Hide();

    private void SaveCloseBehavior(string behavior)
    {
        _settings.CloseBehavior = behavior;
        try
        {
            _settings.Save();
        }
        catch
        {
            // The dialog choice still applies for this session if saving fails.
        }

        UpdateCloseBehaviorCombo();
    }

    private void UpdateCloseBehaviorCombo()
    {
        if (CloseBehaviorCombo is null)
        {
            return;
        }

        CloseBehaviorCombo.SelectedIndex = _settings.CloseBehavior switch
        {
            AppSettings.CloseBehaviorKeepInTray => 1,
            AppSettings.CloseBehaviorCloseEntirely => 2,
            _ => 0,
        };
    }

    private void ExitApplication()
    {
        _exiting = true;
        _timer.Stop();
        _moneyTimer.Stop();
        TrayIcon.Dispose();
        Close();
    }

    private void ApplyRuntimeSettings()
    {
        _timer.Stop();
        _timer.Interval = TimeSpan.FromSeconds(_settings.CheckIntervalSeconds);
        _timer.Start();

        _moneyTimer.Stop();
        _moneyTimer.Interval = TimeSpan.FromMinutes(_settings.CheckMoneyEveryMinutes);
        _moneyTimer.Start();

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
        UpdateBannerAndPricing(isPeak);
        UpdateTimeline();
        UpdateDashboardBalance();
        UpdateTrayTooltip(isPeak);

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
        TrayIcon.IconSource = isPeak ? _peakTrayIcon : _offPeakTrayIcon;
    }

    private void UpdateBannerAndPricing(bool isPeak)
    {
        DateTime now = DateTime.Now;
        DateTime nextPeak = Service_PeakTime.NextPeakStartLocal(_settings);
        DateTime nextPeakEnd = Service_PeakTime.NextPeakEndLocal(_settings);
        int hoursToday = Service_PeakTime.TotalPeakHoursTodayLocal(_settings);

        if (isPeak)
        {
            DateTime cheapAgain = Service_PeakTime.CurrentPeakEndLocal(_settings);
            DateTime nextCheap = Service_PeakTime.NextPeakStartLocal(_settings);
            BannerTitle.Text = "Expensive pricing now";
            BannerSubtitle.Text = $"Cheap pricing starts {cheapAgain:ddd h:mm tt} (in {FormatDuration(cheapAgain - now)})";
            BannerPill.Background = (Brush)Application.Current.Resources["RedBrush"];
            BannerPillText.Text = "EXPENSIVE";
            ExpensiveStartsValue.Text = $"Now · until {cheapAgain:ddd h:mm tt}";
            CheapAgainValue.Text = $"{cheapAgain:ddd h:mm tt}";
            PricingSubtitle.Text = $"Expensive now · Cheap again {cheapAgain:ddd h:mm tt}";
        }
        else
        {
            BannerTitle.Text = "Cheap pricing now";
            BannerSubtitle.Text = nextPeak == DateTime.MaxValue
                ? "No expensive pricing windows are configured."
                : $"Expensive pricing starts {nextPeak:ddd h:mm tt} (in {FormatDuration(nextPeak - now)})";
            BannerPill.Background = (Brush)Application.Current.Resources["TealBrush"];
            BannerPillText.Text = "CHEAP";
            ExpensiveStartsValue.Text = nextPeak == DateTime.MaxValue
                ? "—"
                : $"{nextPeak:ddd h:mm tt} · in {FormatDuration(nextPeak - now)}";
            CheapAgainValue.Text = nextPeakEnd == DateTime.MaxValue ? "—" : $"{nextPeakEnd:ddd h:mm tt}";
            PricingSubtitle.Text = nextPeak == DateTime.MaxValue
                ? "Cheap now · No expensive pricing configured"
                : $"Cheap now · Expensive starts {nextPeak:ddd h:mm tt}";
        }

        ExpensiveTodayValue.Text = hoursToday == 1 ? "1 hour total" : $"{hoursToday} hours total";
        NowLegendText.Text = $"Now {now:h:mm tt}";
        UpdateTitleBarStatus(isPeak);
    }

    private void UpdateTimeline()
    {
        if (TimelineHost.ActualWidth <= 0)
        {
            return;
        }

        double width = TimelineHost.ActualWidth;
        TimelineCanvas.Children.Clear();
        TimelineLabelsCanvas.Children.Clear();

        Brush redBrush = (Brush)Application.Current.Resources["RedBrush"];
        Brush nowBrush = (Brush)Application.Current.Resources["PrimaryTextBrush"];
        Brush secondaryBrush = (Brush)Application.Current.Resources["SecondaryTextBrush"];

        // Draw expensive blocks for today's local hours.
        int runStart = -1;
        for (int hour = 0; hour <= 24; hour++)
        {
            bool peak = false;
            if (hour < 24)
            {
                DateTime local = DateTime.SpecifyKind(DateTime.Today.AddHours(hour), DateTimeKind.Local);
                peak = Service_PeakTime.IsPeak(local.ToUniversalTime(), _settings);
            }

            if (peak && runStart < 0)
            {
                runStart = hour;
            }
            else if (!peak && runStart >= 0)
            {
                var block = new Border
                {
                    Height = 20,
                    CornerRadius = new CornerRadius(5),
                    Background = redBrush,
                    Width = Math.Max(2, (hour - runStart) / 24d * width),
                };
                Canvas.SetLeft(block, runStart / 24d * width);
                TimelineCanvas.Children.Add(block);
                runStart = -1;
            }
        }

        var nowLine = new Border
        {
            Width = 3,
            Height = 20,
            CornerRadius = new CornerRadius(1),
            Background = nowBrush,
        };
        Canvas.SetLeft(nowLine, Math.Clamp(DateTime.Now.TimeOfDay.TotalHours / 24d * width - 1.5, 0, width - 3));
        TimelineCanvas.Children.Add(nowLine);

        (double Hour, string Text, bool Center)[] labels =
        [
            (0, "12 AM", false),
            (4, "4 AM", true),
            (12, "12 PM", true),
            (19, "7 PM", true),
            (22, "10 PM", true),
        ];

        foreach ((double hour, string text, bool center) in labels)
        {
            var label = new TextBlock
            {
                Text = text,
                FontSize = 11,
                Foreground = secondaryBrush,
            };
            double x = hour / 24d * width;
            if (center)
            {
                x -= 16;
            }

            Canvas.SetLeft(label, Math.Clamp(x, 0, Math.Max(0, width - 40)));
            TimelineLabelsCanvas.Children.Add(label);
        }
    }

    private void OnTimelineSizeChanged(object sender, SizeChangedEventArgs e) => UpdateTimeline();

    private void UpdateTrayTooltip(bool isPeak)
    {
        string peakText;
        if (isPeak)
        {
            DateTime peakEnds = Service_PeakTime.CurrentPeakEndLocal(_settings);
            peakText = $"DeepSeek PEAK until {peakEnds:h:mm tt}";
        }
        else
        {
            DateTime nextPeak = Service_PeakTime.NextPeakStartLocal(_settings);
            peakText = nextPeak == DateTime.MaxValue
                ? "DeepSeek off-peak"
                : $"DeepSeek off-peak. Next peak {nextPeak:ddd h:mm tt}";
        }

        string balanceText = _settings.ShowBalanceInTrayTip && _balance is not null
            ? $" · {FormatMoney(_balance.Total, _balance.Symbol)} left"
            : string.Empty;
        TrayIcon.ToolTipText = peakText + balanceText;
    }

    private void OnNavDashboardClicked(object sender, RoutedEventArgs e) => NavigateTo("Dashboard");

    private void OnNavBalanceClicked(object sender, RoutedEventArgs e) => NavigateTo("Balance");

    private void OnNavPricingClicked(object sender, RoutedEventArgs e) => NavigateTo("Pricing");

    private void OnNavSettingsClicked(object sender, RoutedEventArgs e) => NavigateTo("Settings");

    private void OnFooterPricingTimesClicked(object sender, RoutedEventArgs e) => NavigateTo("Pricing");

    private void OnFooterSeeBalanceClicked(object sender, RoutedEventArgs e) => NavigateTo("Balance");

    private void NavigateTo(string page, bool refresh = true)
    {
        _currentPage = page;
        ApplyPageVisibility();

        if (page == "Pricing")
        {
            PopulatePricingRows();
            UpdateYourTimeSummary();
        }
        else if (page == "Settings")
        {
            PopulateSettingsControls();
        }
        else if (page == "Dashboard")
        {
            Check();
        }
        else if (page == "Balance")
        {
            UpdateBalancePage();
            if (refresh)
            {
                _ = RefreshBalanceAsync();
                _ = RefreshUsageAsync();
            }
        }
    }

    private void UpdatePageHostMinHeight()
    {
        if (PageHost is null || PageScroll is null)
        {
            return;
        }

        if (PageScroll.ViewportHeight > 0)
        {
            PageHost.MinHeight = PageScroll.ViewportHeight;
        }
    }

    private void ApplyPageVisibility()
    {
        DashboardPage.Visibility = _currentPage == "Dashboard" ? Visibility.Visible : Visibility.Collapsed;
        BalancePage.Visibility = _currentPage == "Balance" ? Visibility.Visible : Visibility.Collapsed;
        PricingPage.Visibility = _currentPage == "Pricing" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = _currentPage == "Settings" ? Visibility.Visible : Visibility.Collapsed;

        DashboardFooter.Visibility = _currentPage == "Dashboard" ? Visibility.Visible : Visibility.Collapsed;
        BalanceFooter.Visibility = _currentPage == "Balance" ? Visibility.Visible : Visibility.Collapsed;
        PricingFooter.Visibility = _currentPage == "Pricing" ? Visibility.Visible : Visibility.Collapsed;
        SettingsFooter.Visibility = _currentPage == "Settings" ? Visibility.Visible : Visibility.Collapsed;

        RefreshNavVisuals();
    }

    private void HookNavButtons()
    {
        foreach (Button button in new[] { NavDashboard, NavBalance, NavPricing, NavSettings })
        {
            button.AddHandler(
                UIElement.PointerPressedEvent,
                new PointerEventHandler((_, _) =>
                {
                    _pressedNav = button;
                    RefreshNavVisuals();
                }),
                handledEventsToo: true);
            button.AddHandler(
                UIElement.PointerReleasedEvent,
                new PointerEventHandler((_, _) =>
                {
                    if (ReferenceEquals(_pressedNav, button))
                    {
                        _pressedNav = null;
                    }

                    RefreshNavVisuals();
                }),
                handledEventsToo: true);
            button.PointerEntered += (_, _) =>
            {
                _hoveredNav = button;
                RefreshNavVisuals();
            };
            button.PointerExited += (_, _) =>
            {
                if (ReferenceEquals(_hoveredNav, button))
                {
                    _hoveredNav = null;
                }

                if (ReferenceEquals(_pressedNav, button))
                {
                    _pressedNav = null;
                }

                RefreshNavVisuals();
            };
            button.PointerCaptureLost += (_, _) =>
            {
                if (ReferenceEquals(_pressedNav, button))
                {
                    _pressedNav = null;
                }

                RefreshNavVisuals();
            };
        }
    }

    private void RefreshNavVisuals()
    {
        ApplyNavStyle(NavDashboard, _currentPage == "Dashboard");
        ApplyNavStyle(NavBalance, _currentPage == "Balance");
        ApplyNavStyle(NavPricing, _currentPage == "Pricing");
        ApplyNavStyle(NavSettings, _currentPage == "Settings");
    }

    private void ApplyNavStyle(Button button, bool selected)
    {
        bool hovered = ReferenceEquals(_hoveredNav, button);
        bool pressed = ReferenceEquals(_pressedNav, button);
        Brush background;
        if (selected)
        {
            background = (Brush)Application.Current.Resources[
                pressed ? "NavSelectedPressedBrush"
                : hovered ? "NavSelectedHoverBrush"
                : "TealSoftBrush"];
        }
        else
        {
            background = pressed
                ? (Brush)Application.Current.Resources["NavPressedBrush"]
                : hovered
                    ? (Brush)Application.Current.Resources["NavHoverBrush"]
                    : new SolidColorBrush(Colors.Transparent);
        }

        button.Background = background;
        Brush foreground = selected
            ? (Brush)Application.Current.Resources["TealBrush"]
            : (Brush)Application.Current.Resources["PrimaryTextBrush"];
        button.Foreground = foreground;
        ApplyForegroundToContent(button.Content as DependencyObject, foreground);
    }

    private static void ApplyForegroundToContent(DependencyObject? element, Brush brush)
    {
        if (element is not null and not Button)
        {
            switch (element)
            {
                case TextBlock textBlock when !Equals(textBlock.Tag, "Secondary"):
                    textBlock.Foreground = brush;
                    break;
                case IconElement icon:
                    icon.Foreground = brush;
                    break;
            }

            int count = VisualTreeHelper.GetChildrenCount(element);
            for (int i = 0; i < count; i++)
            {
                ApplyForegroundToContent(VisualTreeHelper.GetChild(element, i), brush);
            }
        }
    }

    private async Task RefreshAllAsync()
    {
        await RefreshBalanceAsync();
        await RefreshUsageAsync();
    }

    private async void OnBalanceRefreshClicked(object sender, RoutedEventArgs e) => await RefreshAllAsync();

    private async void OnTrayRefreshClicked(object sender, RoutedEventArgs e) => await RefreshAllAsync();

    private void OnAddMoneyClicked(object sender, RoutedEventArgs e) => OpenTopUpPage();

    private void OpenTopUpPage()
    {
        int amount = AppSettings.NormalizeTopUpAmount(_settings.AutoTopUpAmountUsd);
        try
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(amount.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        }
        catch
        {
            // Clipboard access is best effort; the top-up page still opens.
        }

        OpenUrl(Service_DeepSeekBalance.GetTopUpUrl(amount));
    }

    private void OnMyApiKeysClicked(object sender, RoutedEventArgs e) => OpenUrl(Service_DeepSeekUsage.ApiKeysUrl);

    private void OnOpenWebsiteUsageClicked(object sender, RoutedEventArgs e) => OpenUrl(Service_DeepSeekUsage.UsageUrl);

    private void OnShowClicked(object sender, RoutedEventArgs e) => ShowWindow();

    private void OnExitClicked(object sender, RoutedEventArgs e) => ExitApplication();

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // Opening the browser is best effort.
        }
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
        string name = AppSettings.GetProcessLookupName(processName);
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
        string name = AppSettings.GetProcessLookupName(processName);
        return name.Equals("Code", StringComparison.OrdinalIgnoreCase) ? "VS Code" : name;
    }

    private static string FormatMoney(decimal value, string symbol) => $"{symbol}{value:0.00}";

    private static string FormatMoneySigned(decimal value, string symbol) =>
        value >= 0 ? $"+{symbol}{value:0.00}" : $"-{symbol}{Math.Abs(value):0.00}";

    private static string FormatCompactTokens(decimal tokens)
    {
        if (tokens >= 1_000_000_000m)
        {
            return $"{tokens / 1_000_000_000m:0.##}B";
        }

        if (tokens >= 1_000_000m)
        {
            return $"{tokens / 1_000_000m:0.##}M";
        }

        if (tokens >= 1_000m)
        {
            return $"{tokens / 1_000m:0.##}K";
        }

        return $"{tokens:0}";
    }

    private static string FormatDuration(TimeSpan span)
    {
        if (span < TimeSpan.Zero)
        {
            span = TimeSpan.Zero;
        }

        if (span.TotalDays >= 1)
        {
            return $"{(int)span.TotalDays}d {span.Hours}h";
        }

        if (span.TotalHours >= 1)
        {
            return $"{(int)span.TotalHours}h {span.Minutes}m";
        }

        return $"{Math.Max(1, span.Minutes)}m";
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
