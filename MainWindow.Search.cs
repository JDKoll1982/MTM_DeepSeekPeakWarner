using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;

namespace DeepSeekPeakWarner;

public sealed partial class MainWindow
{
    private readonly List<SearchResult> _allSearchResults =
    [
        new() { Glyph = "\uE80F", Title = "Dashboard", Category = "Page", Keywords = "home status peak timeline", Kind = "Page", Target = "Dashboard" },
        new() { Glyph = "\uE8C7", Title = "Balance", Category = "Page", Keywords = "money left spend chart models usage", Kind = "Page", Target = "Balance" },
        new() { Glyph = "\uE823", Title = "Pricing times", Category = "Page", Keywords = "expensive cheap utc schedule windows", Kind = "Page", Target = "Pricing" },
        new() { Glyph = "\uE713", Title = "Settings", Category = "Page", Keywords = "preferences options config", Kind = "Page", Target = "Settings" },

        new() { Glyph = "\uE7BA", Title = "Show warnings", Category = "Setting", Keywords = "alerts notifications warnings enabled", Kind = "Setting", Target = "WarningsToggle" },
        new() { Glyph = "\uE7BA", Title = "Only warn while this app is open", Category = "Setting", Keywords = "watch process warning open running", Kind = "Setting", Target = "WarnOnlyToggle" },
        new() { Glyph = "\uE756", Title = "App to watch", Category = "Setting", Keywords = "process code vs code app", Kind = "Setting", Target = "ProcessNameBox" },
        new() { Glyph = "\uE823", Title = "Wait between warnings", Category = "Setting", Keywords = "cooldown minutes repeat warnings", Kind = "Setting", Target = "CooldownBox" },
        new() { Glyph = "\uE916", Title = "Check pricing every", Category = "Setting", Keywords = "interval seconds check pricing", Kind = "Setting", Target = "IntervalBox" },
        new() { Glyph = "\uE8C7", Title = "Show money left in tray tip", Category = "Setting", Keywords = "balance tray tooltip money left", Kind = "Setting", Target = "ShowBalanceTrayToggle" },
        new() { Glyph = "\uE72E", Title = "API key", Category = "Setting", Keywords = "deepseek key credentials encrypted account", Kind = "Setting", Target = "ApiKeyBox" },
        new() { Glyph = "\uE72E", Title = "Session token", Category = "Setting", Keywords = "models token platform login account", Kind = "Setting", Target = "SessionTokenBox" },
        new() { Glyph = "\uE8C7", Title = "Alert me below", Category = "Setting", Keywords = "low balance threshold dollar alert", Kind = "Setting", Target = "AlertBelowBox" },
        new() { Glyph = "\uE916", Title = "Check money every", Category = "Setting", Keywords = "balance poll minutes refresh", Kind = "Setting", Target = "CheckMoneyBox" },
        new() { Glyph = "\uE7E8", Title = "Start hidden in tray", Category = "Setting", Keywords = "startup minimize hidden tray", Kind = "Setting", Target = "StartMinimizedToggle" },
        new() { Glyph = "\uE7E8", Title = "Start with Windows", Category = "Setting", Keywords = "startup windows login automatic", Kind = "Setting", Target = "StartupToggle" },
        new() { Glyph = "\uE711", Title = "When I close the window", Category = "Setting", Keywords = "close behavior ask keep in tray close entirely", Kind = "Setting", Target = "CloseBehaviorCombo" },
        new() { Glyph = "\uE8C7", Title = "Auto-select top-up amount", Category = "Setting", Keywords = "top up add money amount preset", Kind = "Setting", Target = "AutoTopUpAmountCombo" },

        new() { Glyph = "\uE710", Title = "Add money", Category = "Action", Keywords = "top up topup pay platform", Kind = "Action", Target = "AddMoney" },
        new() { Glyph = "\uE72C", Title = "Refresh balance", Category = "Action", Keywords = "balance refresh reload update", Kind = "Action", Target = "RefreshBalance" },
        new() { Glyph = "\uE8A7", Title = "View usage", Category = "Action", Keywords = "usage website platform models", Kind = "Action", Target = "ViewUsage" },
        new() { Glyph = "\uE72E", Title = "My API keys", Category = "Action", Keywords = "api keys platform website", Kind = "Action", Target = "MyApiKeys" },
        new() { Glyph = "\uE946", Title = "About", Category = "Action", Keywords = "about version author info", Kind = "Action", Target = "About" },
        new() { Glyph = "\uE7E8", Title = "Keep in tray", Category = "Action", Keywords = "close keep running tray hide window", Kind = "Action", Target = "KeepInTray" },
        new() { Glyph = "\uE711", Title = "Close entirely", Category = "Action", Keywords = "exit quit close entirely application", Kind = "Action", Target = "CloseEntirely" },
    ];

