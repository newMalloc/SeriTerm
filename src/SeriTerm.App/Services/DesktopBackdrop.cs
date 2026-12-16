using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace SeriTerm.App.Services;

/// <summary>绑定窗口主题及透明度设置的桌面亚克力材质。</summary>
internal sealed class DesktopBackdrop : SystemBackdrop
{
    private DesktopAcrylicController? _controller;
    private bool _dark;
    private int _density;
    private int _transparency;

    public static bool IsAvailable => DesktopAcrylicController.IsSupported();
    internal SystemBackdropState? MaterialState => _controller?.State;

    public void Update(bool dark, int density, int transparency)
    {
        _dark = dark;
        _density = Math.Clamp(density, 0, AppSettings.StrongGlassBlur);
        _transparency = Math.Clamp(transparency, 0, 100);
        ApplyAppearance();
    }

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(target, xamlRoot);
        _controller = new DesktopAcrylicController();
        _controller.SetSystemBackdropConfiguration(GetDefaultSystemBackdropConfiguration(target, xamlRoot));
        _controller.AddSystemBackdropTarget(target);
        ApplyAppearance();
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        _controller?.Dispose();
        _controller = null;
        base.OnTargetDisconnected(target);
    }

    private void ApplyAppearance()
    {
        if (_controller is null)
            return;

        var tint = _dark ? ColorHelper.FromArgb(255, 22, 24, 28) : ColorHelper.FromArgb(255, 250, 249, 247);
        var tintDensity = 1f - _transparency / 100f;
        _controller.Kind = _density == AppSettings.StrongGlassBlur ? DesktopAcrylicKind.Base : DesktopAcrylicKind.Thin;
        _controller.TintColor = tint;
        _controller.FallbackColor = tint;
        _controller.TintOpacity = (_density switch { 0 => 0.12f, 1 => 0.30f, _ => 0.50f }) * tintDensity;
        _controller.LuminosityOpacity = 0.65f + 0.25f * tintDensity;
    }
}
