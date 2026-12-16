using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using SeriTerm.App.Services;
using SeriTerm.App.ViewModels;

namespace SeriTerm.App.Controls;

public partial class SettingsFlyout : UserControl
{
    public static readonly DependencyProperty WindowTopmostProperty = DependencyProperty.Register(
        nameof(WindowTopmost), typeof(bool), typeof(SettingsFlyout), new PropertyMetadata(false, OnWindowTopmostChanged));

    public static readonly DependencyProperty IsDesktopGlassEnabledProperty = DependencyProperty.Register(
        nameof(IsDesktopGlassEnabled), typeof(bool), typeof(SettingsFlyout), new PropertyMetadata(false, OnDesktopGlassEnabledChanged));

    private MainViewModel? _viewModel;

    public SettingsFlyout()
    {
        InitializeComponent();
        Loaded += (_, _) => SetViewModel(DataContext as MainViewModel);
        Unloaded += (_, _) => SetViewModel(null);
        DataContextChanged += (_, args) =>
        {
            if (IsLoaded)
                SetViewModel(args.NewValue as MainViewModel);
        };
    }

    public bool WindowTopmost
    {
        get => (bool)GetValue(WindowTopmostProperty);
        set => SetValue(WindowTopmostProperty, value);
    }

    public bool IsDesktopGlassEnabled
    {
        get => (bool)GetValue(IsDesktopGlassEnabledProperty);
        set => SetValue(IsDesktopGlassEnabledProperty, value);
    }

    public event RoutedEventHandler? CloseRequested;
    public event RoutedEventHandler? AboutRequested;
    public event RoutedEventHandler? ChooseImageRequested;
    public event EventHandler? WindowTopmostChanged;

    internal bool HasOpenDropDown => EncodingBox.IsDropDownOpen || EndingBox.IsDropDownOpen
        || BufferBox.IsDropDownOpen || FontSizeBox.IsDropDownOpen || ThemeBox.IsDropDownOpen
        || BackgroundBox.IsDropDownOpen || FontFamilyBox.IsDropDownOpen;

    internal void SetDetailMaterial(Brush? brush)
    {
        foreach (var card in new[] { GlassSettingsRows, ImageSettings })
        {
            if (brush is null)
                card.ClearValue(Border.BackgroundProperty);
            else
                card.Background = brush;
        }
    }

    internal void Open()
    {
        PageScroll.ChangeView(null, 0, null, disableAnimation: true);
        if (!EncodingBox.Focus(FocusState.Programmatic))
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (Visibility == Visibility.Visible)
                    EncodingBox.Focus(FocusState.Programmatic);
            });
        }
    }

    private void SetViewModel(MainViewModel? viewModel)
    {
        if (_viewModel == viewModel)
            return;

        if (_viewModel is not null)
            _viewModel.PropertyChanged -= OnViewModelChanged;

        _viewModel = viewModel;
        if (viewModel is not null)
        {
            viewModel.PropertyChanged += OnViewModelChanged;
            RefreshBackgroundRows();
            GlassTransparencySlider.Value = viewModel.GlassTransparency;
            GlassBlurSlider.Value = viewModel.GlassBlurLevel;
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_viewModel is not { } viewModel)
            return;

        switch (e.PropertyName)
        {
            case nameof(MainViewModel.BackgroundMode):
                RefreshBackgroundRows();
                break;
            case nameof(MainViewModel.GlassTransparency):
                GlassTransparencySlider.Value = viewModel.GlassTransparency;
                break;
            case nameof(MainViewModel.GlassBlurLevel):
                GlassBlurSlider.Value = viewModel.GlassBlurLevel;
                break;
        }
    }

    private void RefreshBackgroundRows()
    {
        GlassSettingsRows.Visibility = _viewModel?.BackgroundMode == BackdropMode.Desktop
            ? Visibility.Visible : Visibility.Collapsed;
        ImageSettings.Visibility = _viewModel?.BackgroundMode == BackdropMode.Image
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void OnDesktopGlassEnabledChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var panel = (SettingsFlyout)sender;
        var enabled = (bool)args.NewValue;
        panel.GlassUnavailableHint.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        panel.GlassTransparencySlider.IsEnabled = enabled;
        panel.GlassBlurSlider.IsEnabled = enabled;
        panel.ResetGlassButton.IsEnabled = enabled;
    }

    private static void OnWindowTopmostChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var panel = (SettingsFlyout)sender;
        panel.TopmostSwitch.IsOn = (bool)args.NewValue;
        panel.WindowTopmostChanged?.Invoke(panel, EventArgs.Empty);
    }

    private void OnTopmostToggled(object sender, RoutedEventArgs e) => WindowTopmost = TopmostSwitch.IsOn;

    private void OnGlassTransparencyChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        var value = (int)e.NewValue;
        if (GlassTransparencyText is not null)
            GlassTransparencyText.Text = $"{value}%";
        if (_viewModel is { } viewModel)
            viewModel.GlassTransparency = value;
    }

    private void OnGlassBlurChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_viewModel is { } viewModel)
            viewModel.GlassBlurLevel = (int)e.NewValue;
    }

    private void OnImageOpacityChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (ImageOpacityText is not null)
            ImageOpacityText.Text = $"{e.NewValue:P0}";
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, e);

    private void OnAboutClick(object sender, RoutedEventArgs e) => AboutRequested?.Invoke(this, e);

    private void OnChooseImageClick(object sender, RoutedEventArgs e) => ChooseImageRequested?.Invoke(this, e);
}
