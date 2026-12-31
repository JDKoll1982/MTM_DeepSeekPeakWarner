using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DeepSeekPeakWarner;

public sealed partial class MainWindow
{
    private async Task RefreshBalanceAsync()
    {
        int requestVersion = ++_balanceRequestVersion;
        string apiKey = SecretProtector.Unprotect(_settings.ApiKeyProtected);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            _balance = null;
            _balanceStatus = BalanceStatus.NoKey;
            _balanceMessage = "Add your API key in Settings to see your balance.";
            _lastBalanceCheck = null;
            _balanceLoading = false;
            UpdateBalancePage();
            UpdateDashboardBalance();
            Check();
            return;
        }

        _balanceLoading = true;
        UpdateBalancePage();
        UpdateDashboardBalance();
        BalanceResult result = await Service_DeepSeekBalance.GetBalanceAsync(apiKey);
        if (requestVersion != _balanceRequestVersion)
        {
            return;
        }

        _balanceLoading = false;
        _lastBalanceCheck = DateTimeOffset.Now;
        if (result.Status == BalanceStatus.Success && result.Snapshot is not null)
        {
            _balance = result.Snapshot;
            _balanceStatus = BalanceStatus.Success;
            _balanceMessage = string.Empty;
            HistoryStore.AddSample(result.Snapshot.Total, result.Snapshot.Currency);
            CheckLowBalance(result.Snapshot);
        }
        else
        {
            _balanceStatus = result.Status;
            _balanceMessage = result.Message;
            if (result.Status == BalanceStatus.InvalidKey)
            {
                _balance = null;
            }
        }

