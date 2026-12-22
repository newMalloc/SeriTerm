using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SeriTerm.App.Controls;
using SeriTerm.App.ViewModels;
using SeriTerm.Core.Mcp;
using SeriTerm.Core.Pipeline;

namespace SeriTerm.App.Tests;

public sealed class McpHistoryUiTests
{
    private static async Task<JsonElement> Call(McpSessionDispatcher dispatcher, string tool, object args)
    {
        var response = await dispatcher.CallToolAsync(tool, JsonSerializer.SerializeToElement(args), CancellationToken.None);
        var text = response["content"]![0]!["text"]!.GetValue<string>();
        Assert.False(response["isError"]!.GetValue<bool>(), text);
        return JsonSerializer.Deserialize<JsonElement>(text);
    }

    [Fact]
    public Task ReadOnlyBookmarkAndAnnotationAreLocalAndScopedToApplicationSession() => UiThread.Run(async () =>
    {
        await using var h = new AppHarness();
        var dispatcher = new McpSessionDispatcher(h.Vm);
        Assert.Equal(McpPermission.ReadOnly, dispatcher.Permission);
        h.Transport.Receive("old boot"u8.ToArray());
        var bookmark = await Call(dispatcher, McpToolCatalog.AddBookmark, new { label = "烧录前" });
        var bookmarkId = bookmark.GetProperty("id").GetString();
        h.Transport.Receive("new boot boot"u8.ToArray());
        var result = await Call(dispatcher, McpToolCatalog.SearchFrames,
            new { bookmarkId, pattern = "boot", limit = 0, fromTime = DateTimeOffset.Now.AddMinutes(-1) });
        Assert.Equal(1, result.GetProperty("matchedFrames").GetInt32());
        Assert.Equal(2, result.GetProperty("occurrences").GetInt32());
        var page = await Call(dispatcher, McpToolCatalog.ReadFrames, new { bookmarkId });
        var frame = Assert.Single(page.GetProperty("frames").EnumerateArray());
        Assert.Equal("new boot boot", frame.GetProperty("text").GetString());
        var sessionId = page.GetProperty("sessionId").GetString();
        var seq = frame.GetProperty("seq").GetInt64();
        var annotation = await Call(dispatcher, McpToolCatalog.MarkFrame, new { sessionId, seq, label = "启动打印" });
        var marks = await Call(dispatcher, McpToolCatalog.ListBookmarks, new { });
        Assert.Equal(2, marks.GetArrayLength());
        Assert.Equal(2, h.Vm.LogMarks.Count);
        Assert.True(h.Vm.AutoScroll);
        await Call(dispatcher, McpToolCatalog.RemoveMark, new { id = annotation.GetProperty("id").GetString() });
        Assert.True(Assert.Single(h.Vm.LogMarks).Mark.IsBookmark);
        var status = await Call(dispatcher, McpToolCatalog.GetStatus, new { });
        Assert.Equal(sessionId, status.GetProperty("sessionId").GetString());
        Assert.Equal(seq, status.GetProperty("latestCursor").GetInt64());
        Assert.False(status.GetProperty("open").GetBoolean());
        Assert.Empty(h.Transport.Writes);

        await using var other = new AppHarness();
        other.Transport.Receive("unrelated"u8.ToArray());
        var next = new McpSessionDispatcher(other.Vm);
        var error = await next.CallToolAsync(McpToolCatalog.ReadFrames,
            JsonSerializer.SerializeToElement(new { bookmarkId }), CancellationToken.None);
        Assert.True(error["isError"]!.GetValue<bool>());
        Assert.Contains("session_mismatch", error.ToString());
        var mismatch = await next.CallToolAsync(McpToolCatalog.MarkFrame,
            JsonSerializer.SerializeToElement(new { sessionId, seq }), CancellationToken.None);
        Assert.Contains("session_mismatch", mismatch.ToString());
        Assert.Empty(other.Vm.LogMarks);
    });

