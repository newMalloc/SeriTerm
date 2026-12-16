using System.Runtime.InteropServices;

namespace SeriTerm.App.Services;

/// <summary>
/// 窗口级输入法控制。
///
/// 终端键盘焦点切入时临时分离输入法上下文，切出后恢复原上下文。
/// </summary>
internal static class ImeControl
{
    [DllImport("imm32.dll", SetLastError = true)]
    private static extern IntPtr ImmAssociateContext(IntPtr hWnd, IntPtr hIMC);

    /// <summary>摘掉输入法上下文，返回原来的上下文（用于恢复）。</summary>
    public static IntPtr Detach(IntPtr hwnd) => ImmAssociateContext(hwnd, IntPtr.Zero);

    /// <summary>恢复之前摘掉的输入法上下文。</summary>
    public static void Restore(IntPtr hwnd, IntPtr hImc)
    {
        if (hwnd != IntPtr.Zero)
        {
            ImmAssociateContext(hwnd, hImc);
        }
    }
}