        UpdateBalancePage();
        UpdateDashboardBalance();
        Check();
    }

    private async Task RefreshUsageAsync()
    {
        int requestVersion = ++_usageRequestVersion;
        DateRange requestedRange = _selectedRange;
        string token = SecretProtector.Unprotect(_settings.SessionTokenProtected);
        if (string.IsNullOrWhiteSpace(token))
        {
            _usageLoading = false;
            _usage = new UsageResult { Status = UsageStatus.NoToken, Message = "No session token yet. Add one in Settings to see your models." };
            _usageRange = requestedRange;
            _usageRangeSet = true;
            _dashboardPlatformDailyCosts = null;
            _todayHourlyUsage = null;
            UpdateBalancePage();
            UpdateDashboardBalance();
            return;
        }

        _usageLoading = true;
        UpdateBalancePage();
        UsageResult result = await Service_DeepSeekUsage.GetUsageAsync(token, requestedRange);
        if (requestVersion != _usageRequestVersion)
        {
            return;
        }

        _usage = result;
        _usageRange = requestedRange;
        _usageRangeSet = true;
        _usageLoading = false;

        if (result.Status == UsageStatus.Success && result.DailyCosts is not null)
        {
            Dictionary<DateTime, decimal> cache = _dashboardPlatformDailyCosts ?? new Dictionary<DateTime, decimal>();
            foreach (KeyValuePair<DateTime, decimal> day in result.DailyCosts)
            {
                cache[day.Key.Date] = day.Value;
            }

            _dashboardPlatformDailyCosts = cache;
            if (!CoversDashboardWeek(requestedRange) && !HasCompleteDashboardWeek(cache))
            {
                IReadOnlyDictionary<DateTime, decimal>? dashboardCosts = await Service_DeepSeekUsage.GetDailyCostsAsync(token, GetLastSevenDaysRange());
                if (requestVersion != _usageRequestVersion)
                {
                    return;
                }

                if (dashboardCosts is not null)
                {
                    foreach (KeyValuePair<DateTime, decimal> day in dashboardCosts)
                    {
                        cache[day.Key.Date] = day.Value;
                    }
                }
                else
                {
                    _dashboardPlatformDailyCosts = null;
                }
            }
        }
        else
        {
            _dashboardPlatformDailyCosts = null;
        }

        if (result.Status == UsageStatus.Success)
        {
            HourlyUsageResult hourly = await Service_DeepSeekUsage.GetTodayHourlyUsageAsync(token);
            if (requestVersion != _usageRequestVersion)
            {
                return;
            }

            _todayHourlyUsage = hourly.Status == UsageStatus.Success ? hourly : null;
        }
        else
        {
            _todayHourlyUsage = null;
        }

        UpdateBalancePage();
        UpdateDashboardBalance();
    }

    private IReadOnlyDictionary<DateTime, decimal>? GetDashboardPlatformCosts()
    {
        Dictionary<DateTime, decimal>? cache = _dashboardPlatformDailyCosts;
        return cache is not null && HasCompleteDashboardWeek(cache) ? cache : null;
    }

    private static bool HasCompleteDashboardWeek(IReadOnlyDictionary<DateTime, decimal> dailyCosts)
    {
        DateTime today = DateTime.Today;
        for (int offset = 0; offset < 7; offset++)
        {
            if (!dailyCosts.ContainsKey(today.AddDays(-offset)))
            {
                return false;
            }
        }

        return true;
    }

    private static bool CoversDashboardWeek(DateRange range)
    {
        DateTime today = DateTime.Today;
        return range.StartLocalDate.Date <= today.AddDays(-6) && range.EndLocalDate.Date >= today;
    }

    private static DateRange GetLastSevenDaysRange()
    {
        DateTime today = DateTime.Today;
        return new DateRange(RangeKind.Week, today.AddDays(-6), today);
    }

    private void CheckLowBalance(BalanceSnapshot snapshot)
    {
        if (!_settings.WarningsEnabled || !TrayIcon.IsCreated)
        {
            return;
        }

        double threshold = _settings.AlertBelowUsd;
        decimal total = snapshot.Total;
        if (threshold <= 0 || total >= (decimal)threshold)
        {
            _lastLowBalanceWarning = DateTime.MinValue;
            return;
        }

        if (DateTime.Now - _lastLowBalanceWarning < TimeSpan.FromMinutes(60))
        {
            return;
        }

        _lastLowBalanceWarning = DateTime.Now;
        string money = FormatMoney(total, snapshot.Symbol);
        if (total < 1m)
        {
            TrayIcon.ShowNotification(
                "Balance below $1",
                $"Money left is {money}. Add money soon to keep using DeepSeek.");
        }
        else
        {
            TrayIcon.ShowNotification(
                "Low balance",
                $"Money left is {money}, below your {snapshot.Symbol}{threshold:0.00} alert. Add money soon.");
        }
    }

    private void UpdateDashboardBalance()
    {
        if (DashBalanceText is null)
        {
            return;
        }

        string symbol = _balance?.Symbol ?? "$";
        DashBalanceText.Text = _balance is not null ? FormatMoney(_balance.Total, symbol) : "—";
        DashAlertBelowText.Text = $"Alert below {symbol}{_settings.AlertBelowUsd:0.00}";

        List<BalanceSample> samples = HistoryStore.LoadSamples();
        DateTime todayDate = DateTime.Today;
        TodaySpendBreakdown? breakdown = _todayHourlyUsage is not null
            ? TodaySpendBreakdown.Build(_todayHourlyUsage, _settings)
            : null;
        IReadOnlyDictionary<DateTime, decimal>? platformDailyCosts = GetDashboardPlatformCosts();
        if (breakdown is { Available: true } && _dashboardPlatformDailyCosts is not null)
        {
            // Keep Spent today equal to the rounded halves shown on the breakdown card.
            _dashboardPlatformDailyCosts[todayDate] = breakdown.DisplayTotal;
        }

        DateTimeOffset weekStart = new(todayDate.AddDays(-6), TimeZoneInfo.Local.GetUtcOffset(todayDate.AddDays(-6)));
        DateTimeOffset weekEnd = new(todayDate.AddDays(1).AddTicks(-1), TimeZoneInfo.Local.GetUtcOffset(todayDate));
        decimal today = breakdown is { Available: true }
            ? breakdown.DisplayTotal
            : HistoryStore.GetSpendToday(samples, platformDailyCosts);
        decimal week = platformDailyCosts is not null
            ? HistoryStore.GetPlatformSpendBetween(platformDailyCosts, todayDate.AddDays(-6), todayDate)
            : HistoryStore.GetSpendBetween(samples, weekStart, weekEnd);

        DashSpentTodayText.Text = FormatMoney(today, symbol);
        DashSpentWeekText.Text = $"{FormatMoney(week, symbol)} this week";
        RenderTodaySpendBreakdown(breakdown, symbol);

        if (_balance is null)
        {
            DashMoneyLastsText.Text = "—";
            return;
        }

        decimal averageDaily = HistoryStore.GetAverageDailySpend(samples, 7, platformDailyCosts);
        if (averageDaily <= 0 || _balance.Total <= 0)
        {
            DashMoneyLastsText.Text = "—";
            return;
        }

        double days = (double)(_balance.Total / averageDaily);
        DashMoneyLastsText.Text = days < 1 ? "<1 day" : $"~{Math.Max(1, Math.Round(days)):0} days";
    }

    private void RenderTodaySpendBreakdown(TodaySpendBreakdown? breakdown, string symbol)
    {
        if (TodaySpendContentGrid is null)
        {
            return;
        }

        bool showContent = breakdown is { Available: true }
            && breakdown.Total > 0
            && (breakdown.ExpensiveModels.Count > 0 || breakdown.CheapModels.Count > 0);
        if (!showContent)
        {
            TodaySpendContentGrid.Visibility = Visibility.Collapsed;
            TodaySpendEmptyText.Visibility = Visibility.Visible;
            TodaySpendNoteText.Visibility = Visibility.Collapsed;
            return;
        }

        TodaySpendContentGrid.Visibility = Visibility.Visible;
        TodaySpendEmptyText.Visibility = Visibility.Collapsed;
        ExpensiveSpendTotalText.Text = FormatMoney(breakdown!.DisplayExpensiveTotal, symbol);
        CheapSpendTotalText.Text = FormatMoney(breakdown.DisplayCheapTotal, symbol);
        ExpensiveShareText.Text = $"{breakdown.ExpensiveSharePercent}%";
        CheapShareText.Text = $"{breakdown.CheapSharePercent}%";
        RenderBreakdownModels(ExpensiveModelsPanel, breakdown.ExpensiveModels, symbol);
        RenderBreakdownModels(CheapModelsPanel, breakdown.CheapModels, symbol);

        if (!string.IsNullOrWhiteSpace(breakdown.OnlyModelUsed))
        {
            TodaySpendNoteText.Text = $"Only {breakdown.OnlyModelUsed} used today — other models appear here when you use them.";
            TodaySpendNoteText.Visibility = Visibility.Visible;
        }
        else
        {
            TodaySpendNoteText.Visibility = Visibility.Collapsed;
        }
    }

    private void RenderBreakdownModels(StackPanel panel, IReadOnlyList<SpendBreakdownRow> models, string symbol)
    {
        panel.Children.Clear();
        Brush primary = (Brush)Application.Current.Resources["PrimaryTextBrush"];
        Brush secondary = (Brush)Application.Current.Resources["SecondaryTextBrush"];
        Brush border = (Brush)Application.Current.Resources["CardBorderBrush"];

        foreach (SpendBreakdownRow model in models)
        {
            var row = new Grid { Padding = new Thickness(0, 8, 0, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var namePanel = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            namePanel.Children.Add(new TextBlock
            {
                Text = model.Model,
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = primary,
            });
            namePanel.Children.Add(new TextBlock
            {
                Text = $"{FormatCompactTokens(model.Tokens)} tokens · {model.Requests:N0} requests",
                FontSize = 11,
                Foreground = secondary,
            });
            row.Children.Add(namePanel);

            var costText = new TextBlock
            {
                Text = FormatMoney(model.Cost, symbol),
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = primary,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0),
            };
            Grid.SetColumn(costText, 1);
            row.Children.Add(costText);

            panel.Children.Add(new Border
            {
                BorderBrush = border,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = row,
            });
        }
    }

    private void UpdateBalancePage()
    {
        if (MoneyLeftText is null)
        {
            return;
        }

        string symbol = _balance?.Symbol ?? "$";
        if (_balance is not null)
        {
            MoneyLeftText.Text = FormatMoney(_balance.Total, symbol);
            MoneyAddedText.Text = $"You added {FormatMoney(_balance.ToppedUp, symbol)} · Free credit {FormatMoney(_balance.Granted, symbol)}";
            string checkedText = _lastBalanceCheck is not null
                ? $"Checked {FormatAgo(_lastBalanceCheck.Value)} · Alert below {symbol}{_settings.AlertBelowUsd:0.00}"
                : $"Alert below {symbol}{_settings.AlertBelowUsd:0.00}";
            CheckedText.Text = string.IsNullOrEmpty(_balanceMessage) ? checkedText : $"{checkedText} · {_balanceMessage}";
            TokensCheapText.Text = $"≈ {FormatCompactTokens(_balance.Total / 3m * 1_000_000m)} tokens at cheap price";
            TokensExpensiveText.Text = $"≈ {FormatCompactTokens(_balance.Total / 6m * 1_000_000m)} tokens at expensive price";
            TokensCheapText.Visibility = Visibility.Visible;
            TokensExpensiveText.Visibility = Visibility.Visible;
            _balanceBarPercent = Math.Clamp((double)(_balance.Total / 20m * 100m), 0, 100);
        }
        else
        {
            MoneyLeftText.Text = "—";
            string message = _balanceStatus == BalanceStatus.InvalidKey
                ? _balanceMessage
                : _balanceStatus == BalanceStatus.NetworkError
                    ? _balanceMessage
                    : "Add your API key in Settings to see your balance.";
            MoneyAddedText.Text = message;
            CheckedText.Text = _lastBalanceCheck is not null && _balanceStatus == BalanceStatus.NetworkError
                ? $"Checked {FormatAgo(_lastBalanceCheck.Value)} · {_balanceMessage}"
                : $"Alert below {symbol}{_settings.AlertBelowUsd:0.00}";
            TokensCheapText.Visibility = Visibility.Collapsed;
            TokensExpensiveText.Visibility = Visibility.Collapsed;
            _balanceBarPercent = 0;
        }

        BalanceBarCaption.Text = "Compared to a $20 top-up";
        UpdateBalanceBarWidth();

        List<BalanceSample> samples = HistoryStore.LoadSamples();
        DateRange actualRange = _selectedRange;
        bool usageMatchesRange = _usageRangeSet && _usageRange == actualRange && !_usageLoading;
        bool platformCostsAvailable = usageMatchesRange
            && _usage?.Status == UsageStatus.Success
            && _usage.DailyCosts is not null;
        IReadOnlyDictionary<DateTime, decimal>? platformDailyCosts = platformCostsAvailable ? _usage!.DailyCosts : null;
        string rangeLabel = GetRequestedRangeLabel(actualRange);
        SpendingTitle.Text = $"Spending — {rangeLabel}";
        ModelsTitle.Text = $"Models you used — {rangeLabel}";

        RenderSpendingChart(samples, actualRange, platformDailyCosts);
        RenderRecentChanges(samples, actualRange, symbol, usageMatchesRange ? _usage : null, platformCostsAvailable);
        RenderModels();
        UpdateLoadingVisuals();
    }

    private void UpdateLoadingVisuals()
    {
        if (MoneyLeftShimmer is not null)
        {
            MoneyLeftShimmer.Visibility = _balanceLoading ? Visibility.Visible : Visibility.Collapsed;
        }

        if (RecentChangesShimmer is not null)
        {
            RecentChangesShimmer.Visibility = _balanceLoading || _usageLoading ? Visibility.Visible : Visibility.Collapsed;
        }

        if (SpendingShimmer is not null)
        {
            SpendingShimmer.Visibility = _usageLoading ? Visibility.Visible : Visibility.Collapsed;
        }

        if (ModelsShimmer is not null)
        {
            ModelsShimmer.Visibility = _usageLoading ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void OnBalanceBarSizeChanged(object sender, SizeChangedEventArgs e) => UpdateBalanceBarWidth();

    private void UpdateBalanceBarWidth()
    {
        if (BalanceBarFill is null || BalanceBarTrack is null)
        {
            return;
        }

        double width = BalanceBarTrack.ActualWidth;
        BalanceBarFill.Width = width <= 0 ? 0 : width * _balanceBarPercent / 100.0;
    }

    private static string FormatAgo(DateTimeOffset when)
    {
        TimeSpan span = DateTimeOffset.Now - when;
        if (span.TotalSeconds < 60)
        {
            return "just now";
        }

        if (span.TotalMinutes < 60)
        {
            return $"{(int)span.TotalMinutes} min ago";
        }

        if (span.TotalHours < 24)
        {
            return $"{(int)span.TotalHours} h ago";
        }

        return $"{(int)span.TotalDays} d ago";
    }

    private static string GetRequestedRangeLabel(DateRange range) => range.Kind switch
    {
        RangeKind.Day => "today",
        RangeKind.Week => "last 7 days",
        RangeKind.Month => "last 30 days",
        RangeKind.ThreeMonths => "last 3 months",
        RangeKind.Custom => FormatCustomRangeLabel(range),
        _ => "last 7 days",
    };

    private static string FormatCustomRangeLabel(DateRange range)
    {
        DateTime start = range.StartLocalDate.Date;
        DateTime end = range.EndLocalDate.Date;
        if (start == end)
        {
            return start.ToString("MMM d", CultureInfo.InvariantCulture);
        }

        if (start.Year == end.Year)
        {
            return $"{start.ToString("MMM d", CultureInfo.InvariantCulture)} – {end.ToString("MMM d", CultureInfo.InvariantCulture)}";
        }

        return $"{start.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)} – {end.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)}";
    }

    private void RenderSpendingChart(List<BalanceSample> samples, DateRange range, IReadOnlyDictionary<DateTime, decimal>? platformDailyCosts)
    {
        List<SpendBucket> buckets = HistoryStore.GetSpendBuckets(samples, range, platformDailyCosts);
        decimal total = buckets.Sum(bucket => bucket.Amount);
        SpendingTotalText.Text = $"Total: {FormatMoney(total, _balance?.Symbol ?? "$")}";

        SpendingChartHost.Children.Clear();
        if (total <= 0)
        {
            SpendingChartHost.Visibility = Visibility.Collapsed;
            SpendingEmptyText.Visibility = Visibility.Visible;
            SpendingEmptyText.Text = platformDailyCosts is not null
                ? "No spending in this range."
                : "No spending recorded yet. Spend data appears after a few balance checks.";
            return;
        }

        SpendingChartHost.Visibility = Visibility.Visible;
        SpendingEmptyText.Visibility = Visibility.Collapsed;

        Brush teal = (Brush)Application.Current.Resources["TealBrush"];
        Brush orange = (Brush)Application.Current.Resources["OrangeBrush"];
        Brush secondary = (Brush)Application.Current.Resources["SecondaryTextBrush"];
        decimal max = buckets.Max(bucket => bucket.Amount);
        double maxBarHeight = 112;
        int count = buckets.Count;
        double barWidth = count <= 7 ? 24 : count <= 14 ? 18 : count <= 31 ? 10 : 12;
        double fontSize = count <= 14 ? 11 : 9;

        var chartGrid = new Grid();
        for (int i = 0; i < count; i++)
        {
            chartGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        for (int i = 0; i < count; i++)
        {
            SpendBucket bucket = buckets[i];
            var panel = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Center,
                Spacing = 4,
            };

            if (count <= 14)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = FormatMoney(bucket.Amount, _balance?.Symbol ?? "$").Replace(".00", string.Empty),
                    FontSize = 10,
                    Foreground = secondary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                });
            }

            double height = max > 0 ? Math.Max(4, (double)(bucket.Amount / max) * maxBarHeight) : 4;
            panel.Children.Add(new Border
            {
                Width = barWidth,
                Height = height,
                CornerRadius = new CornerRadius(4),
                Background = bucket.IsToday ? orange : teal,
                HorizontalAlignment = HorizontalAlignment.Center,
            });

            panel.Children.Add(new TextBlock
            {
                Text = bucket.Label,
                FontSize = fontSize,
                Foreground = secondary,
                HorizontalAlignment = HorizontalAlignment.Center,
            });

            Grid.SetColumn(panel, i);
            chartGrid.Children.Add(panel);
        }

        SpendingChartHost.Children.Add(chartGrid);
    }

    private void RenderRecentChanges(List<BalanceSample> samples, DateRange range, string symbol, UsageResult? usage, bool platformCostsAvailable)
    {
        RecentChangesPanel.Children.Clear();
        Brush secondary = (Brush)Application.Current.Resources["SecondaryTextBrush"];
        Brush primary = (Brush)Application.Current.Resources["PrimaryTextBrush"];
        Brush red = (Brush)Application.Current.Resources["RedBrush"];
        Brush teal = (Brush)Application.Current.Resources["TealBrush"];
        Brush border = (Brush)Application.Current.Resources["CardBorderBrush"];

        if (platformCostsAvailable && usage is not null)
        {
            List<DailyModelCost> entries = usage.DailyModelCosts
                .Where(entry => entry.Cost > 0m && entry.Date.Date >= range.StartLocalDate.Date && entry.Date.Date <= range.EndLocalDate.Date)
                .OrderByDescending(entry => entry.Date)
                .ThenByDescending(entry => entry.Cost)
                .ToList();
            RecentChangesEmptyText.Text = "No spending recorded in this range.";
            RecentChangesEmptyText.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            foreach (IGrouping<DateTime, DailyModelCost> day in entries.GroupBy(entry => entry.Date.Date))
            {
                decimal dayTotal = day.Sum(entry => entry.Cost);
                var header = new Grid { Padding = new Thickness(0, 10, 0, 6) };
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                header.Children.Add(new TextBlock
                {
                    Text = FormatRecentDayLabel(day.Key),
                    FontSize = 13,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = primary,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                var dayTotalText = new TextBlock
                {
                    Text = FormatMoneySigned(-dayTotal, symbol),
                    FontSize = 13,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = red,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                Grid.SetColumn(dayTotalText, 1);
                header.Children.Add(dayTotalText);
                RecentChangesPanel.Children.Add(header);

                List<DailyModelCost> dayModels = day.ToList();
                for (int index = 0; index < dayModels.Count; index++)
                {
                    DailyModelCost item = dayModels[index];
                    var row = new Grid { Padding = new Thickness(12, 5, 0, 5) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.Children.Add(new TextBlock
                    {
                        Text = item.Model,
                        FontSize = 12,
                        Foreground = secondary,
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                    var costText = new TextBlock
                    {
                        Text = FormatMoneySigned(-item.Cost, symbol),
                        FontSize = 12,
                        Foreground = red,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    Grid.SetColumn(costText, 1);
                    row.Children.Add(costText);
                    bool isLastModel = index == dayModels.Count - 1;
                    RecentChangesPanel.Children.Add(new Border
                    {
                        BorderBrush = border,
                        BorderThickness = new Thickness(0, 0, 0, isLastModel ? 0 : 1),
                        Child = row,
                    });
                }
            }

            return;
        }

        if (usage?.Status == UsageStatus.Error)
        {
            RecentChangesEmptyText.Text = "Couldn't load spending changes — try Refresh to retry.";
            RecentChangesEmptyText.Visibility = Visibility.Visible;
            return;
        }

        RecentChangesEmptyText.Text = "No balance changes recorded yet.";
        List<BalanceChange> changes = HistoryStore.GetRecentChanges(samples, range, 6);
        RecentChangesEmptyText.Visibility = changes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (BalanceChange change in changes)
        {
            var row = new Grid { Padding = new Thickness(0, 10, 0, 10) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            row.Children.Add(new TextBlock
            {
                Text = change.Timestamp.ToLocalTime().ToString("ddd MMM d, h:mm tt", CultureInfo.InvariantCulture),
                FontSize = 13,
                Foreground = secondary,
                VerticalAlignment = VerticalAlignment.Center,
            });

            var balanceText = new TextBlock
            {
                Text = FormatMoney(change.Total, symbol),
                FontSize = 14,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = primary,
                Margin = new Thickness(12, 0, 18, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(balanceText, 1);
            row.Children.Add(balanceText);

            var deltaText = new TextBlock
            {
                Text = change.Delta > 0 ? $"Added {FormatMoneySigned(change.Delta, symbol)}" : FormatMoneySigned(change.Delta, symbol),
                FontSize = 13,
                Foreground = change.Delta > 0 ? teal : red,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            Grid.SetColumn(deltaText, 2);
            row.Children.Add(deltaText);

            var container = new Border
            {
                BorderBrush = border,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = row,
            };
            RecentChangesPanel.Children.Add(container);
        }
    }

    private static string FormatRecentDayLabel(DateTime date)
    {
        DateTime today = DateTime.Today;
        if (date.Date == today)
        {
            return "Today";
        }

        if (date.Date == today.AddDays(-1))
        {
            return "Yesterday";
        }

        return date.Year == today.Year
            ? date.ToString("ddd, MMM d", CultureInfo.InvariantCulture)
            : date.ToString("ddd, MMM d, yyyy", CultureInfo.InvariantCulture);
    }

    private void RenderModels()
    {
        if (ModelsStateText is null)
        {
            return;
        }

        Brush secondary = (Brush)Application.Current.Resources["SecondaryTextBrush"];
        Brush primary = (Brush)Application.Current.Resources["PrimaryTextBrush"];
        Brush border = (Brush)Application.Current.Resources["CardBorderBrush"];

        if (_usageLoading || !_usageRangeSet || _usageRange != _selectedRange)
        {
            ModelsTablePanel.Visibility = Visibility.Collapsed;
            ModelsStateText.Visibility = Visibility.Visible;
            ModelsStateText.Text = string.Empty;
            ModelsOpenSettingsButton.Visibility = Visibility.Collapsed;
            ModelsRetryButton.Visibility = Visibility.Collapsed;
            return;
        }

        UsageResult? usage = _usage;
        if (usage is null || usage.Status != UsageStatus.Success)
        {
            ModelsTablePanel.Visibility = Visibility.Collapsed;
            ModelsStateText.Visibility = Visibility.Visible;
            ModelsStateText.Text = usage?.Message ?? "No session token yet. Add one in Settings to see your models.";
            ModelsOpenSettingsButton.Visibility = usage?.Status is UsageStatus.NoToken or UsageStatus.TokenExpired
                ? Visibility.Visible
                : Visibility.Collapsed;
            ModelsRetryButton.Visibility = usage?.Status == UsageStatus.Error
                ? Visibility.Visible
                : Visibility.Collapsed;
            return;
        }

        List<ModelUsageRow> visibleModels = usage.Models
            .Where(model => model.Tokens > 0 || model.Requests > 0 || model.Cost > 0)
            .ToList();
        if (visibleModels.Count == 0)
        {
            ModelsTablePanel.Visibility = Visibility.Collapsed;
            ModelsStateText.Visibility = Visibility.Visible;
            ModelsStateText.Text = "No model usage in this range.";
            ModelsOpenSettingsButton.Visibility = Visibility.Collapsed;
            ModelsRetryButton.Visibility = Visibility.Collapsed;
            return;
        }

        ModelsStateText.Visibility = Visibility.Collapsed;
        ModelsOpenSettingsButton.Visibility = Visibility.Collapsed;
        ModelsRetryButton.Visibility = Visibility.Collapsed;
        ModelsTablePanel.Visibility = Visibility.Visible;
        ModelsRowsPanel.Children.Clear();

        for (int index = 0; index < visibleModels.Count; index++)
        {
            ModelUsageRow model = visibleModels[index];
            var row = new Grid { Padding = new Thickness(0, 10, 0, 10) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            row.Children.Add(new TextBlock
            {
                Text = model.Model,
                FontSize = 14,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = primary,
            });

            var tokensText = new TextBlock
            {
                Text = FormatCompactTokens(model.Tokens),
                FontSize = 13,
                Foreground = primary,
                Width = 100,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(tokensText, 1);
            row.Children.Add(tokensText);

            var costText = new TextBlock
            {
                Text = FormatMoney(model.Cost, "$"),
                FontSize = 13,
                Foreground = primary,
                Width = 84,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(costText, 2);
            row.Children.Add(costText);

            bool hasFollowingVisibleRow = index < visibleModels.Count - 1;
            ModelsRowsPanel.Children.Add(new Border
            {
                BorderBrush = border,
                BorderThickness = new Thickness(0, 0, 0, hasFollowingVisibleRow ? 1 : 0),
                Child = row,
            });
        }

        if (usage.TotalRequests > 0)
        {
            ModelsSummaryText.Text = $"{usage.TotalRequests:N0} requests · {usage.CachedPercent}% cached";
        }
        else
        {
            ModelsSummaryText.Text = "Requests and cache stats are not available from the website.";
        }
    }

    private void OnModelsRetryClicked(object sender, RoutedEventArgs e) => _ = RefreshAllAsync();

    private void UpdateRangeButtonVisuals()
    {
        RangeButton.Content = _selectedRange.Kind switch
        {
            RangeKind.Day => "Past day",
            RangeKind.Week => "Past week",
            RangeKind.Month => "Past month",
            RangeKind.ThreeMonths => "Past 3 months",
            RangeKind.Custom => FormatCustomRangeLabel(_selectedRange),
            _ => "Past week",
        };

        ApplyRangeOptionStyle(RangeDayButton, "Past day", _selectedRange.Kind == RangeKind.Day);
        ApplyRangeOptionStyle(RangeWeekButton, "Past week", _selectedRange.Kind == RangeKind.Week);
        ApplyRangeOptionStyle(RangeMonthButton, "Past month", _selectedRange.Kind == RangeKind.Month);
        ApplyRangeOptionStyle(RangeThreeMonthsButton, "Past 3 months", _selectedRange.Kind == RangeKind.ThreeMonths);
    }

    private void ApplyRangeOptionStyle(Button button, string text, bool selected)
    {
        button.Content = selected ? $"{text}   ✓" : text;
        button.Background = selected ? (Brush)Application.Current.Resources["TealSoftBrush"] : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        button.BorderBrush = selected
            ? (Brush)Application.Current.Resources["TealBrush"]
            : (Brush)Application.Current.Resources["CardBorderBrush"];
        button.Foreground = selected
            ? (Brush)Application.Current.Resources["TealBrush"]
            : (Brush)Application.Current.Resources["PrimaryTextBrush"];
    }

    private void OnRangeOptionClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag })
        {
            return;
        }

        DateTime today = DateTime.Today;
        DateRange range = tag switch
        {
            "Day" => new DateRange(RangeKind.Day, today, today),
            "Week" => new DateRange(RangeKind.Week, today.AddDays(-6), today),
            "Month" => new DateRange(RangeKind.Month, today.AddDays(-29), today),
            "ThreeMonths" => new DateRange(RangeKind.ThreeMonths, today.AddDays(-89), today),
            _ => _selectedRange,
        };
        ApplySelectedRange(range);
    }

    private void OnApplyCustomRangeClicked(object sender, RoutedEventArgs e)
    {
        if (StartDatePicker.Date is not DateTimeOffset start || EndDatePicker.Date is not DateTimeOffset end)
        {
            return;
        }

        DateTime startDate = start.Date;
        DateTime endDate = end.Date;
        if (startDate > endDate)
        {
            (startDate, endDate) = (endDate, startDate);
        }

        ApplySelectedRange(new DateRange(RangeKind.Custom, startDate, endDate));
    }

    private void ApplySelectedRange(DateRange range)
    {
        _selectedRange = range;
        _usage = null;
        _usageRangeSet = false;
        _usageLoading = !string.IsNullOrWhiteSpace(SecretProtector.Unprotect(_settings.SessionTokenProtected));
        UpdateRangeButtonVisuals();
        RangeFlyout.Hide();
        UpdateBalancePage();
        _ = RefreshUsageAsync();
    }
}
