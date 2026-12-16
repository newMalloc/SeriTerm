using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using SeriTerm.App.Services;
using SeriTerm.App.ViewModels;
using Windows.Foundation;

namespace SeriTerm.App.Tests;

public sealed class DesktopBackdropTests
{
    private sealed class DesktopFactAttribute : FactAttribute
    {
        public DesktopFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = 0)
            : base(sourceFilePath, sourceLineNumber)
        {
            if (Environment.GetEnvironmentVariable("SERITERM_TEST_DESKTOP_BLUR") != "1")
                Skip = "Set SERITERM_TEST_DESKTOP_BLUR=1 on an interactive desktop with transparency enabled and no competing windows.";
        }
    }

    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public Task MaterialAndWallpaperSwitchWithoutChangingWorkspaceLayout(ThemeMode theme) => UiThread.Run(async () =>
    {
        await using var harness = new AppHarness();
        harness.Vm.SelectedTheme = theme;
        var window = new MainWindow(harness.Vm, harness.Theme);
        try
        {
            window.Activate();
            await UiThread.Drain();
            var solid = LayoutTests.Find<Border>(window, "SolidBackground");
            var wallpaper = LayoutTests.Find<Image>(window, "Wallpaper");
            var log = LayoutTests.Find<Border>(window, "LogCard");
            var settingsSurface = LayoutTests.Find<Border>(window, "SettingsSurface");
            var originalSettingsBackground = settingsSurface.Background;
            var expanders = new[] { "AdvancedConnectionExpander", "PresetExpander", "ReceiveDisplayExpander", "LogFileExpander", "McpExpander" }
                .Select(name => LayoutTests.Find<Expander>(window, name)).ToArray();
            var headers = expanders.Select(expander => Assert.IsAssignableFrom<ToggleButton>(FindVisual(expander, "ExpanderHeader"))).ToArray();
            var originalBackgrounds = expanders.Select(expander => Assert.IsType<SolidColorBrush>(expander.Background).Color).ToArray();
            var settings = LayoutTests.Find<SeriTerm.App.Controls.SettingsFlyout>(window, "SettingsPanel");
            var glassCard = Assert.IsType<Border>(settings.FindName("GlassSettingsRows"));
            var imageCard = Assert.IsType<Border>(settings.FindName("ImageSettings"));
            var logSize = new Size(log.ActualWidth, log.ActualHeight);

            Assert.Null(window.SystemBackdrop);
            Assert.Equal(Visibility.Visible, solid.Visibility);
            harness.Vm.BackgroundMode = BackdropMode.Desktop;
            if (DesktopBackdrop.IsAvailable)
            {
                Assert.IsType<DesktopBackdrop>(window.SystemBackdrop);
                Assert.Equal(Visibility.Collapsed, solid.Visibility);
                var lowTransparency = Assert.IsType<SolidColorBrush>(log.Background).Color.A;
                var lowSettingsTransparency = Assert.IsType<SolidColorBrush>(settingsSurface.Background).Color.A;
                harness.Vm.GlassTransparency = 75;
                Assert.True(Assert.IsType<SolidColorBrush>(log.Background).Color.A < lowTransparency);
                Assert.True(Assert.IsType<SolidColorBrush>(settingsSurface.Background).Color.A < lowSettingsTransparency);
                Assert.True(Assert.IsType<SolidColorBrush>(settingsSurface.Background).Color.A < 255);
                AssertMaterialMatches(log, expanders, headers, glassCard, imageCard);
                var gear = LayoutTests.Find<ToggleButton>(window, "SettingsButton");
                var workspace = LayoutTests.Find<Grid>(window, "WorkspaceContent");
                gear.IsChecked = true;
                window.RootElement.UpdateLayout();
                await UiThread.Drain();
                await WaitForAsync(() => workspace.Clip is not null);
                var clip = Assert.IsType<RectangleGeometry>(workspace.Clip);
                Assert.InRange(clip.Rect.Width, 1, workspace.ActualWidth - 1);
                gear.IsChecked = false;
                Assert.Null(workspace.Clip);
            }

            var picture = Path.Combine(harness.DirectoryPath, "wallpaper.bmp");
            await File.WriteAllBytesAsync(picture,
            [
                0x42, 0x4D, 58, 0, 0, 0, 0, 0, 0, 0, 54, 0, 0, 0,
                40, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 24, 0,
                0, 0, 0, 0, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                0, 0, 0, 0, 0, 0, 0, 0, 64, 128, 255, 0,
            ]);
            harness.Vm.BackgroundImagePath = picture;
            harness.Vm.BackgroundMode = BackdropMode.Image;
            harness.Vm.BackgroundImageOpacity = 0.55;
            await WaitForAsync(() => wallpaper.Visibility == Visibility.Visible);
            Assert.NotNull(wallpaper.Source);
            Assert.Equal(0.55, wallpaper.Opacity, precision: 6);
            Assert.Null(window.SystemBackdrop);
            Assert.Same(originalSettingsBackground, settingsSurface.Background);
            AssertMaterialMatches(log, expanders, headers, glassCard, imageCard);

            harness.Vm.BackgroundImagePath = Path.Combine(harness.DirectoryPath, "missing.bmp");
            await WaitForAsync(() => wallpaper.Visibility == Visibility.Collapsed && wallpaper.Source is null);
            Assert.Equal(Visibility.Visible, solid.Visibility);
            for (var i = 0; i < expanders.Length; i++)
            {
                Assert.Equal(originalBackgrounds[i], Assert.IsType<SolidColorBrush>(expanders[i].Background).Color);
                Assert.Equal(originalBackgrounds[i], Assert.IsType<SolidColorBrush>(headers[i].Background).Color);
            }
            Assert.Equal(logSize, new Size(log.ActualWidth, log.ActualHeight));
        }
        finally
        {
            await LayoutTests.CloseWindowAsync(window);
        }
    });

    private static void AssertMaterialMatches(Border log, Expander[] expanders, ToggleButton[] headers, params Border[] cards)
    {
        var expected = Assert.IsType<SolidColorBrush>(log.Background).Color;
        Assert.True(expected.A < 255);
        foreach (var expander in expanders)
            Assert.Equal(expected, Assert.IsType<SolidColorBrush>(expander.Background).Color);
        foreach (var header in headers)
            Assert.Equal(expected, Assert.IsType<SolidColorBrush>(header.Background).Color);
        foreach (var card in cards)
            Assert.Equal(expected, Assert.IsType<SolidColorBrush>(card.Background).Color);
    }

    private static DependencyObject? FindVisual(DependencyObject parent, string name)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is FrameworkElement element && element.Name == name)
                return child;
            if (FindVisual(child, name) is { } nested)
                return nested;
        }
        return null;
    }

    [DesktopFact]
    public Task DesktopAcrylicReactsToChangingContentBehindTheWindow() => UiThread.Run(async () =>
    {
        await using var harness = new AppHarness();
        Assert.True(DesktopBackdrop.IsAvailable, "Desktop acrylic is unavailable.");
        harness.Vm.Settings.WindowTopmost = true;

        var background = new Border { Background = new SolidColorBrush(Colors.Red) };
        var behind = new Window { Content = background };
        var window = new MainWindow(harness.Vm, harness.Theme);
        try
        {
            var workArea = DisplayArea.GetFromWindowId(window.AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            ((OverlappedPresenter)behind.AppWindow.Presenter).IsAlwaysOnTop = true;
            behind.AppWindow.MoveAndResize(workArea);
            behind.Activate();

            harness.Vm.BackgroundMode = BackdropMode.Desktop;
            harness.Vm.GlassTransparency = 80;
            window.Activate();
            await UiThread.Drain();
            var material = Assert.IsType<DesktopBackdrop>(window.SystemBackdrop);
            var mainHandle = WinRT.Interop.WindowNative.GetWindowHandle(window);
            await WaitForAsync(() => material.MaterialState == SystemBackdropState.Active,
                () => $"Desktop acrylic state is {material.MaterialState}. Test window foreground: {GetForegroundWindow() == mainHandle}.");

            var log = LayoutTests.Find<Border>(window, "LogCard");
            var point = log.TransformToVisual(window.RootElement).TransformPoint(new Point(80, log.ActualHeight / 2));
            var scale = window.RootElement.XamlRoot.RasterizationScale;
            var pixel = new NativePoint { X = (int)Math.Round(point.X * scale), Y = (int)Math.Round(point.Y * scale) };
            Assert.True(ClientToScreen(mainHandle, ref pixel));

            await Task.Delay(500);
            Assert.Equal(mainHandle, GetAncestor(WindowFromPoint(pixel), 2));
            uint red = ReadPixel(pixel);
            background.Background = new SolidColorBrush(Colors.Blue);
            await Task.Delay(500);
            Assert.Equal(mainHandle, GetAncestor(WindowFromPoint(pixel), 2));
            uint blue = ReadPixel(pixel);

            Assert.NotEqual(0xFFFFFFFFu, red);
            Assert.NotEqual(0xFFFFFFFFu, blue);
            Assert.True((red & 0xFF) > (blue & 0xFF) && (blue >> 16) > (red >> 16),
                $"Expected the desktop material to sample red and blue backgrounds. Red {red:X6}, blue {blue:X6}.");
        }
        finally
        {
            await LayoutTests.CloseWindowAsync(window);
            behind.Close();
        }
    });

    private static async Task WaitForAsync(Func<bool> predicate, Func<string>? failure = null)
    {
        for (int attempt = 0; attempt < 50; attempt++)
        {
            if (predicate())
                return;
            await Task.Delay(20);
        }
        Assert.True(predicate(), failure?.Invoke());
    }

    private static uint ReadPixel(NativePoint pixel)
    {
        nint dc = GetDC(0);
        try { return GetPixel(dc, pixel.X, pixel.Y); }
        finally { ReleaseDC(0, dc); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(nint hwnd, ref NativePoint pixel);

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint hwnd);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(NativePoint pixel);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint hwnd, nint dc);

    [DllImport("gdi32.dll")]
    private static extern uint GetPixel(nint dc, int x, int y);
}
