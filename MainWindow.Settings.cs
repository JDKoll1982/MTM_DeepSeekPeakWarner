using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;
using Windows.Globalization.NumberFormatting;

namespace DeepSeekPeakWarner;

public sealed partial class MainWindow
{
    private string _apiKeyMask = string.Empty;
    private string _sessionTokenMask = string.Empty;
    private string _watchedProcessValue = string.Empty;
    private bool _showingWatchedPreview;

    private void InitializeNumberBoxes()
    {
        CooldownBox.NumberFormatter = CreateNumberFormatter(0, 1);
        IntervalBox.NumberFormatter = CreateNumberFormatter(0, 1);
        CheckMoneyBox.NumberFormatter = CreateNumberFormatter(0, 1);
        AlertBelowBox.NumberFormatter = CreateNumberFormatter(2, 0.01);
    }

    private static DecimalFormatter CreateNumberFormatter(int fractionDigits, double rounderIncrement)
    {
        return new DecimalFormatter
        {
            IntegerDigits = 1,
            FractionDigits = fractionDigits,
            NumberRounder = new IncrementNumberRounder { Increment = rounderIncrement },
        };
    }

    private void PopulateSettingsControls()
    {
        WarningsToggle.IsOn = _settings.WarningsEnabled;
        WarnOnlyToggle.IsOn = _settings.WarnOnlyWhenProcessOpen;
        _watchedProcessValue = _settings.WatchedProcessName;
        _showingWatchedPreview = false;
        UpdateWatchedProcessDisplay();
        CooldownBox.Value = _settings.WarnCooldownMinutes;
        IntervalBox.Value = _settings.CheckIntervalSeconds;
        ShowBalanceTrayToggle.IsOn = _settings.ShowBalanceInTrayTip;
        AlertBelowBox.Value = _settings.AlertBelowUsd;
        CheckMoneyBox.Value = _settings.CheckMoneyEveryMinutes;
        SelectTopUpAmount(_settings.AutoTopUpAmountUsd);
        StartMinimizedToggle.IsOn = _settings.StartMinimizedToTray;
        StartupToggle.IsOn = _settings.StartWithWindows;
        UpdateCloseBehaviorCombo();

        _apiKeyMask = SecretProtector.Mask(SecretProtector.Unprotect(_settings.ApiKeyProtected));
        _sessionTokenMask = SecretProtector.Mask(SecretProtector.Unprotect(_settings.SessionTokenProtected));
        _apiKeyReplaced = false;
        _sessionTokenReplaced = false;
        ApiKeyBox.Text = _apiKeyMask;
        SessionTokenBox.Text = _sessionTokenMask;
        SettingsStatusText.Text = string.Empty;
        UpdateAccountStatusPill();
    }

    private void UpdateWatchedProcessDisplay()
    {
        if (ProcessNameBox is null)
        {
            return;
        }

        string value = _watchedProcessValue ?? string.Empty;
        double width = ProcessNameBox.ActualWidth > 0 ? ProcessNameBox.ActualWidth : 320;
        int maxChars = Math.Max(12, (int)((width - 20) / 7.2));
        if (value.Length > maxChars)
        {
            int tailLength = Math.Max(4, maxChars - 3);
            ProcessNameBox.Text = "..." + value[^tailLength..];
            _showingWatchedPreview = true;
            ToolTipService.SetToolTip(ProcessNameBox, value);
        }
        else
        {
            ProcessNameBox.Text = value;
            _showingWatchedPreview = false;
            ToolTipService.SetToolTip(ProcessNameBox, null);
        }
    }

    private void OnProcessNameBoxGotFocus(object sender, RoutedEventArgs e)
    {
        if (!_showingWatchedPreview)
        {
            return;
        }

        _showingWatchedPreview = false;
        string value = _watchedProcessValue;
        ProcessNameBox.Text = value;
        ProcessNameBox.SelectionStart = value.Length;
        ProcessNameBox.Select(value.Length, 0);
    }

    private void OnProcessNameBoxLostFocus(object sender, RoutedEventArgs e)
    {
        if (_showingWatchedPreview)
        {
            return;
        }

        _watchedProcessValue = ProcessNameBox.Text ?? string.Empty;
        UpdateWatchedProcessDisplay();
    }

