using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace SeriTerm.App;

public sealed partial class MainWindow
{
    private const int MinimumWindowWidth = 920;
    private const int MinimumWindowHeight = 600;
    private const uint MonitorDefaultToPrimary = 1;
    private const uint MonitorDefaultToNearest = 2;
    private const uint ShowMaximized = 3;
    private const uint RestoreToMaximized = 2;

    private void RestoreWindowPlacement()
    {
        var settings = _viewModel.Settings;
        nint monitor = FindMonitor(settings.WindowDisplayDevice);
        bool savedDisplayAvailable = monitor != 0;
        if (!savedDisplayAvailable)
            monitor = MonitorFromPoint(default, MonitorDefaultToPrimary);
        if (!TryGetMonitorInfo(monitor, out var info))
            return;

        var workArea = info.WorkArea;
        double scale = GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 && dpi > 0
            ? dpi / 96.0 : GetWindowDpi() / 96.0;
        UpdateMinimumWindowSize(workArea, scale);

        int width = WindowDimension(settings.WindowWidth, 1280, _presenter.PreferredMinimumWidth ?? 0, workArea.Width, scale);
        int height = WindowDimension(settings.WindowHeight, 800, _presenter.PreferredMinimumHeight ?? 0, workArea.Height, scale);
        int x = WindowOffset(savedDisplayAvailable ? settings.WindowOffsetX : double.NaN, workArea.Width - width, scale);
        int y = WindowOffset(savedDisplayAvailable ? settings.WindowOffsetY : double.NaN, workArea.Height - height, scale);
        AppWindow.MoveAndResize(new RectInt32(workArea.Left + x, workArea.Top + y, width, height));

        if (settings.WindowMaximized)
            _presenter.Maximize();
    }

    private void SaveWindowPlacement()
    {
        var settings = _viewModel.Settings;
        settings.WindowTopmost = _presenter.IsAlwaysOnTop;

        var placement = new WindowPlacement { Size = Marshal.SizeOf<WindowPlacement>() };
        var monitor = MonitorFromWindow(_hwnd, MonitorDefaultToNearest);
        if (!GetWindowPlacement(_hwnd, ref placement) || !TryGetMonitorInfo(monitor, out var info))
            return;

        var bounds = placement.NormalPosition;
        double scale = GetWindowDpi() / 96.0;
        settings.WindowWidth = bounds.Width / scale;
        settings.WindowHeight = bounds.Height / scale;
        settings.WindowDisplayDevice = info.Device;
        // WINDOWPLACEMENT 使用工作区坐标，减去屏幕原点后得到工作区内的偏移。
        settings.WindowOffsetX = (bounds.Left - info.MonitorArea.Left) / scale;
        settings.WindowOffsetY = (bounds.Top - info.MonitorArea.Top) / scale;
        settings.WindowMaximized = placement.ShowCommand == ShowMaximized ||
            (_presenter.State == OverlappedPresenterState.Minimized && (placement.Flags & RestoreToMaximized) != 0);
    }

    private void UpdateMinimumWindowSize()
    {
        if (TryGetMonitorInfo(MonitorFromWindow(_hwnd, MonitorDefaultToNearest), out var info))
            UpdateMinimumWindowSize(info.WorkArea, GetWindowDpi() / 96.0);
    }

    private void UpdateMinimumWindowSize(NativeRect workArea, double scale)
    {
        int width = Math.Min(workArea.Width, (int)Math.Ceiling(MinimumWindowWidth * scale));
        int height = Math.Min(workArea.Height, (int)Math.Ceiling(MinimumWindowHeight * scale));
        if (_presenter.PreferredMinimumWidth != width)
            _presenter.PreferredMinimumWidth = width;
        if (_presenter.PreferredMinimumHeight != height)
            _presenter.PreferredMinimumHeight = height;
    }

    private static int WindowDimension(double saved, int fallback, int minimum, int maximum, double scale)
    {
        double logicalSize = double.IsFinite(saved) && saved > 0 ? saved : fallback;
        return (int)Math.Clamp(Math.Round(logicalSize * scale), minimum, maximum);
    }

    private static int WindowOffset(double saved, int available, double scale)
        => double.IsFinite(saved) ? (int)Math.Clamp(Math.Round(saved * scale), 0, available) : available / 2;

    private int GetWindowDpi() => GetDpiForWindow(_hwnd) is > 0 and var dpi ? (int)dpi : 96;

    private static nint FindMonitor(string? device)
    {
        if (string.IsNullOrEmpty(device)) return 0;

        nint found = 0;
        EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            if (!TryGetMonitorInfo(monitor, out var info) ||
                !string.Equals(info.Device, device, StringComparison.OrdinalIgnoreCase))
                return true;
            found = monitor;
            return false;
        }, 0);
        return found;
    }

    private static bool TryGetMonitorInfo(nint monitor, out MonitorInfo info)
    {
        info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return monitor != 0 && GetMonitorInfo(monitor, ref info);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect MonitorArea;
        public NativeRect WorkArea;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string Device;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPlacement
    {
        public int Size;
        public uint Flags;
        public uint ShowCommand;
        public PointInt32 MinPosition;
        public PointInt32 MaxPosition;
        public NativeRect NormalPosition;
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(PointInt32 point, uint flags);

    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool MonitorEnumProc(nint monitor, nint dc, nint rect, nint data);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorEnumProc callback, nint data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowPlacement(nint hwnd, ref WindowPlacement placement);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint monitor, int type, out uint dpiX, out uint dpiY);
}
