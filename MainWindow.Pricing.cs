using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace DeepSeekPeakWarner;

public sealed partial class MainWindow
{
    private void PopulatePricingRows()
    {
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
        UpdateYourTimeSummary();
    }

    private void AddPeakWindowRow(PeakWindowRow row)
    {
        row.PropertyChanged += OnPeakWindowRowChanged;
        _peakWindowRows.Add(row);
    }

    private void OnPeakWindowRowChanged(object? sender, PropertyChangedEventArgs e) => UpdateYourTimeSummary();

    private void UpdateYourTimeSummary()
    {
        if (YourTimeSummary is null)
        {
            return;
        }

        var preview = new AppSettings
        {
            PeakWindows = _peakWindowRows.Select(row => row.ToModel()).ToList(),
        };
        YourTimeSummary.Text = "Your time: " + Service_PeakTime.DescribeLocalSchedule(preview);
    }

    private void OnAddPeakWindowClicked(object sender, RoutedEventArgs e)
    {
        AddPeakWindowRow(new PeakWindowRow(PeakWindow.Default(12, 14)));
        UpdateYourTimeSummary();
        PricingValidationText.Visibility = Visibility.Collapsed;
    }

    private void OnRemovePeakWindowClicked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PeakWindowRow row })
        {
            row.PropertyChanged -= OnPeakWindowRowChanged;
            _peakWindowRows.Remove(row);
            UpdateYourTimeSummary();
            PricingValidationText.Visibility = Visibility.Collapsed;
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

        UpdateYourTimeSummary();
        ShowPricingMessage("Reset to defaults. Save to apply.", isError: false);
    }

    private void OnSavePricingClicked(object sender, RoutedEventArgs e)
    {
        var candidate = new AppSettings
        {
            WarningsEnabled = _settings.WarningsEnabled,
            WarnCooldownMinutes = _settings.WarnCooldownMinutes,
            CheckIntervalSeconds = _settings.CheckIntervalSeconds,
            StartWithWindows = _settings.StartWithWindows,
            StartMinimizedToTray = _settings.StartMinimizedToTray,
            WarnOnlyWhenProcessOpen = _settings.WarnOnlyWhenProcessOpen,
            WatchedProcessName = _settings.WatchedProcessName,
            PeakWindows = _peakWindowRows.Select(row => row.ToModel()).ToList(),
            ApiKeyProtected = _settings.ApiKeyProtected,
            SessionTokenProtected = _settings.SessionTokenProtected,
            AlertBelowUsd = _settings.AlertBelowUsd,
            CheckMoneyEveryMinutes = _settings.CheckMoneyEveryMinutes,
            ShowBalanceInTrayTip = _settings.ShowBalanceInTrayTip,
            CloseBehavior = _settings.CloseBehavior,
        };

        if (!candidate.TryValidate(out string error))
        {
            ShowPricingMessage(error, isError: true);
            return;
        }

        try
        {
            candidate.Save();
        }
        catch (Exception ex)
        {
            ShowPricingMessage($"Could not save pricing times: {ex.Message}", isError: true);
            return;
        }

        _settings = candidate;
        ShowPricingMessage("Saved.", isError: false);
        Check();
    }

    private void ShowPricingMessage(string message, bool isError)
    {
        PricingValidationText.Foreground = (Brush)Application.Current.Resources[isError ? "RedBrush" : "TealBrush"];
        PricingValidationText.Text = message;
        PricingValidationText.Visibility = Visibility.Visible;
    }
}
