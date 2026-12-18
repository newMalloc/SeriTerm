using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Windowing;
using SeriTerm.App.Controls;
using SeriTerm.App.Services;
using SeriTerm.App.ViewModels;
using SeriTerm.Core.Framing;
using SeriTerm.Core.Send;
using SeriTerm.Core.Serial;
using Windows.Foundation;
using Windows.Graphics;
using Windows.System;

namespace SeriTerm.App.Tests;

public sealed class LayoutTests
{
    [Theory]
    [InlineData(ElementTheme.Dark)]
    [InlineData(ElementTheme.Light)]
    public Task SerialErrorUsesWorkspaceThemeAndKeepsDetailsSelectable(ElementTheme theme) => UiThread.Run(async () =>
    {
        await using var harness = new AppHarness();
        var window = new MainWindow(harness.Vm, harness.Theme);
        try
        {
            window.Activate();
            window.RootElement.RequestedTheme = theme;
            await UiThread.Drain();
            var notice = new NoticeDialog("打开 COM1 失败",
                "驱动可能不支持当前波特率 1000000。可先改为 115200 重试。如果仍无法连接，请检查 USB 连接和串口驱动。\n\n详细信息：IOException: 参数错误。", true);
            var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            notice.Opened += (_, _) => opened.SetResult();
            var showing = window.ShowDialogAsync(notice);
            await opened.Task.WaitAsync(TimeSpan.FromSeconds(4));
            Assert.Equal(theme, notice.ActualTheme);
            Assert.False(window.HandleKey(VirtualKey.F6));
            Assert.False(harness.Vm.IsPaused);
            var details = Assert.IsType<Expander>(notice.FindName("Details"));
            Assert.False(details.IsExpanded);
            Assert.DoesNotContain("IOException", Assert.IsType<TextBlock>(notice.FindName("Summary")).Text);
            details.IsExpanded = true;
            var diagnostic = Assert.IsType<TextBlock>(details.Content);
            Assert.True(diagnostic.IsTextSelectionEnabled);
            Assert.Contains("IOException", diagnostic.Text);
            notice.Hide();
            await showing;
        }
        finally
        {
            await CloseWindowAsync(window);
        }
    });

