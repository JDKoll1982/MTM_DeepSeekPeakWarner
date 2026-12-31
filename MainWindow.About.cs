using Microsoft.UI.Xaml;

namespace DeepSeekPeakWarner;

public sealed partial class MainWindow
{
    private async void OnAboutClicked(object sender, RoutedEventArgs e) => await ShowAboutAsync();

    private async System.Threading.Tasks.Task ShowAboutAsync()
    {
        AboutVersionText.Text = $"Version {AppVersionInfo.Version}";
        AboutDialog.XamlRoot = RootGrid.XamlRoot;
        await AboutDialog.ShowAsync();
    }

    private void OnOpenGitHubClicked(object sender, RoutedEventArgs e) => OpenUrl(AppVersionInfo.GitHubUrl);
}
