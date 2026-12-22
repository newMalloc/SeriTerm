using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using SeriTerm.Core.Pipeline;
using SeriTerm.Core.Text;

namespace SeriTerm.Core.Mcp;

public sealed class McpHistoryException(string reason, string message) : Exception(message)
{
    public string Reason { get; } = reason;
}

public sealed record McpMarkRequest(string Label, bool IsBookmark, string? SessionId, long? Seq);

/// <summary>只在应用会话内有效。书签以 Seq 为独占起点，批注指向 Seq 本身。</summary>
public sealed record McpLogMark(string Id, string SessionId, long Seq, DateTime Time, string Label,
    bool IsBookmark, bool Expired = false)
{
    public const int MaxMarks = 100;
    public const int MaxLabelLength = 160;
}

public sealed record McpSearchQuery(
    string Pattern, McpPatternMode Mode = McpPatternMode.Text, bool CaseSensitive = false,
    McpFrameDirection Direction = McpFrameDirection.Rx, long Since = 0, long? Until = null,
    DateTime? FromTime = null, DateTime? ToTime = null, long After = 0,
    int Limit = McpSearchQuery.DefaultPageSize, int Context = 0, int MaxChars = McpFrameQuery.DefaultMaxChars,
    string? SessionId = null, string? BookmarkId = null)
{
    public const int DefaultPageSize = 5;
    public const int MaxPageSize = 50;
    public const int MaxPageFrames = 150;
    public const int MaxPatternLength = 2048;
}

public sealed record McpSearchHit(McpFrameInfo Frame, int Occurrences,
    IReadOnlyList<McpFrameInfo> Before, IReadOnlyList<McpFrameInfo> After);

public sealed record McpIntervals(double MinMs, double AverageMs, double MaxMs);

public sealed record McpSearchResult(string SessionId, long OldestCursor, long Until, long EvictedFrames,
    bool HistoryTruncated, int ScannedFrames, int? DecodeErrors, int MatchedFrames, long Occurrences,
    DateTime? FirstTime, DateTime? LastTime, McpIntervals? Intervals,
    IReadOnlyList<McpSearchHit> Hits, bool HasMore, long? NextAfter);

/// <summary>同一次查询共用编码与严格解码器。异常字节仍按原编码的默认替代规则展示。</summary>
public sealed class McpFrameFormatter(Encoding encoding)
{
    private readonly Encoding _strict = Encoding.GetEncoding(encoding.CodePage,
        EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

    public string Decode(JournalFrame frame, out bool decodeError)
    {
        decodeError = false;
        if (frame.Direction == LineDirection.System)
            return Encoding.UTF8.GetString(frame.Payload);
        try
        {
            return _strict.GetString(frame.Payload);
        }
        catch (DecoderFallbackException)
        {
            decodeError = true;
            return encoding.GetString(frame.Payload);
        }
    }

    public McpFrameInfo Describe(JournalFrame frame, bool includeHex, bool includeText, int maxChars)
    {
        var payload = frame.Payload;
        var hexBytes = Math.Min(payload.Length, (maxChars + 1) / 3);
        var hex = includeHex ? HexCodec.Format(payload[..hexBytes]) : null;
        var hexTruncated = includeHex && hexBytes < payload.Length;
        var decodeError = false;
        var text = includeText ? Decode(frame, out decodeError) : null;
        var length = text?.Length;
        var textTruncated = text is not null && text.Length > maxChars;
        if (text is not null && textTruncated)
        {
            var end = char.IsHighSurrogate(text[maxChars - 1]) ? maxChars - 1 : maxChars;
            text = text[..end];
        }

        return new(frame.Seq, frame.Time, FrameJournal.ToProtocolText(frame.Direction), frame.Raw.Length,
            hex, text, textTruncated || hexTruncated, length, textTruncated, hexTruncated, includeText ? decodeError : null);
    }
}

/// <summary>在一次有界快照中统计完整帧。分页只限制明细，不影响统计范围。</summary>
public static class McpHistory
{
    private static readonly TimeSpan SearchBudget = TimeSpan.FromSeconds(5);

    public static McpFramePage Read(FrameJournal journal, McpFrameQuery query, Encoding encoding)
    {
        var (frames, cursor, more) = journal.Read(query.Since, query.Limit, query.Direction, out var window);
        window.ValidateSession(query.SessionId);
        if (query.BookmarkId is not null) window.ValidateBookmark(query.Since);
        if (query.SessionId is not null && query.Since > window.Latest)
            throw new McpHistoryException(McpProtocol.Reasons.InvalidCursor, "游标超出当前会话范围。");
        var formatter = new McpFrameFormatter(encoding);
        var result = frames.Select(f => formatter.Describe(f, query.IncludeHex, query.IncludeText, query.MaxChars)).ToArray();
        return new(result, cursor, window.Oldest, window.Total, window.Evicted, more,
            window.SessionId, query.Since < window.EvictedThrough, window.Latest);
    }

