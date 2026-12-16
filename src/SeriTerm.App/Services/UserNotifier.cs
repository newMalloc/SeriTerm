using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;

namespace SeriTerm.App.Services;

public interface IUserNotifier
{
    void ShowError(string title, string message);
    void ShowInfo(string title, string message);
    Task<string?> AskTextAsync(string title, string prompt, string defaultValue);
}

public sealed class MessageBoxNotifier : IUserNotifier
{
    public Task<string?> AskTextAsync(string title, string prompt, string defaultValue)
        => App.CurrentWindow?.RootElement.XamlRoot is { } root
            ? TextPrompt.ShowAsync(root, title, prompt, defaultValue)
            : Task.FromResult<string?>(null);

    public void ShowError(string title, string message) => Show(title, message, error: true);
    public void ShowInfo(string title, string message) => Show(title, message, error: false);

    private static void Show(string title, string message, bool error)
    {
        var window = App.CurrentWindow;
        if (window is { } && !window.DispatcherQueue.HasThreadAccess)
        {
            window.DispatcherQueue.TryEnqueue(() => ShowNative(window, title, message, error));
            return;
        }

        ShowNative(window, title, message, error);
    }

    internal static void ShowNative(Window? owner, string title, string message, bool error)
        => MessageBox(owner is null ? 0 : WinRT.Interop.WindowNative.GetWindowHandle(owner),
            message, title, error ? 0x10u : 0x40u);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(nint owner, string message, string title, uint type);
}
