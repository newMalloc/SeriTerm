using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Automation.Text;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using SeriTerm.App.Controls;
using SeriTerm.App.ViewModels;
using SeriTerm.Core.Documents;
using SeriTerm.Core.Framing;
using SeriTerm.Core.Pipeline;
using Windows.Foundation;

namespace SeriTerm.App.Tests;

public sealed class WinUiLogTests
{
    [Fact]
    public Task SearchFloatsAtTheTopRightWithoutResizingTheLog() => UiThread.Run(async () =>
    {
        await using var harness = new AppHarness();
        var vm = harness.Vm;
        using var host = new LogHost(vm);
        vm.Log.Append([Line(1, "first match"), Line(2, "live data")]);
        await host.Settle();
        var closedBounds = Bounds(host.Editor, host.View);

        host.View.FocusSearch();
        vm.SearchText = "match";
        await host.Settle();

        var overlay = (FrameworkElement)host.View.FindName("SearchOverlay");
        var search = Bounds(overlay, host.View);
        Assert.Equal(closedBounds, Bounds(host.Editor, host.View));
        Assert.Equal(Visibility.Visible, overlay.Visibility);
        Assert.InRange(closedBounds.Right - search.Right, 19, 28);
        Assert.InRange(search.Top - closedBounds.Top, 0, 10);
        Assert.Equal(1, vm.Log.MatchCount);
        host.View.CloseSearch();
        Assert.Equal(Visibility.Collapsed, overlay.Visibility);
    });

    [Fact]
    public Task LongLogVirtualizesAndFollowsNewRecords() => UiThread.Run(async () =>
    {
        await using var harness = new AppHarness();
        var vm = harness.Vm;
        using var host = new LogHost(vm);
        vm.Log.Append(Enumerable.Range(1, 200_000).Select(i => Line(i, $"test log {i}")).ToArray());
        await host.Settle();

        Assert.InRange(host.Editor.RealizedRecordCount, 1, 100);
        Assert.InRange(host.Editor.FirstVisibleIndex, 199_900, 199_999);
        Assert.True(vm.AutoScroll);

        vm.SearchText = "test log 160000";
        vm.SearchNextCommand.Execute(null);
        await host.Settle();
        Assert.Equal(159_999, host.Editor.FirstVisibleIndex);
        Assert.False(vm.AutoScroll);

        vm.ScrollToLatestCommand.Execute(null);
        vm.Log.Append([Line(200_001, "newest")]);
        await host.Settle();
        Assert.Equal(200_001, vm.Log.Lines[^1].Sequence);
        Assert.InRange(host.Editor.FirstVisibleIndex, host.Editor.RecordCount - 100, host.Editor.RecordCount - 1);
        Assert.True(vm.AutoScroll);
    });

    [Theory]
    [InlineData(ElementTheme.Dark)]
    [InlineData(ElementTheme.Light)]
    public Task VerticalScrollbarShowsPositionWhenLogOverflows(ElementTheme theme) => UiThread.Run(async () =>
    {
        await using var harness = new AppHarness();
        using var host = new LogHost(harness.Vm);
        host.View.RequestedTheme = theme;
        harness.Vm.Log.Append(Enumerable.Range(1, 1_000).Select(i => Line(i, $"record {i}")).ToArray());
        await host.Settle();

        var bar = Assert.IsType<ScrollBar>(FindVisual(host.Editor, "LogVerticalScrollBar", byAutomationId: true));
        var thumb = Assert.IsType<Thumb>(FindVisual(bar, "VerticalThumb"));
        Assert.True(bar.IsEnabled);
        Assert.Equal(Visibility.Visible, thumb.Visibility);
        Assert.Equal(1, thumb.Opacity);
        Assert.True(thumb.ActualHeight > 0);
        Assert.Equal(bar.Maximum, bar.Value);

        host.Editor.HandleVerticalScroll(ScrollEventType.ThumbTrack, bar.Maximum / 2);
        await host.Settle();
        Assert.InRange(bar.Value, bar.Maximum * .49, bar.Maximum * .51);
        Assert.Equal(1, thumb.Opacity);
    });

