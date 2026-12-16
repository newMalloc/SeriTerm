using System.IO;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.Storage.Pickers;
using SeriTerm.App.Services;
using Windows.Foundation;
using Windows.Graphics.Imaging;

namespace SeriTerm.App;

public sealed partial class MainWindow
{
    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;
    private const uint EsDisplayRequired = 0x00000002;

    private Control? _focusBeforeSettings;
    private bool _choosingBackgroundImage;
    private bool _restoreSettingsFocus = true;
    private string? _loadedWallpaperPath;
    private int _wallpaperRevision;
    private ImageSource? _customWallpaper;
    private DesktopBackdrop? _desktopBackdrop;
    private Brush? _surfaceBrush;

    private bool SettingsOpen => SettingsButton.IsChecked == true;

    private void OnWindowTopmostChanged(object? sender, EventArgs e)
    {
        _presenter.IsAlwaysOnTop = SettingsPanel.WindowTopmost;
        _viewModel.Settings.WindowTopmost = _presenter.IsAlwaysOnTop;
        _viewModel.PersistSettings();
    }

    private void OnSettingsToggled(object sender, RoutedEventArgs e)
    {
        if (SettingsOpen)
        {
            _focusBeforeSettings = FocusedElement as Control;
            SettingsOverlay.Visibility = Visibility.Visible;
            SettingsPanel.Open();
            DispatcherQueue.TryEnqueue(UpdateSettingsMask);
        }
        else
        {
            SettingsOverlay.Visibility = Visibility.Collapsed;
            UpdateSettingsMask();
            _viewModel.PersistSettings();
            if (_restoreSettingsFocus && _active && !_closing)
            {
                if (_focusBeforeSettings is { Visibility: Visibility.Visible, IsEnabled: true } previous)
                    previous.Focus(FocusState.Programmatic);
                else
                    SettingsButton.Focus(FocusState.Programmatic);
            }
            _focusBeforeSettings = null;
        }
        UpdateTerminalInputMethod();
    }

    private void CloseSettings(bool restoreFocus = true)
    {
        if (!SettingsOpen)
            return;

        _restoreSettingsFocus = restoreFocus;
        try
        {
            SettingsButton.IsChecked = false;
        }
        finally
        {
            _restoreSettingsFocus = true;
        }
    }

    private void OnSettingsCloseRequested(object sender, RoutedEventArgs e) => CloseSettings();

    private void OnSettingsOutsideClick(object sender, PointerRoutedEventArgs e)
    {
        CloseSettings();
        e.Handled = true;
    }

    private async void OnChooseSettingsImage(object sender, RoutedEventArgs e)
    {
        if (_choosingBackgroundImage || _closing)
            return;

        var picker = new FileOpenPicker(AppWindow.Id) { Title = "选择 SeriTerm 背景图片" };
        foreach (var extension in new[] { ".png", ".jpg", ".jpeg", ".bmp" })
            picker.FileTypeFilter.Add(extension);

        _choosingBackgroundImage = true;
        try
        {
            var selected = await picker.PickSingleFileAsync();
            if (_closing || selected is null)
                return;

            var image = await LoadCustomWallpaperAsync(selected.Path);
            if (_closing)
                return;
            if (image is null)
            {
                ShowWallpaperError("无法读取此图片，请选择有效的 PNG、JPG 或 BMP 文件。");
                return;
            }

            _loadedWallpaperPath = selected.Path;
            _wallpaperRevision++;
            _customWallpaper = image;
            _viewModel.BackgroundImageLabel = Path.GetFileName(selected.Path);
            if (_viewModel.BackgroundImagePath == selected.Path)
                ApplyBackdrop();
            else
                _viewModel.BackgroundImagePath = selected.Path;
        }
        catch (COMException)
        {
            if (!_closing)
                ShowWallpaperError("无法打开图片选择器，请重试。");
        }
        finally
        {
            _choosingBackgroundImage = false;
        }
    }

    private void ShowWallpaperError(string message)
        => MessageBoxNotifier.ShowNative(this, "无法加载背景图片", message, error: true);

    private void ApplyBackdrop()
    {
        if (_closing)
            return;

        bool useDesktop = _viewModel.BackgroundMode == BackdropMode.Desktop && DesktopBackdrop.IsAvailable;
        bool dark = RootGrid.ActualTheme == ElementTheme.Dark;
        if (useDesktop)
        {
            if (_desktopBackdrop is null)
            {
                _desktopBackdrop = new DesktopBackdrop();
                _desktopBackdrop.Update(dark, _viewModel.GlassBlurLevel, _viewModel.GlassTransparency);
                SystemBackdrop = _desktopBackdrop;
            }
            else
            {
                _desktopBackdrop.Update(dark, _viewModel.GlassBlurLevel, _viewModel.GlassTransparency);
            }
        }
        else if (_desktopBackdrop is not null)
        {
            SystemBackdrop = null;
            _desktopBackdrop = null;
        }

        SettingsPanel.IsDesktopGlassEnabled = DesktopBackdrop.IsAvailable;
        SolidBackground.Visibility = useDesktop ? Visibility.Collapsed : Visibility.Visible;

        if (_viewModel.BackgroundMode == BackdropMode.Image)
        {
            var path = _viewModel.BackgroundImagePath;
            if (_loadedWallpaperPath != path)
            {
                _loadedWallpaperPath = path;
                _customWallpaper = null;
                _ = LoadConfiguredWallpaperAsync(path, ++_wallpaperRevision);
            }
        }

        bool showImage = _viewModel.BackgroundMode == BackdropMode.Image && _customWallpaper is not null;
        Wallpaper.Source = showImage ? _customWallpaper : null;
        Wallpaper.Visibility = showImage ? Visibility.Visible : Visibility.Collapsed;
        WallpaperTint.Visibility = Wallpaper.Visibility;
        ApplySurfaceMaterial(useDesktop || showImage, useDesktop, dark, useDesktop ? _viewModel.GlassTransparency : 25);
        UpdateSettingsMask();
    }