    [Fact]
    public Task SendInputCentersSingleLineAndKeepsMultilineScrollable() => UiThread.Run(async () =>
    {
        await using var harness = new AppHarness();
        var window = new MainWindow(harness.Vm, harness.Theme);
        try
        {
            window.Activate();
            await UiThread.Drain();
            var send = Find<TextBox>(window, "SendTextBox");
            send.Text = "one line";
            window.RootElement.UpdateLayout();
            await UiThread.Drain();
            var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
            await bitmap.RenderAsync(send);
            var buffer = await bitmap.GetPixelsAsync();
            using var reader = Windows.Storage.Streams.DataReader.FromBuffer(buffer);
            var pixels = new byte[buffer.Length];
            reader.ReadBytes(pixels);
            var top = bitmap.PixelHeight;
            var bottom = -1;
            for (var y = 2; y < bitmap.PixelHeight - 2; y++)
            for (var x = 2; x < bitmap.PixelWidth / 2; x++)
            {
                var offset = (y * bitmap.PixelWidth + x) * 4;
                if (pixels[offset] < 150 || pixels[offset + 1] < 150 || pixels[offset + 2] < 150) continue;
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y);
            }
            Assert.True(bottom >= top, "未找到渲染后的文字。");
            Assert.InRange(Math.Abs((top + bottom + 1) / 2.0 - bitmap.PixelHeight / 2.0), 0, bitmap.PixelHeight * 0.08);

            send.Text = string.Join("\n", Enumerable.Range(1, 12).Select(i => $"line {i}"));
            window.RootElement.UpdateLayout();
            await UiThread.Drain();
            var scroll = Assert.IsType<ScrollViewer>(FindTemplateChild(send, "ContentElement"));
            Assert.True(send.AcceptsReturn);
            Assert.True(scroll.ScrollableHeight > 0);
        }
        finally
        {
            await CloseWindowAsync(window);
        }
    });

    [Theory]
    [InlineData(ElementTheme.Dark)]
    [InlineData(ElementTheme.Light)]
    public Task SendInputsUseUniformBorders(ElementTheme theme) => UiThread.Run(async () =>
    {
        await using var harness = new AppHarness();
        var window = new MainWindow(harness.Vm, harness.Theme);
        try
        {
            window.Activate();
            window.RootElement.RequestedTheme = theme;
            await UiThread.Drain();
            var send = Find<TextBox>(window, "SendTextBox");
            var interval = Find<TextBox>(window, "TimedIntervalBox");
            Find<Button>(window, "SendButton").Focus(FocusState.Programmatic);
            await UiThread.Drain();

            foreach (var input in new[] { send, interval })
            {
                var border = Assert.IsType<Border>(FindTemplateChild(input, "BorderElement"));
                Assert.IsType<SolidColorBrush>(border.BorderBrush);
                Assert.Equal(new Thickness(1), border.BorderThickness);
                Assert.True(input.Focus(FocusState.Programmatic));
                await UiThread.Drain();
                Assert.IsType<SolidColorBrush>(border.BorderBrush);
                Assert.Equal(new Thickness(1), border.BorderThickness);
            }
        }
        finally
        {
            await CloseWindowAsync(window);
        }
    });

    private static DependencyObject? FindTemplateChild(DependencyObject parent, string name)
    {
        if (parent is FrameworkElement element && element.Name == name) return parent;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            if (FindTemplateChild(VisualTreeHelper.GetChild(parent, i), name) is { } child) return child;
        return null;
    }

    [Theory]
    [InlineData(BackdropMode.Solid)]
    [InlineData(BackdropMode.Desktop)]
    public Task MinimizedWindowCanBeRestored(BackdropMode backdrop) => UiThread.Run(async () =>
    {
        await using var harness = new AppHarness();
        harness.Vm.BackgroundMode = backdrop;
        var window = new MainWindow(harness.Vm, harness.Theme);
        try
        {
            window.Activate();
            await UiThread.Drain();
            await harness.Connect();
            var presenter = (OverlappedPresenter)window.AppWindow.Presenter;
            var inset = Find<ColumnDefinition>(window, "CaptionRightInset");
            var originalInset = inset.Width;
            var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            harness.Vm.Log.ContentChanged += (_, _) =>
            {
                if (harness.Vm.Log.Lines.Any(line => line.Text.Contains("minimized record")))
                    received.TrySetResult();
            };
            presenter.Minimize();
            harness.Transport.Receive("minimized record"u8.ToArray());
            await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(OverlappedPresenterState.Minimized, presenter.State);
            Assert.Equal(originalInset, inset.Width);
            presenter.Restore();
            await UiThread.Drain();
            Assert.Equal(OverlappedPresenterState.Restored, presenter.State);
            Assert.True(inset.Width.Value >= 0);
        }
        finally
        {
            await CloseWindowAsync(window);
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task CopyShortcutIsRoutedToTheFocusedLog(bool terminalMode) => UiThread.Run(async () =>
    {
        await using var harness = new AppHarness();
        var window = new MainWindow(harness.Vm, harness.Theme);
        try
        {
            window.Activate();
            await UiThread.Drain();
            harness.Vm.TerminalMode = terminalMode;
            var log = Find<LogView>(window, "LogViewControl");
            var editor = (LogViewport)log.FindName("LogText");
            Assert.True(editor.Focus(FocusState.Programmatic));
            await UiThread.Drain();
            Assert.True(log.IsLogTextFocused);
            Assert.True(window.HandleKey(VirtualKey.C, control: true));

            var send = Find<TextBox>(window, "SendTextBox");
            Assert.True(send.Focus(FocusState.Programmatic));
            await UiThread.Drain();
            Assert.False(window.HandleKey(VirtualKey.C, control: true));
        }
        finally
        {
            await CloseWindowAsync(window);
        }
    });

    [Fact]
    public Task F6TogglesPauseAndResume() => UiThread.Run(async () =>
    {
        await using var harness = new AppHarness();
        var window = new MainWindow(harness.Vm, harness.Theme);
        try
        {
            window.Activate();
            await UiThread.Drain();
            var pause = Find<Button>(window, "LogPauseButton");
            var icon = Assert.IsType<FontIcon>(pause.Content);
            var pauseGlyph = icon.Glyph;

            Assert.True(window.HandleKey(VirtualKey.F6));
            Assert.True(harness.Vm.IsPaused);
            Assert.Equal("继续显示", AutomationProperties.GetName(pause));
            Assert.NotEqual(pauseGlyph, icon.Glyph);

            Assert.True(window.HandleKey(VirtualKey.F6, repeated: true));
            Assert.True(harness.Vm.IsPaused);
            Assert.True(window.HandleKey(VirtualKey.F6));
            Assert.False(harness.Vm.IsPaused);
            Assert.Equal("暂停显示", AutomationProperties.GetName(pause));
            Assert.Equal(pauseGlyph, icon.Glyph);
        }
        finally
        {
            await CloseWindowAsync(window);
        }
    });

    [Theory]
    [InlineData("115200")]
    [InlineData("250001")]
    public Task BaudRateEditorShowsSavedAndCustomValues(string saved) => UiThread.Run(async () =>
    {
        await using var harness = new AppHarness();
        harness.Vm.BaudRateText = saved;
        var window = new MainWindow(harness.Vm, harness.Theme);
        try
        {
            window.Activate();
            await UiThread.Drain();
            var combo = Find<ComboBox>(window, "BaudRateCombo");
            var input = Assert.IsType<TextBox>(MainWindow.FindEditableTextBox(combo));
            Assert.Equal(saved, input.Text);
            Assert.Equal(saved, harness.Vm.BaudRateText);

            combo.SelectedItem = MainViewModel.CustomBaudRateItem;
            await UiThread.Drain();
            Assert.Empty(input.Text);
            Assert.Empty(harness.Vm.BaudRateText);

            harness.Vm.BaudRateText = "460800";
            Assert.Equal("460800", input.Text);
        }
        finally
        {
            await CloseWindowAsync(window);
        }
    });

    [Fact]
    public Task SelectingAnotherOpenPortSwitchesTheConnection() => UiThread.Run(async () =>
    {
        await using var harness = new AppHarness();
        await harness.Connect();
        var port = new PortItem("COM_OTHER", "COM_OTHER");
        harness.Vm.Ports.Add(port);
        harness.Vm.SelectedPort = port;

        Assert.True(harness.Vm.CanSelectPort);
        await harness.Vm.SwitchOpenPortAsync(port);
        await UiThread.Drain();

        Assert.Equal("COM_OTHER", harness.Transport.CurrentSettings?.PortName);
        Assert.Equal(TransportState.Open, harness.Transport.State);
        Assert.Empty(harness.Notifier.Errors);
    });

    [Fact]
    public Task WindowClosesOnceWhenCleanupFinishesSynchronously() => UiThread.Run(async () =>
    {
        await using var harness = new AppHarness();
        var window = new MainWindow(harness.Vm, harness.Theme);
        var closedCount = 0;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) =>
        {
            closedCount++;
            closed.TrySetResult();
        };

        window.RequestClose();
        window.RequestClose();
        Assert.Equal(0, closedCount);
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, closedCount);
    });

    [Theory]
    [InlineData(1280, 800, ThemeMode.Dark)]
    [InlineData(1280, 800, ThemeMode.Light)]
    [InlineData(920, 600, ThemeMode.Dark)]
    [InlineData(920, 600, ThemeMode.Light)]
    public Task MainWorkspaceFitsWithoutClippingPrimaryActions(int width, int height, ThemeMode theme) => UiThread.Run(async () =>
    {
        await using var harness = new AppHarness();
        harness.Vm.SelectedTheme = theme;
        var window = new MainWindow(harness.Vm, harness.Theme);
        try
        {
            var root = window.RootElement;
            window.AppWindow.ResizeClient(new SizeInt32(width, height));
            window.Activate();
            await UiThread.Drain();
            root.UpdateLayout();

            foreach (var name in new[]
            {
                "PortCombo", "BaudRateCombo", "ConnectionButton", "LogPauseButton", "LogCard", "SendTextBox",
                "SendHistoryBox", "TimedIntervalBox", "TimedSendButton", "SendFileButton", "TerminalModeCheck",
                "SendHexCheck", "SendButton",
            })
            {
                var element = Find<FrameworkElement>(window, name);
                AssertFits(element, root);
            }

            var send = Find<TextBox>(window, "SendTextBox");
            Assert.True(send.AcceptsReturn);
            var sendRow = Find<Grid>(window, "SendToolbar");
            var previousRight = double.NegativeInfinity;
            foreach (var name in new[] { "SendTextBox", "SendButton", "SendHistoryBox", "TimedIntervalBox",
                         "TimedSendButton", "SendFileButton", "TerminalModeCheck", "SendHexCheck" })
            {
                var bounds = Bounds(Find<FrameworkElement>(window, name), sendRow);
                Assert.True(bounds.Left >= previousRight - 1, $"{name} overlaps the previous send control: {bounds}");
                Assert.True(bounds.Top >= -1 && bounds.Bottom <= sendRow.ActualHeight + 1, $"{name} is outside the send row: {bounds}");
                previousRight = bounds.Right;
            }
            send.Text = "第一行\n第二行\n第三行\n第四行\n第五行";
            await UiThread.Drain();
            root.UpdateLayout();
            var sendBounds = Bounds(send, sendRow);
            Assert.True(sendBounds.Height > 36);
            previousRight = sendBounds.Right;
            foreach (var name in new[] { "SendButton", "SendHistoryBox", "TimedIntervalBox", "TimedSendButton",
                         "SendFileButton", "TerminalModeCheck", "SendHexCheck" })
            {
                var bounds = Bounds(Find<FrameworkElement>(window, name), sendRow);
                Assert.True(bounds.Left >= previousRight - 1, $"{name} overlaps the previous send control: {bounds}");
                Assert.InRange(Math.Abs((bounds.Top + bounds.Bottom) / 2 - (sendBounds.Top + sendBounds.Bottom) / 2), 0, 1);
                AssertFits(Find<FrameworkElement>(window, name), root);
                previousRight = bounds.Right;
            }
            var log = Find<Border>(window, "LogCard");
            Assert.True(log.ActualHeight >= Math.Min(360, root.ActualHeight - 170));
            var connection = Find<Button>(window, "ConnectionButton");
            var pause = Find<Button>(window, "LogPauseButton");
            Assert.InRange(Math.Abs(Bounds(connection, root).Top - Bounds(pause, root).Top), 0, 1);
            Assert.InRange(Math.Abs(connection.ActualHeight - pause.ActualHeight), 0, 1);
            Assert.True(pause.ActualHeight >= 32);

            var hexDisplay = Find<CheckBox>(window, "HexDisplayCheck");
            var optionsRow = Assert.IsType<StackPanel>(VisualTreeHelper.GetParent(Find<CheckBox>(window, "LogLineNumbersCheck")));
            var previousCheckRight = 0d;
            foreach (var name in new[] { "LogLineNumbersCheck", "LogTimestampCheck", "LogWrapCheck" })
            {
                var check = Find<CheckBox>(window, name);
                AssertFits(check, optionsRow);
                var bounds = Bounds(check, optionsRow);
                Assert.True(bounds.Left >= previousCheckRight - 1, $"{name} overlaps the preceding option: {bounds}");
                previousCheckRight = bounds.Right;
            }
            var checkRoot = Assert.IsType<Grid>(VisualTreeHelper.GetChild(hexDisplay, 0));
            var marker = Assert.IsType<Grid>(checkRoot.Children[0]);
            var uncheckedMarker = Assert.IsType<Border>(marker.Children[0]);
            var checkedMarker = Assert.IsType<Border>(marker.Children[1]);
            Assert.Equal(16, uncheckedMarker.ActualWidth);
            Assert.Equal(16, uncheckedMarker.ActualHeight);
            Assert.Equal(new CornerRadius(4), uncheckedMarker.CornerRadius);
            Assert.True(hexDisplay.ActualHeight >= 34);
            Assert.Equal(Visibility.Collapsed, checkedMarker.Visibility);
            var toggle = Assert.IsAssignableFrom<IToggleProvider>(
                new CheckBoxAutomationPeer(hexDisplay).GetPattern(PatternInterface.Toggle));
            toggle.Toggle();
            await UiThread.Drain();
            Assert.True(harness.Vm.HexDisplay);
            Assert.Equal(Visibility.Visible, checkedMarker.Visibility);
            toggle.Toggle();
            await UiThread.Drain();
            Assert.False(harness.Vm.HexDisplay);
            Assert.Equal(Visibility.Collapsed, checkedMarker.Visibility);

            var toolbar = Find<Grid>(window, "LogToolbar");
            var searchBounds = Bounds(Find<Button>(window, "LogSearchButton"), toolbar);
            foreach (var name in new[] { "LogSearchButton", "LogSaveButton", "LogClearButton" })
            {
                var action = Find<Button>(window, name);
                AssertFits(action, toolbar);
                var actionBounds = Bounds(action, toolbar);
                Assert.InRange(Math.Abs(searchBounds.Width - actionBounds.Width), 0, 1);
                Assert.InRange(Math.Abs(searchBounds.Height - actionBounds.Height), 0, 1);
            }

            var framing = Find<ComboBox>(window, "FramingCombo");
            var initialWidth = framing.ActualWidth;
            foreach (var (mode, fieldName) in new[] { (FramingMode.Gap, "FrameGapInput"), (FramingMode.Delimiter, "FrameDelimiterInput") })
            {
                harness.Vm.SelectedFraming = harness.Vm.FramingOptions.Single(option => option.Value == mode);
                root.UpdateLayout();
                var field = Find<TextBox>(window, fieldName);
                Assert.Equal(Visibility.Visible, field.Visibility);
                Assert.Equal(initialWidth, framing.ActualWidth);
            }

            var logBounds = Bounds(log, root);
            var overlay = Find<Grid>(window, "SettingsOverlay");
            var gear = Find<ToggleButton>(window, "SettingsButton");
            Assert.Equal(Visibility.Collapsed, overlay.Visibility);
            gear.IsChecked = true;
            root.UpdateLayout();
            Assert.Equal(Visibility.Visible, overlay.Visibility);
            Assert.Equal(logBounds, Bounds(log, root));
            var settings = Find<SettingsFlyout>(window, "SettingsPanel");
            AssertFits(settings, root);
            Assert.InRange(settings.ActualWidth, 340, 380);
            var encoding = Bounds(Assert.IsType<ComboBox>(settings.FindName("EncodingBox")), settings);
            foreach (var name in new[] { "EndingBox", "BufferBox", "FontSizeBox" })
            {
                var field = Assert.IsType<ComboBox>(settings.FindName(name));
                AssertFits(field, settings);
                var fieldBounds = Bounds(field, settings);
                Assert.InRange(Math.Abs(encoding.Left - fieldBounds.Left), 0, 1);
                Assert.InRange(Math.Abs(encoding.Right - fieldBounds.Right), 0, 1);
                Assert.InRange(Math.Abs(encoding.Height - fieldBounds.Height), 0, 1);
            }
            gear.IsChecked = false;

            var sidebar = Find<ScrollViewer>(window, "SidebarScrollViewer");
            var sidebarWidth = sidebar.ActualWidth;
            Find<Expander>(window, "AdvancedConnectionExpander").IsExpanded = true;
            root.UpdateLayout();
            Assert.True(sidebar.ScrollableHeight > 0 || sidebar.ActualHeight > 730);
            Assert.Equal(sidebarWidth, sidebar.ActualWidth);
        }
        finally
        {
            await CloseWindowAsync(window);
        }
    });

    [Fact]
    public Task SettingsApplyToTheWorkspaceAndKeepKeysOutOfTheSerialTerminal() => UiThread.Run(async () =>
    {
        await using var harness = new AppHarness();
        await harness.Connect();
        var window = new MainWindow(harness.Vm, harness.Theme);
        try
        {
            window.Activate();
            await UiThread.Drain();
            var gear = Find<ToggleButton>(window, "SettingsButton");
            var settings = Find<SettingsFlyout>(window, "SettingsPanel");
            harness.Vm.TerminalMode = true;
            gear.IsChecked = true;
            window.RootElement.UpdateLayout();
            await UiThread.Drain();

            var encoding = (ComboBox)settings.FindName("EncodingBox");
            Assert.True(gear.IsChecked);
            Assert.Equal(harness.Vm.EncodingOptions.Count, encoding.Items.Count);
            var encodingName = harness.Vm.EncodingOptions.First(name => name != "UTF-8");
            var encodingIndex = harness.Vm.EncodingOptions.ToList().IndexOf(encodingName);
            encoding.SelectedIndex = encodingIndex;
            Assert.Equal(encodingIndex, encoding.SelectedIndex);
            var ending = (ComboBox)settings.FindName("EndingBox");
            ending.SelectedIndex = harness.Vm.LineEndingOptions.ToList().FindIndex(option => option.Value == LineEnding.Lf);
            var buffer = (ComboBox)settings.FindName("BufferBox");
            buffer.SelectedIndex = harness.Vm.LogBufferOptions.ToList().FindIndex(option => option.Value == 16);
            await UiThread.Drain();

            Assert.Equal(encodingName, harness.Vm.SelectedEncodingName);
            Assert.Equal(LineEnding.Lf, harness.Vm.SelectedLineEnding!.Value);
            Assert.Equal(16L * 1024 * 1024, harness.Vm.Log.MaxBytes);
            window.HandleKey(VirtualKey.Enter);
            await UiThread.Drain();
            Assert.Empty(harness.Transport.Writes);

            var theme = (ComboBox)settings.FindName("ThemeBox");
            Assert.Equal(ThemeMode.Dark, Assert.IsType<Choice<ThemeMode>>(theme.SelectedItem).Value);
            var background = (ComboBox)settings.FindName("BackgroundBox");
            Assert.Equal(BackdropMode.Solid, Assert.IsType<Choice<BackdropMode>>(background.SelectedItem).Value);
            theme.SelectedIndex = harness.Vm.ThemeOptions.ToList().FindIndex(option => option.Value == ThemeMode.Light);
            Assert.Equal(ThemeMode.Light, harness.Theme.Current);
            Assert.Equal(ElementTheme.Light, window.RootElement.RequestedTheme);

            var log = Find<LogView>(window, "LogViewControl");
            var editor = (LogViewport)log.FindName("LogText");
            var lineNumbers = Find<CheckBox>(window, "LogLineNumbersCheck");
            var timestamp = Find<CheckBox>(window, "LogTimestampCheck");
            var wrap = Find<CheckBox>(window, "LogWrapCheck");
            lineNumbers.IsChecked = true;
            timestamp.IsChecked = false;
            wrap.IsChecked = false;
            await UiThread.Drain();
            Assert.True(harness.Vm.ShowLogLineNumbers);
            Assert.False(harness.Vm.ShowTimestamp);
            Assert.False(harness.Vm.LineWrap);
            Assert.True(editor.ShowsLineNumbers);
            Assert.False(editor.Wraps);
            Assert.True(window.HandleKey(VirtualKey.Escape));
            Assert.False(gear.IsChecked);
            Assert.Equal(16, harness.Vm.Settings.LogBufferMiB);
        }
        finally
        {
            await CloseWindowAsync(window);
        }
    });

    internal static T Find<T>(MainWindow window, string name) where T : class
        => Assert.IsAssignableFrom<T>(window.RootElement.FindName(name));

    internal static async Task CloseWindowAsync(MainWindow window)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.TrySetResult();
        window.RequestClose();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static Rect Bounds(FrameworkElement element, FrameworkElement relativeTo)
        => element.TransformToVisual(relativeTo).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

    private static void AssertFits(FrameworkElement element, FrameworkElement parent)
    {
        var bounds = Bounds(element, parent);
        Assert.True(bounds.Width > 20 && bounds.Height > 10, $"{element.Name} has no usable size: {bounds}");
        Assert.True(bounds.Left >= -1 && bounds.Right <= parent.ActualWidth + 1 && bounds.Top >= -1
            && bounds.Bottom <= parent.ActualHeight + 1, $"{element.Name} clipped: {bounds}");
    }
}
