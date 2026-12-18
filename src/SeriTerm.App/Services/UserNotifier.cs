using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;

namespace SeriTerm.App.Services;

public interface IUserNotifier
{
    void ShowError(string title, string message);
    void ShowInfo(string title, string message);
    Task<string?> AskTextAsync(string title, string prompt, string defaultValue);
}

public sealed class DialogNotifier : IUserNotifier
{
    public Task<string?> AskTextAsync(string title, string prompt, string defaultValue)
        => App.CurrentWindow is { } window
            ? TextPrompt.ShowAsync(window, title, prompt, defaultValue)
            : Task.FromResult<string?>(null);

    public void ShowError(string title, string message) => Show(title, message, error: true);
    public void ShowInfo(string title, string message) => Show(title, message, error: false);

    private static void Show(string title, string message, bool error)
    {
        if (App.CurrentWindow is { } window)
            window.DispatcherQueue.TryEnqueue(() => window.ShowNotice(title, message, error));
        else
            ShowNative(null, title, message, error);
    }

    internal static void ShowNative(Window? owner, string title, string message, bool error)
        => MessageBox(owner is null ? 0 : WinRT.Interop.WindowNative.GetWindowHandle(owner),
            message, title, error ? 0x10u : 0x40u);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(nint owner, string message, string title, uint type);
}
