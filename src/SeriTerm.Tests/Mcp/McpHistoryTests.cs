using System.Text;
using SeriTerm.Core.Mcp;
using SeriTerm.Core.Pipeline;

namespace SeriTerm.Tests.Mcp;

public sealed class McpHistoryTests
{
    private static readonly DateTime Start = new(2026, 12, 1, 15, 47, 24, DateTimeKind.Local);

    private static DisplayLine Line(long seq, string text, LineDirection direction = LineDirection.Rx)
        => new(seq, Start.AddSeconds(seq), direction, Encoding.UTF8.GetBytes(text), text);

    private static McpSearchResult Search(FrameJournal journal, McpSearchQuery query)
        => McpHistory.Search(journal, query, Encoding.UTF8, CancellationToken.None);

    [Fact]
    public void SyntheticSessionAgreesWithIndependentPagedScan()
    {
        const int frames = 19_002, matches = 3_253;
        const string keyword = "getsleep day=";
        var end = Start.AddMinutes(55).AddSeconds(34);
        var indices = Enumerable.Range(0, matches).Select(i => i * (frames - 1) / (matches - 1)).ToHashSet();
        var journal = new FrameJournal();
        var hit = 0;
        journal.Append(Enumerable.Range(0, frames).Select(i =>
        {
            var text = !indices.Contains(i) ? "tick" : hit++ % 10 == 0 ? keyword + "1 " + keyword + "2" : keyword + "3";
            return new DisplayLine(i + 1, Start.AddMilliseconds((long)(end - Start).TotalMilliseconds * i / (frames - 1)),
                LineDirection.Rx, Encoding.UTF8.GetBytes(text), text);
        }).ToArray());

        var times = new List<DateTime>();
        var occurrences = 0;
        var scanned = 0;
        long cursor = 0;
        while (true)
        {
            var page = journal.Read(cursor, 500, McpFrameDirection.Rx);
            foreach (var frame in page.Frames)
            {
                scanned++;
                var n = Encoding.UTF8.GetString(frame.Raw).Split(keyword).Length - 1;
                if (n > 0) times.Add(frame.Time);
                occurrences += n;
            }
            if (!page.HasMore) break;
            cursor = page.Cursor;
        }
        var gaps = times.Zip(times.Skip(1), (a, b) => (b - a).TotalMilliseconds).ToArray();
        var result = Search(journal, new(keyword, FromTime: Start, ToTime: end, Limit: 0));
        Assert.Equal(frames, scanned);
        Assert.Equal(scanned, result.ScannedFrames);
        Assert.Equal(matches, times.Count);
        Assert.Equal(times.Count, result.MatchedFrames);
        Assert.Equal(3579, occurrences);
        Assert.Equal(occurrences, result.Occurrences);
        Assert.Equal(times.First(), result.FirstTime);
        Assert.Equal(times.Last(), result.LastTime);
        Assert.Equal(new McpIntervals(gaps.Min(), gaps.Average(), gaps.Max()), result.Intervals);
        Assert.Empty(result.Hits);
        Assert.False(result.HasMore);
        Assert.False(result.HistoryTruncated);
    }

    [Fact]
    public void ContextAndPaginationKeepStatsAndSnapshotBoundary()
    {
        var journal = new FrameJournal();
        journal.Append([Line(1, "ok"), Line(2, "before"), Line(3, "OK 11 ok 22"),
            Line(4, "ok 44", LineDirection.Tx), Line(5, "between"), Line(6, "ok 66"), Line(7, "after"), Line(8, "ok 88")]);
        var query = new McpSearchQuery(@"ok \d+", McpPatternMode.Regex, Since: 1,
            FromTime: Start.AddSeconds(2), ToTime: Start.AddSeconds(7), Limit: 1, Context: 1);
        var first = Search(journal, query);
        var a = Assert.Single(first.Hits);
        Assert.Equal(2, a.Occurrences);
        Assert.Equal(3, first.Occurrences);
        Assert.Equal(2, first.MatchedFrames);
        Assert.Equal(2, Assert.Single(a.Before).Seq);
        Assert.Equal(5, Assert.Single(a.After).Seq);
        Assert.Equal(3, first.NextAfter);
        Assert.True(first.HasMore);

        journal.Append([Line(9, "ok 99")]);
        var second = Search(journal, query with { After = first.NextAfter!.Value, Until = first.Until, SessionId = first.SessionId });
        var b = Assert.Single(second.Hits);
        Assert.Equal(6, b.Frame.Seq);
        Assert.Equal(5, Assert.Single(b.Before).Seq);
        Assert.Equal(7, Assert.Single(b.After).Seq);
        Assert.Equal(first.MatchedFrames, second.MatchedFrames);
        Assert.Equal(first.Intervals, second.Intervals);
        Assert.False(second.HasMore);
        Assert.Null(second.NextAfter);
        Assert.Equal(3, Search(journal, new("ok", Until: first.Until, Since: 2)).MatchedFrames);
    }

