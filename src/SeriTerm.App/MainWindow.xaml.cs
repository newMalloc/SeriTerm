using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SeriTerm.App.Services;
using SeriTerm.App.ViewModels;
using SeriTerm.Core.Documents;
using SeriTerm.Core.Serial;
using Windows.ApplicationModel.DataTransfer;
using CoreVirtualKeyStates = Windows.UI.Core.CoreVirtualKeyStates;
using VirtualKey = Windows.System.VirtualKey;

namespace SeriTerm.App;

public sealed partial class MainWindow : Window
{
    private const VirtualKey CommaKey = (VirtualKey)0xBC;

    private readonly MainViewModel _viewModel;
    private readonly IThemeService _themeService;
    private readonly OverlappedPresenter _presenter;
    private readonly nint _hwnd;
    private XamlRoot? _xamlRoot;
    private TextBox? _baudRateInput;
    private bool _updatingBaudRate;
    private bool _active;
    private bool _closing;
    private readonly SemaphoreSlim _dialogGate = new(1, 1);
    private nint _detachedImeWindow;
    private nint _savedImeContext;

    public FrameworkElement RootElement => RootGrid;

    public MainWindow(MainViewModel viewModel, IThemeService themeService)
    {
        _viewModel = viewModel;
        _themeService = themeService;

        InitializeComponent();
        RootGrid.DataContext = viewModel;
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _presenter = (OverlappedPresenter)AppWindow.Presenter;
        _presenter.IsAlwaysOnTop = viewModel.Settings.WindowTopmost;
        SettingsPanel.WindowTopmost = _presenter.IsAlwaysOnTop;
        SettingsPanel.WindowTopmostChanged += OnWindowTopmostChanged;

        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "seriterm.ico");
        if (File.Exists(iconPath))
            AppWindow.SetIcon(iconPath);

        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(TitleBarDragRegion);
        }
        else
        {
            TitleBarDragRegion.Visibility = Visibility.Collapsed;
        }

        RestoreWindowPlacement();
        UpdateTitleBarInsets();
        ApplyTheme();

        _themeService.ThemeChanged += OnThemeChanged;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.Log.ContentChanged += OnLogContentChanged;

        RootGrid.ActualThemeChanged += OnActualThemeChanged;
        RootGrid.GotFocus += (_, _) => UpdateTerminalInputMethod();
        RootGrid.Loaded += OnWorkspaceLoaded;
        AppWindow.Changed += OnAppWindowChanged;
        AppWindow.Closing += OnAppWindowClosing;
        Activated += OnWindowActivated;
        Closed += OnWindowClosed;
        UpdateLogEmptyState();
        UpdateStatusIndicator();
    }

    private void OnWorkspaceLoaded(object sender, RoutedEventArgs e)
    {
        RootGrid.Loaded -= OnWorkspaceLoaded;
        _xamlRoot = RootGrid.XamlRoot;
        if (_xamlRoot is not null)
            _xamlRoot.Changed += OnXamlRootChanged;
        UpdateTitleBarInsets();
        ApplyBackdrop();
        SetKeepDisplayAwake(_viewModel.KeepDisplayAwake);
        if (!_closing)
            CompositionTarget.Rendering += OnFirstWorkspaceFrame;
    }

    private void OnFirstWorkspaceFrame(object? sender, object args)
    {
        CompositionTarget.Rendering -= OnFirstWorkspaceFrame;
        // 把串口扫描和后台服务交给首帧之后的调度周期。
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, StartWorkspaceAsync);
    }

    private async void StartWorkspaceAsync()
    {
        if (!_closing)
            await _viewModel.InitializeAsync();
    }

    private async void OnSavedLogPathClick(Microsoft.UI.Xaml.Documents.Hyperlink sender, Microsoft.UI.Xaml.Documents.HyperlinkClickEventArgs args)
        => await _viewModel.CopySavedLogPathAsync();

    private void OnWindowActivated(object sender, WindowActivatedEventArgs e)
    {
        _active = e.WindowActivationState != WindowActivationState.Deactivated;
        if (!_active && !_choosingBackgroundImage)
            CloseSettings(restoreFocus: false);
        UpdateTerminalInputMethod();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_closing)
            return;

        switch (e.PropertyName)
        {
            case nameof(MainViewModel.TerminalMode):
                UpdateTerminalInputMethod();
                break;
            case nameof(MainViewModel.BaudRateText):
                UpdateBaudRateInput();
                break;
            case nameof(MainViewModel.BackgroundMode):
            case nameof(MainViewModel.BackgroundImagePath):
            case nameof(MainViewModel.GlassBlurLevel):
            case nameof(MainViewModel.GlassTransparency):
                ApplyBackdrop();
                break;
            case nameof(MainViewModel.KeepDisplayAwake):
                SetKeepDisplayAwake(_viewModel.KeepDisplayAwake);
                break;
            case nameof(MainViewModel.State):
                UpdateStatusIndicator();
                break;
            case nameof(MainViewModel.IsPaused):
                PauseIcon.Glyph = _viewModel.IsPaused ? "\uE768" : "\uE769";
                break;
            case nameof(MainViewModel.McpFullPermission):
                UpdateStatusIndicator();
                break;
        }
    }

    private void OnThemeChanged(object? sender, ThemeMode mode)
    {
        if (!_closing)
            ApplyTheme();
    }

    private void ApplyTheme()
    {
        RootGrid.RequestedTheme = _themeService.RequestedTheme;
        UpdateTitleBarTheme();
        UpdateStatusIndicator();
        ApplyBackdrop();
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        if (_closing)
            return;
        UpdateTitleBarTheme();
        UpdateStatusIndicator();
        ApplyBackdrop();
    }

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (_closing)
            return;
        UpdateTitleBarInsets();
        UpdateMinimumWindowSize();
    }

    private void UpdateTitleBarInsets()
    {
        if (!ExtendsContentIntoTitleBar)
            return;

        double scale = RootGrid.XamlRoot?.RasterizationScale ?? GetWindowDpi() / 96.0;
        int left = AppWindow.TitleBar.LeftInset;
        int right = AppWindow.TitleBar.RightInset;
        // 最小化过渡期间系统可能返回负边距，保留上一次有效布局直到窗口恢复。
        if (!double.IsFinite(scale) || scale <= 0 || left < 0 || right < 0)
            return;
        CaptionLeftInset.Width = new GridLength(left / scale);
        CaptionRightInset.Width = new GridLength(right / scale);
    }

    private void UpdateTitleBarTheme()
    {
        if (!ExtendsContentIntoTitleBar)
            return;

        bool dark = RootGrid.ActualTheme == ElementTheme.Dark || RootGrid.RequestedTheme == ElementTheme.Dark;
        var titleBar = AppWindow.TitleBar;
        Services.TitleBarTheme.Apply(this, dark);
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        titleBar.ButtonForegroundColor = dark ? Colors.White : Colors.Black;
    }

    private void OnLogContentChanged(object? sender, LogContentChange args) => UpdateLogEmptyState();

    private void UpdateLogEmptyState()
    {
        var visibility = _viewModel.Log.Lines.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (LogEmptyState.Visibility != visibility)
            LogEmptyState.Visibility = visibility;
    }

    private void UpdateStatusIndicator()
    {
        bool dark = RootGrid.ActualTheme == ElementTheme.Dark;
        var color = _viewModel.State switch
        {
            TransportState.Open => dark ? ColorHelper.FromArgb(255, 97, 213, 154) : ColorHelper.FromArgb(255, 30, 142, 70),
            TransportState.Opening => dark ? ColorHelper.FromArgb(255, 255, 193, 92) : ColorHelper.FromArgb(255, 184, 115, 0),
            TransportState.Faulted => dark ? ColorHelper.FromArgb(255, 255, 131, 131) : ColorHelper.FromArgb(255, 198, 40, 40),
            _ => dark ? Colors.LightSlateGray : Colors.SlateGray,
        };
        TransportIndicator.Fill = new SolidColorBrush(color);
        McpPermission.FontWeight = _viewModel.McpFullPermission ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
    }

    private async void OnPortSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { SelectedItem: PortItem port } combo &&
            (combo.IsDropDownOpen || IsFocusWithin(combo)))
            await _viewModel.SwitchOpenPortAsync(port);
    }

    private void OnBaudRateLoaded(object sender, RoutedEventArgs e)
    {
        if (_baudRateInput is not null)
            _baudRateInput.TextChanged -= OnBaudRateEdited;
        BaudRateCombo.ApplyTemplate();
        _baudRateInput = FindEditableTextBox(BaudRateCombo);
        if (_baudRateInput is not null)
            _baudRateInput.TextChanged += OnBaudRateEdited;
        UpdateBaudRateInput();
    }

    private void UpdateBaudRateInput()
    {
        if (_updatingBaudRate || _baudRateInput is not { } input)
            return;

        var value = _viewModel.BaudRateText;
        _updatingBaudRate = true;
        try
        {
            BaudRateCombo.SelectedItem = _viewModel.BaudRateOptions.Contains(value) ? value : null;
            BaudRateCombo.Text = value;
            if (input.Text != value)
                input.Text = value;
        }
        finally { _updatingBaudRate = false; }
    }

    private void OnBaudRateEdited(object sender, TextChangedEventArgs e)
    {
        if (!_updatingBaudRate && sender is TextBox { FocusState: not FocusState.Unfocused } input &&
            input.Text != MainViewModel.CustomBaudRateItem)
        {
            _updatingBaudRate = true;
            try { _viewModel.BaudRateText = input.Text; }
            finally { _updatingBaudRate = false; }
        }
    }

    private void OnBaudRateSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingBaudRate || BaudRateCombo.SelectedItem is not string item)
            return;

        if (item != MainViewModel.CustomBaudRateItem)
        {
            _viewModel.BaudRateText = item;
            return;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            if (BaudRateCombo.SelectedItem is not MainViewModel.CustomBaudRateItem)
                return;
            _viewModel.BaudRateText = string.Empty;
            UpdateBaudRateInput();
            if (_baudRateInput is { } input)
            {
                input.Focus(FocusState.Programmatic);
            }
            else
            {
                BaudRateCombo.Focus(FocusState.Programmatic);
            }
        });
    }

    private void OnBaudRateTextSubmitted(ComboBox sender, ComboBoxTextSubmittedEventArgs e)
    {
        if (e.Text != MainViewModel.CustomBaudRateItem)
            _viewModel.BaudRateText = e.Text;
        e.Handled = true;
    }

    internal static TextBox? FindEditableTextBox(DependencyObject parent)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if ((child as TextBox ?? FindEditableTextBox(child)) is { } input)
                return input;
        }
        return null;
    }

    private void OnLogSearchClick(object sender, RoutedEventArgs e) => LogViewControl.FocusSearch();

    private void OnLocateLogMark(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: LogMarkItem item })
            _viewModel.LocateLogMark(item);
    }

    private void OnRemoveLogMark(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: LogMarkItem item })
            _viewModel.RemoveLogMark(item);
    }

    private void OnAboutClick(object sender, RoutedEventArgs e) => ShowAbout();

    private async void ShowAbout()
    {
        if (_dialogGate.CurrentCount == 0 || _closing || RootGrid.XamlRoot is null)
            return;

        CloseSettings();
        await ShowDialogAsync(new AboutWindow());
    }

    internal async void ShowNotice(string title, string message, bool error)
    {
        try
        {
            if (!_closing)
                await ShowDialogAsync(new NoticeDialog(title, message, error));
        }
        catch (Exception ex)
        {
            App.WriteErrorLog(ex);
            if (!_closing)
                DialogNotifier.ShowNative(this, title, message, error);
        }
    }

    // WinUI 同一窗口只能打开一个 ContentDialog，串口异步报错可能发生在其他弹窗期间。
    internal async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog)
    {
        await _dialogGate.WaitAsync();
        try
        {
            if (_closing || RootGrid.XamlRoot is null)
                return ContentDialogResult.None;
            dialog.XamlRoot = RootGrid.XamlRoot;
            dialog.RequestedTheme = RootGrid.ActualTheme;
            Grid.SetRowSpan(dialog, 3);
            RootGrid.Children.Add(dialog);
            try
            {
                return await dialog.ShowAsync(ContentDialogPlacement.InPlace);
            }
            finally
            {
                RootGrid.Children.Remove(dialog);
            }
        }
        finally
        {
            _dialogGate.Release();
            if (!_closing)
                UpdateTerminalInputMethod();
        }
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
        => e.Handled = HandleKey(e.Key, IsKeyDown(VirtualKey.Control), IsKeyDown(VirtualKey.Shift), e.KeyStatus.WasKeyDown);

    internal bool HandleKey(VirtualKey key, bool control = false, bool shift = false, bool repeated = false)
    {
        if (_closing)
            return true;
        if (_dialogGate.CurrentCount == 0)
            return false;
        if (control && !shift && key == CommaKey)
        {
            if (!repeated)
                SettingsButton.IsChecked = !SettingsOpen;
            return true;
        }

        if (SettingsOpen)
        {
            if (key == VirtualKey.Escape && !SettingsPanel.HasOpenDropDown)
            {
                CloseSettings();
                return true;
            }
            else if (key == VirtualKey.F1 && !repeated)
            {
                ShowAbout();
                return true;
            }
            return false;
        }

        if (control && key == VirtualKey.C && LogViewControl.IsLogTextFocused)
        {
            LogViewControl.CopySelection();
            return true;
        }

        if (_viewModel.TerminalMode && !IsTextInputFocused() && TryHandleTerminalKey(key, control))
            return true;

        switch (key)
        {
            case VirtualKey.Enter when control && IsFocusWithin(SendTextBox):
                Execute(_viewModel.SendCommand);
                break;
            case VirtualKey.F5:
                if (!repeated)
                    Execute(_viewModel.ToggleOpenCommand);
                break;
            case VirtualKey.F6:
                if (!repeated)
                    Execute(_viewModel.TogglePauseCommand);
                break;
            case VirtualKey.F when control:
                LogViewControl.FocusSearch();
                break;
            case VirtualKey.K when control:
                Execute(_viewModel.ClearLogCommand);
                break;
            case VirtualKey.S when control:
                Execute(_viewModel.SaveLogCommand);
                break;
            case VirtualKey.T when control && shift:
                if (!repeated)
                    SettingsPanel.WindowTopmost = !_presenter.IsAlwaysOnTop;
                break;
            case VirtualKey.Escape when _viewModel.SearchVisible:
                LogViewControl.CloseSearch();
                break;
            case VirtualKey.F1:
                if (!repeated)
                    ShowAbout();
                break;
            default:
                return false;
        }
        return true;
    }

    private static bool IsKeyDown(VirtualKey key)
        => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private static void Execute(System.Windows.Input.ICommand command)
    {
        if (command.CanExecute(null))
            command.Execute(null);
    }

    private void OnCharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        if (_closing || _dialogGate.CurrentCount == 0 || SettingsOpen || !_viewModel.TerminalMode || IsTextInputFocused())
            return;

        int character = (int)e.Character;
        if (character < 0x20 || character == 0x7F || !System.Text.Rune.IsValid(character))
            return;

        _ = _viewModel.TerminalInputAsync(char.ConvertFromUtf32(character));
        e.Handled = true;
    }

    private bool TryHandleTerminalKey(VirtualKey key, bool control)
    {
        switch (key)
        {
            case VirtualKey.Enter:
                _ = _viewModel.TerminalEnterAsync();
                return true;
            case VirtualKey.Back:
                _ = _viewModel.TerminalBackspaceAsync();
                return true;
            case VirtualKey.C when control && !LogViewControl.IsLogTextFocused:
                _ = _viewModel.TerminalControlAsync('C');
                return true;
            case VirtualKey.V when control:
                _ = PasteTerminalAsync();
                return true;
            default:
                return false;
        }
    }

    private async Task PasteTerminalAsync()
    {
        try
        {
            var content = Clipboard.GetContent();
            if (content.Contains(StandardDataFormats.Text))
                await _viewModel.TerminalPasteAsync(await content.GetTextAsync());
        }
        catch (COMException)
        {
            // The clipboard owner may be replacing the advertised text.
        }
    }

    private DependencyObject? FocusedElement
        => RootGrid.XamlRoot is { } root ? FocusManager.GetFocusedElement(root) as DependencyObject : null;

    private bool IsFocusWithin(DependencyObject element)
    {
        for (var target = FocusedElement; target is not null; target = VisualTreeHelper.GetParent(target))
        {
            if (ReferenceEquals(target, element))
                return true;
        }
        return false;
    }

    private bool IsTextInputFocused()
    {
        for (var target = FocusedElement; target is not null; target = VisualTreeHelper.GetParent(target))
        {
            if (target is TextBox or ComboBox or PasswordBox or RichEditBox)
                return true;
        }
        return false;
    }

    private void UpdateTerminalInputMethod()
    {
        nint focus = GetFocus();
        nint terminalHwnd = !_closing && _dialogGate.CurrentCount != 0 && _active && _viewModel.TerminalMode && !SettingsOpen && !IsTextInputFocused()
            ? focus != 0 && (focus == _hwnd || IsChild(_hwnd, focus)) ? focus : _hwnd
            : 0;

        if (_detachedImeWindow == terminalHwnd)
            return;
        if (_detachedImeWindow != 0)
            ImeControl.Restore(_detachedImeWindow, _savedImeContext);
        _detachedImeWindow = terminalHwnd;
        _savedImeContext = terminalHwnd == 0 ? 0 : ImeControl.Detach(terminalHwnd);
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs e)
    {
        UpdateTitleBarInsets();
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs e)
    {
        e.Cancel = true;
        RequestClose();
    }

    internal void RequestClose()
    {
        if (_closing)
            return;

        _closing = true;
        CompositionTarget.Rendering -= OnFirstWorkspaceFrame;
        CloseSettings(restoreFocus: false);
        UpdateTerminalInputMethod();
        // Defer shutdown until the native Closing callback has returned.
        DispatcherQueue.TryEnqueue(BeginShutdown);
    }

    private async void BeginShutdown()
    {
        SaveWindowPlacement();
        RootGrid.IsHitTestVisible = false;

        try
        {
            _viewModel.PersistSettings();
            await _viewModel.DisposeAsync();
        }
        finally
        {
            if (_xamlRoot is not null)
                _xamlRoot.Changed -= OnXamlRootChanged;
            AppWindow.Changed -= OnAppWindowChanged;
            AppWindow.Closing -= OnAppWindowClosing;
            SystemBackdrop = null;
            // Unload the control tree before the window dispatcher shuts down.
            RootGrid.DataContext = null;
            Content = null;
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, Close);
        }
    }

    private void OnWindowClosed(object sender, WindowEventArgs e)
    {
        _closing = true;
        CompositionTarget.Rendering -= OnFirstWorkspaceFrame;
        _themeService.ThemeChanged -= OnThemeChanged;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.Log.ContentChanged -= OnLogContentChanged;
        UpdateTerminalInputMethod();
        SetKeepDisplayAwake(false);
    }

    [DllImport("user32.dll")]
    private static extern nint GetFocus();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsChild(nint parent, nint child);
}

public sealed class WorkspaceVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
        => value is true || value is string { Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotSupportedException();
}