    [Fact]
    public Task DraggingTheScrollbarHoldsPositionWhileRecordsArrive() => UiThread.Run(async () =>
    {
        await using var harness = new AppHarness();
        var vm = harness.Vm;
        using var host = new LogHost(vm);
        vm.Log.Append(Enumerable.Range(1, 7_500).Select(i => Line(i, $"record {i}")).ToArray());
        await host.Settle();
        host.Editor.HandleVerticalScroll(ScrollEventType.ThumbTrack, 6_000);
        await host.Settle();
        Assert.Equal(6_000, host.Editor.FirstVisibleIndex);

        vm.Log.Append([Line(7_501, "incoming")]);
        await host.Settle();
        Assert.Equal(6_000, host.Editor.FirstVisibleIndex);

        host.Editor.HandleVerticalScroll(ScrollEventType.EndScroll, 6_000);
        Assert.False(vm.AutoScroll);
        host.Editor.HandleVerticalScroll(ScrollEventType.ThumbTrack, 7_500);
        Assert.False(vm.AutoScroll);
        host.Editor.HandleVerticalScroll(ScrollEventType.EndScroll, 7_500);
        await host.Settle();
        Assert.True(vm.AutoScroll);
        Assert.InRange(host.Editor.FirstVisibleIndex, 7_400, 7_500);
    });

    [Fact]
    public Task ClearingLogResumesFollowingNewRecords() => UiThread.Run(async () =>
    {
        await using var harness = new AppHarness();
        var vm = harness.Vm;
        using var host = new LogHost(vm);
        vm.Log.Append(Enumerable.Range(1, 1_000).Select(i => Line(i, $"record {i}")).ToArray());
        await host.Settle();
        host.Editor.HandleVerticalScroll(ScrollEventType.ThumbTrack, 100);
        host.Editor.HandleVerticalScroll(ScrollEventType.EndScroll, 100);
        vm.PendingNewLines = 49;
        Assert.False(vm.AutoScroll);

        vm.ClearLogCommand.Execute(null);
        Assert.True(vm.AutoScroll);
        Assert.Equal(0, vm.PendingNewLines);
        Assert.Equal(Visibility.Collapsed, ((FrameworkElement)host.View.FindName("NewDataBar")).Visibility);

        vm.Log.Append(Enumerable.Range(1, 1_000).Select(i => Line(i, $"new record {i}")).ToArray());
        await host.Settle();
        Assert.InRange(host.Editor.FirstVisibleIndex, host.Editor.RecordCount - 100, host.Editor.RecordCount - 1);
        Assert.True(vm.AutoScroll);
    });

    [Fact]
    public Task SelectionAndViewportSurviveIncrementalEviction() => UiThread.Run(async () =>
    {
        await using var harness = new AppHarness();
        var vm = harness.Vm;
        vm.ShowTimestamp = false;
        vm.Log.MaxLines = 4;
        using var host = new LogHost(vm);
        vm.Log.Append([
            Line(1, "alpha"),
            new DisplayLine(2, DateTime.Now, LineDirection.Tx, [0x62], "beta\ngamma"),
            Line(3, "delta"),
            Line(4, "epsilon"),
        ]);

        host.Editor.SelectRange(new(0, 6), new(1, 9));
        Assert.Equal("ha\r\nTx beta\ng", host.Editor.SelectedText);
        host.Editor.SelectRange(new(2, 4), new(3, 4));
        vm.Log.Append([Line(5, "zeta")]);
        Assert.Equal("elta\r\nRx e", host.Editor.SelectedText);
        Assert.Equal("Rx delta\r\nRx epsilon\r\nRx zeta\r\n", AllText(host.Editor));

        vm.Log.Reformat(_ => "41");
        Assert.Equal("Rx 41\r\nRx 41\r\nRx 41\r\n", AllText(host.Editor));
        vm.ShowTimestamp = true;
        Assert.StartsWith(vm.Log.Lines[0].TimeText, AllText(host.Editor));
        vm.ClearLogCommand.Execute(null);
        Assert.EndsWith("-- 显示数据已清空。\r\n", AllText(host.Editor));
        vm.Log.Clear();
        Assert.Empty(AllText(host.Editor));
    });