    [Fact]
    public void MatchPastPreviewLimitAndDistinguishInvalidBytesFromTruncation()
    {
        var journal = new FrameJournal();
        var text = new string('x', 15) + "😀BOOT";
        journal.Append([Line(1, text), new DisplayLine(2, Start, LineDirection.Rx, [0xFF, 0xFF], "")]);
        var result = Search(journal, new("boot", MaxChars: 16));
        var frame = Assert.Single(result.Hits).Frame;
        Assert.Equal(1, result.DecodeErrors);
        Assert.Null(result.Intervals);
        Assert.Equal(new string('x', 15), frame.Text);
        Assert.Equal(text.Length, frame.OriginalChars);
        Assert.Equal(Encoding.UTF8.GetByteCount(text), frame.Bytes);
        Assert.True(frame.TextTruncated);
        Assert.False(frame.HexTruncated);
        Assert.False(frame.DecodeError);
        Assert.True(frame.Truncated);
        var hex = Search(journal, new("FF", McpPatternMode.Hex));
        Assert.Equal(2, hex.Occurrences);
        var raw = Assert.Single(hex.Hits).Frame;
        Assert.True(raw.DecodeError);
        Assert.False(raw.Truncated);
        Assert.Equal("FF FF", raw.Hex);
        var read = McpHistory.Read(journal, new(0, 1, McpFrameDirection.All, true, false, 16), Encoding.UTF8);
        Assert.True(Assert.Single(read.Frames).HexTruncated);
        Assert.Null(read.Frames[0].DecodeError);
        Assert.Equal(journal.SessionId, read.SessionId);
    }

    [Fact]
    public void HistoryLossAndForeignSessionCannotMasqueradeAsZeroHits()
    {
        var journal = new FrameJournal(maxFrames: 2);
        journal.Append([Line(1, "old"), Line(2, "two"), Line(3, "three")]);
        var result = Search(journal, new("old"));
        Assert.True(result.HistoryTruncated);
        Assert.Equal(1, result.EvictedFrames);
        Assert.Equal(2, result.OldestCursor);
        Assert.False(Search(journal, new("two", Since: 1)).HistoryTruncated);
        Assert.False(Search(journal, new("two", FromTime: Start.AddSeconds(2))).HistoryTruncated);
        Assert.True(Search(journal, new("old", FromTime: Start.AddSeconds(1))).HistoryTruncated);
        Assert.Equal("cursor_expired", Assert.Throws<McpHistoryException>(() =>
            Search(journal, new("old", BookmarkId: "old"))).Reason);
        Assert.Equal("session_mismatch", Assert.Throws<McpHistoryException>(() =>
            Search(journal, new("two", SessionId: new FrameJournal().SessionId))).Reason);
        journal.Clear();
        Assert.True(Search(journal, new("two", Since: 1)).HistoryTruncated);
        Assert.Equal("cursor_expired", Assert.Throws<McpHistoryException>(() =>
            McpHistory.Read(journal, new(1, 10, McpFrameDirection.All, false, true, 512, BookmarkId: "old"), Encoding.UTF8)).Reason);
    }

    [Fact]
    public void RejectInvalidRangesAndBoundOutput()
    {
        var journal = new FrameJournal();
        Assert.Throws<McpArgumentException>(() => Search(journal, new("abc", Since: 4, Until: 3)));
        Assert.Throws<McpArgumentException>(() => Search(journal, new("abc", FromTime: Start, ToTime: Start.AddSeconds(-1))));
        Assert.Throws<McpArgumentException>(() => Search(journal, new("abc", Context: 20, Limit: 50)));
        Assert.Throws<McpArgumentException>(() => Search(journal, new("(", McpPatternMode.Regex)));
    }
}
