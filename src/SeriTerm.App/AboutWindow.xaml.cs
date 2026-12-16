using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SeriTerm.App.Services;

namespace SeriTerm.App;

public partial class AboutWindow : ContentDialog
{
    public AboutWindow()
    {
        InitializeComponent();

        VersionText.Text = AppInfo.Version;
        RuntimeText.Text = AppInfo.RuntimeDescription;
        LicenseText.Text = $"{AppInfo.LicenseName} · {AppInfo.CopyrightHolder}";
        ThirdPartyText.Text = AppInfo.ThirdPartyNotice;

        if (AppInfo.CommitHash is { } commit)
        {
            CommitText.Text = AppInfo.ShortCommitHash!;
            ToolTipService.SetToolTip(CommitText, $"完整提交号：{commit}");
        }
        else
        {
            CommitLabel.Visibility = Visibility.Collapsed;
            CommitText.Visibility = Visibility.Collapsed;
        }

        ToolTipService.SetToolTip(RepositoryButton, AppInfo.RepositoryUrl);
        ToolTipService.SetToolTip(ReleasesButton, AppInfo.ReleasesUrl);
    }

    private void OnEscapeInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        e.Handled = true;
        Hide();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Hide();

    private void OnOpenRepositoryClick(object sender, RoutedEventArgs e) => OpenUrl(AppInfo.RepositoryUrl);
    private void OnOpenReleasesClick(object sender, RoutedEventArgs e) => OpenUrl(AppInfo.ReleasesUrl);

    private void OpenUrl(string url)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusHint.Text = $"打开失败：{ex.Message}（{url}）";
            StatusHint.Visibility = Visibility.Visible;
        }
    }
}