    private void OnProcessNameBoxSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ProcessNameBox.FocusState == FocusState.Unfocused && !_showingWatchedPreview)
        {
            _watchedProcessValue = ProcessNameBox.Text ?? string.Empty;
        }

        UpdateWatchedProcessDisplay();
    }

    private async void OnBrowseProcessClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker(AppWindow.Id)
            {
                Title = "Choose the app to watch",
                CommitButtonText = "Watch this app",
            };
            picker.FileTypeFilter.Add(".exe");
            PickFileResult result = await picker.PickSingleFileAsync();
            if (result is null || string.IsNullOrWhiteSpace(result.Path))
            {
                return;
            }

            _watchedProcessValue = result.Path;
            _showingWatchedPreview = false;
            UpdateWatchedProcessDisplay();
            SettingsStatusText.Foreground = (Brush)Application.Current.Resources["TealBrush"];
            SettingsStatusText.Text = "App selected. Click Save to keep it.";
        }
        catch (Exception ex)
        {
            ShowSettingsError($"Could not open the file picker: {ex.Message}");
        }
    }

    private void SelectTopUpAmount(int amount)
    {
        int normalized = AppSettings.NormalizeTopUpAmount(amount);
        string tag = normalized.ToString(CultureInfo.InvariantCulture);
        for (int index = 0; index < AutoTopUpAmountCombo.Items.Count; index++)
        {
            if (AutoTopUpAmountCombo.Items[index] is ComboBoxItem item
                && string.Equals(item.Tag as string, tag, StringComparison.Ordinal))
            {
                AutoTopUpAmountCombo.SelectedIndex = index;
                return;
            }
        }

        AutoTopUpAmountCombo.SelectedIndex = 3;
    }

    private int SelectedTopUpAmount()
    {
        string? tag = (AutoTopUpAmountCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        return int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out int amount)
            ? AppSettings.NormalizeTopUpAmount(amount)
            : AppSettings.DefaultTopUpAmountUsd;
    }

    private void UpdateAccountStatusPill()
    {
        if (AccountStatusPill is null || AccountStatusText is null)
        {
            return;
        }

        bool hasSavedKey = !string.IsNullOrWhiteSpace(_settings.ApiKeyProtected) && !_apiKeyReplaced;
        AccountStatusText.Text = hasSavedKey ? "Key saved" : "No key saved";
        AccountStatusPill.Background = hasSavedKey
            ? (Brush)Application.Current.Resources["TealSoftBrush"]
            : (Brush)Application.Current.Resources["GreyTrackBrush"];
        AccountStatusText.Foreground = hasSavedKey
            ? (Brush)Application.Current.Resources["TealBrush"]
            : (Brush)Application.Current.Resources["SecondaryTextBrush"];
    }

    private void OnReplaceApiKeyClicked(object sender, RoutedEventArgs e)
    {
        _apiKeyReplaced = true;
        ApiKeyBox.Text = string.Empty;
        ApiKeyBox.Focus(FocusState.Programmatic);
        SettingsStatusText.Text = "Paste a new API key, then Save.";
        UpdateAccountStatusPill();
    }

    private void OnReplaceSessionTokenClicked(object sender, RoutedEventArgs e)
    {
        _sessionTokenReplaced = true;
        SessionTokenBox.Text = string.Empty;
        SessionTokenBox.Focus(FocusState.Programmatic);
        SettingsStatusText.Text = "Paste a new session token, then Save.";
    }

    private void OnSaveSettingsClicked(object sender, RoutedEventArgs e)
    {
        if (!TryReadWholeNumber(CooldownBox.Value, 1, 1440, out int cooldown))
        {
            ShowSettingsError("Wait between warnings must be a whole number of minutes between 1 and 1440.");
            return;
        }

        if (!TryReadWholeNumber(IntervalBox.Value, 5, 3600, out int interval))
        {
            ShowSettingsError("Check pricing every must be a whole number of seconds between 5 and 3600.");
            return;
        }

        double alertValue = AlertBelowBox.Value;
        if (double.IsNaN(alertValue) || double.IsInfinity(alertValue) || alertValue < 0 || alertValue > 100000)
        {
            ShowSettingsError("Alert me below ($) must be a number between 0 and 100000.");
            return;
        }

        double alertBelow = Math.Round(alertValue, 2, MidpointRounding.AwayFromZero);

        if (!TryReadWholeNumber(CheckMoneyBox.Value, 1, 1440, out int checkMoney))
        {
            ShowSettingsError("Check money every must be a whole number of minutes between 1 and 1440.");
            return;
        }

        string watchedProcess = _showingWatchedPreview ? _watchedProcessValue : (ProcessNameBox.Text ?? string.Empty);

        var candidate = new AppSettings
        {
            WarningsEnabled = WarningsToggle.IsOn,
            WarnCooldownMinutes = cooldown,
            CheckIntervalSeconds = interval,
            StartWithWindows = StartupToggle.IsOn,
            StartMinimizedToTray = StartMinimizedToggle.IsOn,
            WarnOnlyWhenProcessOpen = WarnOnlyToggle.IsOn,
            WatchedProcessName = watchedProcess,
            PeakWindows = _settings.PeakWindows.Select(CloneWindow).ToList(),
            ApiKeyProtected = _settings.ApiKeyProtected,
            SessionTokenProtected = _settings.SessionTokenProtected,
            AlertBelowUsd = alertBelow,
            CheckMoneyEveryMinutes = checkMoney,
            ShowBalanceInTrayTip = ShowBalanceTrayToggle.IsOn,
            CloseBehavior = SelectedCloseBehavior(),
            AutoTopUpAmountUsd = SelectedTopUpAmount(),
        };

        string apiText = ApiKeyBox.Text ?? string.Empty;
        if (_apiKeyReplaced)
        {
            candidate.ApiKeyProtected = string.IsNullOrWhiteSpace(apiText) ? string.Empty : SecretProtector.Protect(apiText.Trim());
        }
        else if (!string.IsNullOrWhiteSpace(apiText) && !apiText.StartsWith('•'))
        {
            candidate.ApiKeyProtected = SecretProtector.Protect(apiText.Trim());
        }

        string tokenText = SessionTokenBox.Text ?? string.Empty;
        if (_sessionTokenReplaced)
        {
            candidate.SessionTokenProtected = string.IsNullOrWhiteSpace(tokenText) ? string.Empty : SecretProtector.Protect(tokenText.Trim());
        }
        else if (!string.IsNullOrWhiteSpace(tokenText) && !tokenText.StartsWith('•'))
        {
            candidate.SessionTokenProtected = SecretProtector.Protect(tokenText.Trim());
        }

        if (!candidate.TryValidate(out string error))
        {
            ShowSettingsError(error);
            return;
        }

        try
        {
            candidate.Save();
        }
        catch (Exception ex)
        {
            ShowSettingsError($"Could not save settings: {ex.Message}");
            return;
        }

        _settings = candidate;
        PopulateSettingsControls();
        SettingsStatusText.Foreground = (Brush)Application.Current.Resources["TealBrush"];
        SettingsStatusText.Text = "Saved.";
        ApplyRuntimeSettings();
        _ = RefreshAllAsync();
    }

    private void ShowSettingsError(string message)
    {
        SettingsStatusText.Foreground = (Brush)Application.Current.Resources["RedBrush"];
        SettingsStatusText.Text = message;
        SettingsStatusText.TextWrapping = TextWrapping.Wrap;
    }

    private string SelectedCloseBehavior()
    {
        string? tag = (CloseBehaviorCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        return tag is AppSettings.CloseBehaviorKeepInTray or AppSettings.CloseBehaviorCloseEntirely
            ? tag
            : AppSettings.CloseBehaviorAsk;
    }

    private static PeakWindow CloneWindow(PeakWindow window) => new()
    {
        StartHourUtc = window.StartHourUtc,
        EndHourUtc = window.EndHourUtc,
        Sunday = window.Sunday,
        Monday = window.Monday,
        Tuesday = window.Tuesday,
        Wednesday = window.Wednesday,
        Thursday = window.Thursday,
        Friday = window.Friday,
        Saturday = window.Saturday,
    };

    private static bool TryReadWholeNumber(double input, int min, int max, out int value)
    {
        value = 0;
        if (double.IsNaN(input) || double.IsInfinity(input))
        {
            return false;
        }

        double rounded = Math.Round(input);
        if (Math.Abs(input - rounded) > 0.0000001 || rounded < min || rounded > max)
        {
            return false;
        }

        value = (int)rounded;
        return true;
    }
}
