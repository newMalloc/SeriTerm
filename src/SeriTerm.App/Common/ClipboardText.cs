using System.Runtime.InteropServices;
using System.Text;
using Windows.ApplicationModel.DataTransfer;

namespace SeriTerm.App.Common;

/// <summary>
/// 往剪贴板写文本。剪贴板是全局资源，被别的进程占用时会抛
/// <see cref="COMException"/>（CLIPBRD_E_CANT_OPEN），所以统一在这里重试几次、
/// 失败也只是返回 false 让调用方去提示，而不是把异常丢给用户。
/// </summary>
public static class ClipboardText
{
    /// <summary>直接写入 Unicode 文本；剪贴板被占用时异步重试。</summary>
    public static async Task<(bool Success, int Error)> TrySetAsync(string text, IntPtr owner)
    {
        var error = 0;
        for (var attempt = 0; attempt < 8; attempt++)
        {
            if (TrySetNative(text, owner, out error)) return (true, 0);
            if (attempt < 7) await Task.Delay(100);
        }

        return (false, error);
    }

    private static bool TrySetNative(string text, IntPtr owner, out int error)
    {
        error = 0;
        var bytes = Encoding.Unicode.GetBytes(text + '\0');
        var memory = GlobalAlloc(0x0002, (nuint)bytes.Length);
        if (memory == IntPtr.Zero) { error = Marshal.GetLastWin32Error(); return false; }

        try
        {
            var pointer = GlobalLock(memory);
            if (pointer == IntPtr.Zero) { error = Marshal.GetLastWin32Error(); return false; }
            try { Marshal.Copy(bytes, 0, pointer, bytes.Length); }
            finally { GlobalUnlock(memory); }

            if (!OpenClipboard(owner)) { error = Marshal.GetLastWin32Error(); return false; }
            try
            {
                if (!EmptyClipboard()) { error = Marshal.GetLastWin32Error(); return false; }
                if (SetClipboardData(13, memory) == IntPtr.Zero)
                {
                    error = Marshal.GetLastWin32Error();
                    return false;
                }
                memory = IntPtr.Zero; // 所有权已转交给系统。
                return true;
            }
            finally { CloseClipboard(); }
        }
        finally { if (memory != IntPtr.Zero) GlobalFree(memory); }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint format, IntPtr memory);
    [DllImport("user32.dll")]
    private static extern bool CloseClipboard();
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll")]
    private static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalFree(IntPtr memory);

    public static bool TrySet(string text)
    {
        // 剪贴板被别的进程占用时会抛 COMException（CLIPBRD_E_CANT_OPEN），重试几次再认输
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                var data = new DataPackage();
                data.SetText(text);
                Clipboard.SetContent(data);
                Clipboard.Flush();
                return true;
            }
            catch (ExternalException)
            {
                Thread.Sleep(60);
            }
        }

        return false;
    }
}