    [Fact]
    public Task EvictedBookmarkReportsGapAndNeverReplaysPartialData() => UiThread.Run(async () =>
    {
        await using var h = new AppHarness();
        var dispatcher = new McpSessionDispatcher(h.Vm);
        var mark = await Call(dispatcher, McpToolCatalog.AddBookmark, new { label = "测试开始" });
        var bookmarkId = mark.GetProperty("id").GetString();
        byte[] tick = [0x41];
        for (var i = 0; i <= FrameJournal.DefaultMaxFrames; i++) h.Transport.Receive(tick);
        Assert.True(Assert.Single(await h.Vm.ListMarksAsync(CancellationToken.None)).Expired);
        var error = await dispatcher.CallToolAsync(McpToolCatalog.SearchFrames,
            JsonSerializer.SerializeToElement(new { bookmarkId, pattern = "A" }), CancellationToken.None);
        Assert.True(error["isError"]!.GetValue<bool>());
        Assert.Contains("cursor_expired", error.ToString());
        Assert.Empty(h.Transport.Writes);
    });

    [Fact]
    public Task UserControlsJumpAndClearsHighlightWithoutEditingLog() => UiThread.Run(async () =>
    {
        await using var h = new AppHarness();
        var vm = h.Vm;
        var window = new MainWindow(vm, h.Theme);
        try
        {
            window.Activate();
            await UiThread.Drain();
            var card = LayoutTests.Find<Border>(window, "LogMarksCard");
            Assert.Equal(Visibility.Collapsed, card.Visibility);
            var view = LayoutTests.Find<LogView>(window, "LogViewControl");
            var editor = (LogViewport)view.FindName("LogText");
            h.Transport.Receive("module boot"u8.ToArray());
            for (var i = 0; i < 150; i++) h.Transport.Receive("tick"u8.ToArray());
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (vm.Log.Lines.Count(l => l.Direction == LineDirection.Rx) < 151 && DateTime.UtcNow < deadline)
                await Task.Delay(10);
            await Settle(window);
            var result = await vm.SearchFramesAsync(new("boot"), CancellationToken.None);
            var target = Assert.Single(result.Hits).Frame;
            var original = vm.Log.Lines.Single(l => l.Sequence == target.Seq);
            var previous = editor.FirstVisibleIndex;
            Assert.True(previous > 0);
            var mark = await vm.AddMarkAsync(new("模组重启", false, result.SessionId, target.Seq), CancellationToken.None);
            await Settle(window);
            Assert.True(vm.AutoScroll);
            Assert.Equal(previous, editor.FirstVisibleIndex);
            Assert.Equal(Visibility.Visible, card.Visibility);
            var buttons = Descendants<Button>(card).Where(b => b.Tag is LogMarkItem).ToArray();
            Assert.Equal(2, buttons.Length);
            Assert.Contains(Descendants<TextBlock>(card), b => b.Text == mark.Label);
            Invoke(buttons[0]);
            await Settle(window);
            Assert.False(vm.AutoScroll);
            var row = Assert.Single(Descendants<TextBlock>(editor), b => b.Text.EndsWith("module boot"));
            Assert.Contains(row.TextHighlighters, highlight => highlight.Background == editor.MarkBrush);
            Invoke(buttons[1]);
            await Settle(window);
            Assert.Equal(Visibility.Collapsed, card.Visibility);
            Assert.DoesNotContain(row.TextHighlighters, highlight => highlight.Background == editor.MarkBrush);
            Assert.Equal("module boot", original.Text);
            Assert.Equal("module boot"u8.ToArray(), original.Raw);
            Assert.Empty(h.Transport.Writes);
        }
        finally
        {
            await LayoutTests.CloseWindowAsync(window);
        }
    });

    [Fact]
    public Task PausedFrameDoesNotJumpToAnotherLine() => UiThread.Run(async () =>
    {
        await using var h = new AppHarness();
        h.Vm.TogglePauseCommand.Execute(null);
        h.Transport.Receive("pending boot"u8.ToArray());
        var result = await h.Vm.SearchFramesAsync(new("boot"), CancellationToken.None);
        var seq = Assert.Single(result.Hits).Frame.Seq;
        await h.Vm.AddMarkAsync(new("待显示", false, result.SessionId, seq), CancellationToken.None);
        DisplayLine? located = null;
        h.Vm.ScrollToLineRequested += (_, line) => located = line;
        h.Vm.LocateLogMark(Assert.Single(h.Vm.LogMarks));
        Assert.Null(located);
        Assert.Contains("暂停", h.Vm.StatusDetail);
        Assert.True(h.Vm.IsPaused);
    });

    private static void Invoke(Button button)
        => ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();

    private static async Task Settle(MainWindow window)
    {
        for (var i = 0; i < 4; i++)
        {
            window.RootElement.UpdateLayout();
            await UiThread.Drain();
        }
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T item) yield return item;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
}
