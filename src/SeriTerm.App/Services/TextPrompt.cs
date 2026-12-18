using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace SeriTerm.App.Services;

internal static class TextPrompt
{
    public static async Task<string?> ShowAsync(MainWindow window, string title, string prompt, string defaultValue)
    {
        var input = new TextBox { Text = defaultValue, Header = prompt, MinWidth = 280 };
        var dialog = new ContentDialog
        {
            Title = title,
            Content = input,
            PrimaryButtonText = "确定",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
        };

        dialog.Opened += (_, _) =>
        {
            input.Focus(FocusState.Programmatic);
            input.SelectAll();
        };
        var accepted = false;
        input.KeyDown += (_, args) =>
        {
            if (args.Key != VirtualKey.Enter || string.IsNullOrWhiteSpace(input.Text))
                return;

            args.Handled = true;
            accepted = true;
            dialog.Hide();
        };
        dialog.PrimaryButtonClick += (_, args) => args.Cancel = string.IsNullOrWhiteSpace(input.Text);

        var result = await window.ShowDialogAsync(dialog);
        return accepted || result == ContentDialogResult.Primary ? input.Text.Trim() : null;
    }
}