    private void OnSettingsMaskSizeChanged(object sender, SizeChangedEventArgs e) => UpdateSettingsMask();

    private void UpdateSettingsMask()
    {
        if (!SettingsOpen || _viewModel.BackgroundMode != BackdropMode.Desktop || !DesktopBackdrop.IsAvailable)
        {
            WorkspaceContent.Clip = null;
            return;
        }

        if (SettingsSurface.ActualWidth <= 0 || WorkspaceContent.ActualWidth <= 0)
            return;
        var left = SettingsSurface.TransformToVisual(WorkspaceContent).TransformPoint(new Point(0, 0)).X;
        WorkspaceContent.Clip = new RectangleGeometry
        {
            Rect = new Rect(0, 0, Math.Clamp(left, 0, WorkspaceContent.ActualWidth), WorkspaceContent.ActualHeight)
        };
    }

    private void ApplySurfaceMaterial(bool translucent, bool useDesktop, bool dark, int transparency)
    {
        Border[] panels = [ConnectionCard, LogActionsCard, LogCard, SendCard, StatusBar];
        byte alpha = (byte)Math.Round(255 * (1 - Math.Clamp(transparency, 0, 100) / 130.0));
        var color = dark ? ColorHelper.FromArgb(alpha, 28, 31, 36) : ColorHelper.FromArgb(alpha, 255, 255, 255);
        _surfaceBrush = translucent ? new SolidColorBrush(color) : null;
        foreach (var panel in panels)
        {
            if (_surfaceBrush is null)
                panel.ClearValue(Border.BackgroundProperty);
            else
                panel.Background = _surfaceBrush;
        }

        if (useDesktop)
        {
            byte overlayAlpha = (byte)Math.Round(255 - 105 * Math.Clamp(transparency, 0, 100) / 100.0);
            SettingsSurface.Background = new SolidColorBrush(dark
                ? ColorHelper.FromArgb(overlayAlpha, 28, 31, 36)
                : ColorHelper.FromArgb(overlayAlpha, 255, 255, 255));
        }
        else
        {
            SettingsSurface.ClearValue(Border.BackgroundProperty);
        }

        foreach (var expander in new[] { AdvancedConnectionExpander, PresetExpander, ReceiveDisplayExpander, LogFileExpander, McpExpander })
            ApplyExpanderMaterial(expander);
        SettingsPanel.SetDetailMaterial(_surfaceBrush);
    }

    private void OnMaterialExpanderLoaded(object sender, RoutedEventArgs e)
        => ApplyExpanderMaterial((Expander)sender);

    private void ApplyExpanderMaterial(Expander expander)
    {
        if (_surfaceBrush is null)
            expander.ClearValue(Control.BackgroundProperty);
        else
            expander.Background = _surfaceBrush;

        if (FindExpanderHeader(expander) is { } header)
            header.SetBinding(Control.BackgroundProperty, new Binding { Source = expander, Path = new PropertyPath(nameof(Control.Background)) });
    }

    private static Control? FindExpanderHeader(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is Control { Name: "ExpanderHeader" } header)
                return header;
            if (FindExpanderHeader(child) is { } nested)
                return nested;
        }
        return null;
    }

    private async Task LoadConfiguredWallpaperAsync(string path, int revision)
    {
        var image = string.IsNullOrWhiteSpace(path) ? null : await LoadCustomWallpaperAsync(path);
        if (_closing || revision != _wallpaperRevision || _viewModel.BackgroundImagePath != path)
            return;

        _customWallpaper = image;
        _viewModel.BackgroundImageLabel = string.IsNullOrWhiteSpace(path) ? "未选择图片"
            : image is null ? "图片无法读取，请重新选择" : Path.GetFileName(path);
        ApplyBackdrop();
    }

    private static async Task<ImageSource?> LoadCustomWallpaperAsync(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            using var stream = file.AsRandomAccessStream();
            var frame = await BitmapDecoder.CreateAsync(stream);
            stream.Seek(0);

            const int maxDimension = 1920;
            var image = new BitmapImage();
            if (frame.PixelWidth >= frame.PixelHeight && frame.PixelWidth > maxDimension)
                image.DecodePixelWidth = maxDimension;
            else if (frame.PixelHeight > maxDimension)
                image.DecodePixelHeight = maxDimension;
            await image.SetSourceAsync(stream);
            return image;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            NotSupportedException or FormatException or ArgumentException or COMException)
        {
            return null;
        }
    }

    private static void SetKeepDisplayAwake(bool enabled)
        => SetThreadExecutionState(EsContinuous | (enabled ? EsDisplayRequired | EsSystemRequired : 0));

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint executionState);
}