    [Fact]
    public Task TextAutomationExposesVisibleRangesAndSelection() => UiThread.Run(async () =>
    {
        await using var harness = new AppHarness();
        harness.Vm.ShowTimestamp = false;
        using var host = new LogHost(harness.Vm);
        harness.Vm.Log.Append([Line(1, "alpha"), Line(2, "beta marker"), Line(3, "gamma marker")]);
        await host.Settle();

        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(host.Editor);
        var provider = Assert.IsAssignableFrom<ITextProvider>(peer.GetPattern(PatternInterface.Text));
        var document = provider.DocumentRange;
        Assert.Equal("Rx alpha\r\nRx beta marker\r\nRx gamma marker\r\n", document.GetText(-1));
        var marker = Assert.IsAssignableFrom<ITextRangeProvider>(document.FindText("marker", true, false));
        marker.GetBoundingRectangles(out var rectangles);
        Assert.Equal(4, rectangles.Length);
        Assert.True(rectangles[2] > 0 && rectangles[3] > 0);

        var mouse = provider.RangeFromPoint(new Point(rectangles[0] + rectangles[2] / 2, rectangles[1] + rectangles[3] / 2));
        Assert.True(mouse.CompareEndpoints(TextPatternRangeEndpoint.Start, marker, TextPatternRangeEndpoint.Start) >= 0);
        Assert.True(mouse.CompareEndpoints(TextPatternRangeEndpoint.Start, marker, TextPatternRangeEndpoint.End) <= 0);
        marker.Select();
        Assert.Equal("marker", host.Editor.SelectedText);
        Assert.Equal("marker", Assert.Single(provider.GetSelection()).GetText(-1));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task SearchRevealsTheMatchingCharactersInALongRecord(bool wrap) => UiThread.Run(async () =>
    {
        await using var harness = new AppHarness();
        var vm = harness.Vm;
        vm.LineWrap = wrap;
        using var host = new LogHost(vm);
        vm.Log.Append([Line(1, new string('x', 6_000) + " last needle"), Line(2, "final record")]);
        await host.Settle();

        vm.SearchText = "needle";
        vm.SearchNextCommand.Execute(null);
        await host.Settle();

        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(host.Editor);
        var provider = Assert.IsAssignableFrom<ITextProvider>(peer.GetPattern(PatternInterface.Text));
        var match = Assert.IsAssignableFrom<ITextRangeProvider>(provider.DocumentRange.FindText("needle", false, false));
        match.GetBoundingRectangles(out var rectangles);
        Assert.Equal(4, rectangles.Length);
        Assert.True(rectangles[2] > 0 && rectangles[3] > 0);
    });

    [Fact]
    public Task NullBytesAreHiddenWithoutChangingRawData() => UiThread.Run(async () =>
    {
        await using var harness = new AppHarness();
        var vm = harness.Vm;
        vm.ShowTimestamp = false;
        using var host = new LogHost(vm);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.Log.ContentChanged += (_, _) =>
        {
            if (vm.Log.Lines.Count(line => line.Direction == LineDirection.Rx) >= 64)
                ready.TrySetResult();
        };
        await Task.Run(() => harness.Transport.Receive(new byte[128 * 1024]));
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(8));
        await host.Settle();

        var displayText = AllText(host.Editor);
        Assert.DoesNotContain('\u2400', displayText);
        Assert.DoesNotContain('\0', displayText);
        Assert.All(vm.Log.Lines.Where(line => line.Direction == LineDirection.Rx), line =>
        {
            Assert.All(line.Raw, value => Assert.Equal(0, value));
            Assert.Empty(line.Text);
        });
        vm.TogglePauseCommand.Execute(null);
        Assert.True(vm.IsPaused);
    });

    [Theory]
    [InlineData(FramingMode.Delimiter, false)]
    [InlineData(FramingMode.Gap, false)]
    [InlineData(FramingMode.None, true)]
    public Task BinaryBurstKeepsLogResponsiveWithSearchOpen(FramingMode framing, bool hex) => UiThread.Run(async () =>
    {
        await using var harness = new AppHarness();
        var vm = harness.Vm;
        vm.SelectedFraming = vm.FramingOptions.Single(option => option.Value == framing);
        vm.HexDisplay = hex;
        vm.LineWrap = !hex;
        vm.OpenSearchCommand.Execute(null);
        vm.SearchText = hex ? "FF" : "AA";
        using var host = new LogHost(vm);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        const int blockSize = 64 * 1024;
        const int blockCount = 16;
        var expectedBytes = blockSize * blockCount + (framing == FramingMode.Delimiter ? 2 : 0);
        var bytesDisplayed = 0;
        vm.Log.ContentChanged += (_, _) =>
        {
            bytesDisplayed = vm.Log.Lines.Where(line => line.Direction == LineDirection.Rx).Sum(line => line.ByteLength);
            if (bytesDisplayed >= expectedBytes)
                ready.TrySetResult();
        };

        var block = new byte[blockSize];
        Array.Fill(block, hex ? (byte)0xFF : (byte)'A');
        await Task.Run(() =>
        {
            for (var index = 0; index < blockCount; index++)
                harness.Transport.Receive(block);
            if (framing == FramingMode.Delimiter)
                harness.Transport.Receive("\r\n"u8.ToArray());
        });
        Assert.True(await Task.WhenAny(ready.Task, Task.Delay(TimeSpan.FromSeconds(8))) == ready.Task,
            $"Displayed {bytesDisplayed:N0} of {expectedBytes:N0} received bytes.");
        await host.Settle();

        Assert.Equal(expectedBytes, bytesDisplayed);
        Assert.All(vm.Log.Lines, line => Assert.InRange(line.Text.Length, 0, 6_200));
        Assert.InRange(host.Editor.RealizedRecordCount, 1, 100);
        Assert.True(vm.Log.MatchCount > 0);
        vm.SearchNextCommand.Execute(null);
        await host.Settle();
        Assert.False(vm.AutoScroll);
        harness.Dialogs.SavePath = Path.Combine(harness.DirectoryPath, "binary-burst.log");
        vm.TogglePauseCommand.Execute(null);
        var countBeforePause = host.Editor.RecordCount;
        harness.Transport.Receive(block);
        await vm.SaveLogCommand.ExecuteAsync(null);
        Assert.True(vm.IsPaused);
        Assert.Equal(countBeforePause, host.Editor.RecordCount);
        Assert.True(File.Exists(harness.Dialogs.SavePath));
        Assert.Empty(harness.Notifier.Errors);
    });

    private static string AllText(LogViewport editor) => editor.ReadText(default, new RowCaret(editor.RecordCount, 0));

    private static DisplayLine Line(long index, string text) => new(index, DateTime.Now, LineDirection.Rx, [0x41], text);

    private static Rect Bounds(FrameworkElement element, UIElement relativeTo) =>
        element.TransformToVisual(relativeTo).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

    private static DependencyObject? FindVisual(DependencyObject parent, string name, bool byAutomationId = false)
    {
        if (parent is FrameworkElement element && (byAutomationId
                ? Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(element) == name
                : element.Name == name))
            return parent;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            if (FindVisual(VisualTreeHelper.GetChild(parent, i), name, byAutomationId) is { } match)
                return match;
        return null;
    }

    private sealed class LogHost : IDisposable
    {
        private readonly Window _window;
        public LogView View { get; }
        public LogViewport Editor { get; }

        public LogHost(MainViewModel viewModel)
        {
            View = new LogView { DataContext = viewModel };
            Editor = (LogViewport)View.FindName("LogText");
            _window = new Window { Content = View };
            _window.AppWindow.Resize(new(920, 600));
            _window.Activate();
        }

        public async Task Settle()
        {
            // Search first realizes the hit record, then resolves its native text layout.
            for (var pass = 0; pass < 4; pass++)
            {
                View.UpdateLayout();
                await UiThread.Drain();
            }
        }

        public void Dispose()
        {
            View.DataContext = null;
            _window.Close();
        }
    }
}