    private bool _suppressSearch;
    private bool _searchInitialized;

    private void InitializeSearch()
    {
        if (_searchInitialized)
        {
            return;
        }

        _searchInitialized = true;
        SearchResultsList.ItemsSource = _allSearchResults;
        SearchResultsBorder.Visibility = Visibility.Collapsed;
    }

    private void OnSearchAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        SearchBox.Focus(FocusState.Programmatic);
        SearchBox.SelectAll();
        UpdateSearchResults();
        ShowSearchResults();
    }

    private void OnSearchGotFocus(object sender, RoutedEventArgs e)
    {
        UpdateSearchResults();
        ShowSearchResults();
    }

    private void OnSearchLostFocus(object sender, RoutedEventArgs e)
    {
        RootGrid.DispatcherQueue.TryEnqueue(() =>
        {
            object? focused = FocusManager.GetFocusedElement(RootGrid.XamlRoot);
            if (focused is DependencyObject dependencyObject && IsInside(dependencyObject, SearchResultsBorder))
            {
                return;
            }

            CloseSearchResults();
        });
    }

    private static bool IsInside(DependencyObject element, DependencyObject container)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (ReferenceEquals(current, container))
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressSearch)
        {
            return;
        }

        UpdateSearchResults();
        if (SearchBox.FocusState != FocusState.Unfocused)
        {
            ShowSearchResults();
        }
    }

    private void UpdateSearchResults()
    {
        if (SearchResultsList is null)
        {
            return;
        }

        string query = (SearchBox.Text ?? string.Empty).Trim();
        List<SearchResult> matches;
        if (string.IsNullOrEmpty(query))
        {
            matches = _allSearchResults;
        }
        else
        {
            string[] tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            matches = _allSearchResults
                .Where(result => tokens.All(token =>
                    result.Title.Contains(token, StringComparison.OrdinalIgnoreCase)
                    || result.Category.Contains(token, StringComparison.OrdinalIgnoreCase)
                    || result.Keywords.Contains(token, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }

        SearchResultsList.ItemsSource = matches;
        SearchResultsList.SelectedIndex = matches.Count > 0 ? 0 : -1;
    }

    private void ShowSearchResults()
    {
        if (SearchResultsList is null)
        {
            return;
        }

        bool hasItems = SearchResultsList.Items.Count > 0;
        if (hasItems)
        {
            PositionSearchResults();
        }

        SearchResultsBorder.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
        if (hasItems && SearchResultsList.SelectedIndex < 0)
        {
            SearchResultsList.SelectedIndex = 0;
        }
    }

    private void PositionSearchResults()
    {
        if (SearchPill is null || SearchResultsBorder is null || RootGrid is null)
        {
            return;
        }

        double width = SearchPill.ActualWidth > 0 ? SearchPill.ActualWidth : 360;
        GeneralTransform transform = SearchPill.TransformToVisual(RootGrid);
        Point origin = transform.TransformPoint(new Point(0, 0));
        SearchResultsBorder.Width = width;
        SearchResultsBorder.Margin = new Thickness(origin.X, origin.Y + SearchPill.ActualHeight + 6, 0, 0);
    }

    private void CloseSearchResults() => SearchResultsBorder.Visibility = Visibility.Collapsed;

    private void OnSearchKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (SearchResultsBorder.Visibility != Visibility.Visible)
        {
            if (e.Key == VirtualKey.Down || e.Key == VirtualKey.Enter)
            {
                ShowSearchResults();
                e.Handled = true;
            }

            return;
        }

        int count = SearchResultsList.Items.Count;
        if (e.Key == VirtualKey.Down && count > 0)
        {
            int next = Math.Min(count - 1, SearchResultsList.SelectedIndex + 1);
            SearchResultsList.SelectedIndex = next;
            if (SearchResultsList.SelectedItem is not null)
            {
                SearchResultsList.ScrollIntoView(SearchResultsList.SelectedItem);
            }

            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Up && count > 0)
        {
            int next = Math.Max(0, SearchResultsList.SelectedIndex - 1);
            SearchResultsList.SelectedIndex = next;
            if (SearchResultsList.SelectedItem is not null)
            {
                SearchResultsList.ScrollIntoView(SearchResultsList.SelectedItem);
            }

            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Enter)
        {
            ExecuteSelectedSearchResult();
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Escape)
        {
            CloseSearchResults();
            e.Handled = true;
        }
    }

    private void OnSearchResultItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is SearchResult result)
        {
            ExecuteSearchResult(result);
        }
    }

    private void ExecuteSelectedSearchResult()
    {
        if (SearchResultsList.SelectedItem is SearchResult result)
        {
            ExecuteSearchResult(result);
        }
    }

    private void ExecuteSearchResult(SearchResult result)
    {
        _suppressSearch = true;
        SearchBox.Text = string.Empty;
        _suppressSearch = false;
        CloseSearchResults();

        switch (result.Kind)
        {
            case "Page":
                NavigateTo(result.Target);
                break;
            case "Setting":
                NavigateTo("Settings");
                RootGrid.DispatcherQueue.TryEnqueue(() => FocusSettingControl(result.Target));
                break;
            case "Action":
                RunSearchAction(result.Target);
                break;
        }
    }

    private void RunSearchAction(string action)
    {
        switch (action)
        {
            case "AddMoney":
                OpenTopUpPage();
                break;
            case "RefreshBalance":
                _ = RefreshAllAsync();
                break;
            case "ViewUsage":
                OpenUrl(Service_DeepSeekUsage.UsageUrl);
                break;
            case "MyApiKeys":
                OpenUrl(Service_DeepSeekUsage.ApiKeysUrl);
                break;
            case "About":
                _ = ShowAboutAsync();
                break;
            case "KeepInTray":
                AppWindow.Hide();
                break;
            case "CloseEntirely":
                ExitApplication();
                break;
        }
    }

    private void FocusSettingControl(string target)
    {
        Control? control = target switch
        {
            "WarningsToggle" => WarningsToggle,
            "WarnOnlyToggle" => WarnOnlyToggle,
            "ProcessNameBox" => ProcessNameBox,
            "CooldownBox" => CooldownBox,
            "IntervalBox" => IntervalBox,
            "ShowBalanceTrayToggle" => ShowBalanceTrayToggle,
            "ApiKeyBox" => ApiKeyBox,
            "SessionTokenBox" => SessionTokenBox,
            "AlertBelowBox" => AlertBelowBox,
            "CheckMoneyBox" => CheckMoneyBox,
            "StartMinimizedToggle" => StartMinimizedToggle,
            "StartupToggle" => StartupToggle,
            "CloseBehaviorCombo" => CloseBehaviorCombo,
            "AutoTopUpAmountCombo" => AutoTopUpAmountCombo,
            _ => null,
        };

        if (control is null)
        {
            return;
        }

        control.StartBringIntoView();
        control.Focus(FocusState.Programmatic);
        Brush? original = control.Background;
        control.Background = (Brush)Application.Current.Resources["TealSoftBrush"];
        _ = RestoreSettingHighlightAsync(control, original);
    }

    private static async Task RestoreSettingHighlightAsync(Control control, Brush? original)
    {
        await Task.Delay(1400);
        control.Background = original;
    }
}
