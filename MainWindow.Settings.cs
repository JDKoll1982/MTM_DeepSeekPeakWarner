using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DeepSeekPeakWarner;

public sealed partial class MainWindow
{
    private string _apiKeyMask = string.Empty;
    private string _sessionTokenMask = string.Empty;

    private void PopulateSettingsControls()
    {
        WarningsToggle.IsOn = _settings.WarningsEnabled;
        WarnOnlyToggle.IsOn = _settings.WarnOnlyWhenProcessOpen;
        ProcessNameBox.Text = _settings.WatchedProcessName;
        CooldownBox.Text = _settings.WarnCooldownMinutes.ToString(CultureInfo.InvariantCulture);
        IntervalBox.Text = _settings.CheckIntervalSeconds.ToString(CultureInfo.InvariantCulture);
        ShowBalanceTrayToggle.IsOn = _settings.ShowBalanceInTrayTip;
        AlertBelowBox.Text = _settings.AlertBelowUsd.ToString("0.00", CultureInfo.InvariantCulture);
        CheckMoneyBox.Text = _settings.CheckMoneyEveryMinutes.ToString(CultureInfo.InvariantCulture);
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
        if (!TryParseInt(CooldownBox.Text, 1, 1440, out int cooldown))
        {
            ShowSettingsError("Wait between warnings must be a whole number of minutes between 1 and 1440.");
            return;
        }

        if (!TryParseInt(IntervalBox.Text, 5, 3600, out int interval))
        {
            ShowSettingsError("Check pricing every must be a whole number of seconds between 5 and 3600.");
            return;
        }

        if (!TryParseDouble(AlertBelowBox.Text, 0, 100000, out double alertBelow))
        {
            ShowSettingsError("Alert me below ($) must be a number between 0 and 100000.");
            return;
        }

        if (!TryParseInt(CheckMoneyBox.Text, 1, 1440, out int checkMoney))
        {
            ShowSettingsError("Check money every must be a whole number of minutes between 1 and 1440.");
            return;
        }

        var candidate = new AppSettings
        {
            WarningsEnabled = WarningsToggle.IsOn,
            WarnCooldownMinutes = cooldown,
            CheckIntervalSeconds = interval,
            StartWithWindows = StartupToggle.IsOn,
            StartMinimizedToTray = StartMinimizedToggle.IsOn,
            WarnOnlyWhenProcessOpen = WarnOnlyToggle.IsOn,
            WatchedProcessName = ProcessNameBox.Text,
            PeakWindows = _settings.PeakWindows.Select(CloneWindow).ToList(),
            ApiKeyProtected = _settings.ApiKeyProtected,
            SessionTokenProtected = _settings.SessionTokenProtected,
            AlertBelowUsd = alertBelow,
            CheckMoneyEveryMinutes = checkMoney,
            ShowBalanceInTrayTip = ShowBalanceTrayToggle.IsOn,
            CloseBehavior = SelectedCloseBehavior(),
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

    private static bool TryParseInt(string? text, int min, int max, out int value)
    {
        value = 0;
        string trimmed = (text ?? string.Empty).Trim();
        if (!int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
            && !int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.CurrentCulture, out value))
        {
            return false;
        }

        return value >= min && value <= max;
    }

    private static bool TryParseDouble(string? text, double min, double max, out double value)
    {
        value = 0;
        string trimmed = (text ?? string.Empty).Trim();
        if (!double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && !double.TryParse(trimmed, NumberStyles.Float, CultureInfo.CurrentCulture, out value))
        {
            return false;
        }

        return !double.IsNaN(value) && !double.IsInfinity(value) && value >= min && value <= max;
    }
}