    public static McpSearchResult Search(FrameJournal journal, McpSearchQuery query, Encoding encoding,
        CancellationToken cancellationToken)
    {
        if (query.Pattern.Length > McpSearchQuery.MaxPatternLength)
            throw new McpArgumentException($"pattern 最多 {McpSearchQuery.MaxPatternLength} 个字符。");
        if (query.FromTime > query.ToTime || query.Since > query.Until)
            throw new McpArgumentException("时间或游标的起点不能晚于终点。");
        if (query.Limit * (2 * query.Context + 1) > McpSearchQuery.MaxPageFrames)
            throw new McpArgumentException($"含前后文每页最多 {McpSearchQuery.MaxPageFrames} 帧，请减小 limit 或 context。");
        if (!McpPatternMatcher.TryCreate(query.Pattern, query.Mode, query.CaseSensitive, out var matcher, out var error)
            || matcher is null)
            throw new McpArgumentException(error);

        var (frames, window) = journal.Snapshot();
        window.ValidateSession(query.SessionId);
        if (query.BookmarkId is not null) window.ValidateBookmark(query.Since);
        if (query.Since > window.Latest || query.After > window.Latest)
            throw new McpHistoryException(McpProtocol.Reasons.InvalidCursor, "游标超出当前会话范围，请检查 sessionId。");

        var until = Math.Min(query.Until ?? window.Latest, window.Latest);
        var formatter = new McpFrameFormatter(encoding);
        var filtered = new List<int>(frames.Length);
        var page = new List<(int Index, int Count)>();
        var started = Stopwatch.GetTimestamp();
        DateTime? first = null, last = null;
        long minTicks = long.MaxValue, maxTicks = long.MinValue;
        long occurrences = 0;
        var matched = 0;
        var errors = 0;
        var hasMore = false;

        for (var i = 0; i < frames.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Stopwatch.GetElapsedTime(started) > SearchBudget)
                throw new McpHistoryException(McpProtocol.Reasons.SearchTimeout, "搜索超时，请缩小范围。未返回部分统计。");

            var frame = frames[i];
            if (frame.Seq <= query.Since || frame.Seq > until || frame.Time < query.FromTime
                || frame.Time > query.ToTime || !FrameJournal.Matches(frame.Direction, query.Direction))
                continue;

            filtered.Add(i);
            var invalid = false;
            var text = matcher.NeedsText ? formatter.Decode(frame, out invalid) : string.Empty;
            if (invalid) errors++;
            int count;
            try
            {
                count = matcher.Count(frame.Payload, text);
            }
            catch (RegexMatchTimeoutException)
            {
                throw new McpHistoryException(McpProtocol.Reasons.SearchTimeout, $"正则匹配在帧 {frame.Seq} 超时，未返回部分统计。");
            }
            if (count == 0) continue;

            matched++;
            occurrences += count;
            first ??= frame.Time;
            if (last.HasValue)
            {
                var ticks = (frame.Time - last.Value).Ticks;
                minTicks = Math.Min(minTicks, ticks);
                maxTicks = Math.Max(maxTicks, ticks);
            }
            last = frame.Time;
            if (frame.Seq <= query.After || query.Limit == 0) continue;
            if (page.Count < query.Limit) page.Add((filtered.Count - 1, count));
            else hasMore = true;
        }

        McpFrameInfo Describe(int index) => formatter.Describe(frames[filtered[index]],
            query.Mode == McpPatternMode.Hex, true, query.MaxChars);

        var hits = new List<McpSearchHit>(page.Count);
        foreach (var (index, count) in page)
        {
            var before = Math.Min(index, query.Context);
            var after = Math.Min(filtered.Count - index - 1, query.Context);
            hits.Add(new(Describe(index), count,
                Enumerable.Range(index - before, before).Select(Describe).ToArray(),
                Enumerable.Range(index + 1, after).Select(Describe).ToArray()));
        }

        var intervals = matched < 2 ? null : new McpIntervals(
            TimeSpan.FromTicks(minTicks).TotalMilliseconds,
            (last!.Value - first!.Value).TotalMilliseconds / (matched - 1),
            TimeSpan.FromTicks(maxTicks).TotalMilliseconds);
        var truncated = query.Since < until && query.Since < window.EvictedThrough
            && (query.FromTime is null || query.FromTime <= window.LatestEvictedTime);
        return new(window.SessionId, window.Oldest, until, window.Evicted, truncated,
            filtered.Count, matcher.NeedsText ? errors : null, matched, occurrences, first, last, intervals, hits, hasMore,
            hasMore ? hits[^1].Frame.Seq : null);
    }
}
