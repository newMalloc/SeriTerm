using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace SeriTerm.App;

public sealed partial class NoticeDialog : ContentDialog
{
    internal NoticeDialog(string title, string message, bool error)
    {
        InitializeComponent();
        AutomationProperties.SetName(this, title);
        Heading.Text = title;
        ErrorIcon.Visibility = error ? Visibility.Visible : Visibility.Collapsed;
        InfoIcon.Visibility = error ? Visibility.Collapsed : Visibility.Visible;

        const string marker = "\n\n详细信息：";
        var split = message.IndexOf(marker, StringComparison.Ordinal);
        Summary.Text = split > 0 ? message[..split] : message;
        Details.Visibility = split > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (split > 0)
            Diagnostic.Text = message[(split + marker.Length)..];
        Opened += (_, _) => Dismiss.Focus(FocusState.Programmatic);
    }

    private void OnDismiss(object sender, RoutedEventArgs e) => Hide();
}
