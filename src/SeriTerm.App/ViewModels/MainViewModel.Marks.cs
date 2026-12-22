using System.Collections.ObjectModel;
using SeriTerm.Core.Mcp;

namespace SeriTerm.App.ViewModels;

public sealed record LogMarkItem(McpLogMark Mark)
{
    // 空缓冲上的书签位于第一帧之前，第一帧到达后即可定位。
    public long TargetSequence => Mark.Seq == 0 ? 1 : Mark.Seq;
    public string Caption => $"{(Mark.IsBookmark ? "书签" : "批注")} · {Mark.Time:HH:mm:ss.fff} · #{Mark.Seq}";
}

public partial class MainViewModel
{
    // 与显示行分开保存。标记不持有原始帧，也不写入收发管线或日志文件。
    public ObservableCollection<LogMarkItem> LogMarks { get; } = [];
    public bool HasLogMarks => LogMarks.Count > 0;

    public Task<McpLogMark> AddMarkAsync(McpMarkRequest request, CancellationToken cancellationToken)
        => OnUiAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var window = _mcpJournal.Window;
            window.ValidateSession(request.SessionId);
            if (LogMarks.Count >= McpLogMark.MaxMarks)
                throw new McpArgumentException($"最多保留 {McpLogMark.MaxMarks} 条标记，请先移除不需要的标记。");

            var seq = request.Seq ?? window.Latest;
            var time = DateTime.Now;
            if (request.Seq.HasValue)
            {
                if (seq > window.Latest)
                    throw new McpHistoryException(McpProtocol.Reasons.InvalidCursor, "序号超出当前会话范围。");
                if (seq == 0 && request.IsBookmark)
                    window.ValidateBookmark(seq);
                else
                    time = _mcpJournal.Find(seq)?.Time
                        ?? throw new McpHistoryException(McpProtocol.Reasons.CursorExpired, "目标帧已被淘汰或不存在，无法标记。");
            }
            var mark = new McpLogMark($"{window.SessionId}/{Guid.NewGuid():N}", window.SessionId, seq,
                time, request.Label, request.IsBookmark);
            LogMarks.Insert(0, new(mark));
            OnPropertyChanged(nameof(HasLogMarks));
            return mark;
        });

    public Task<IReadOnlyList<McpLogMark>> ListMarksAsync(CancellationToken cancellationToken)
        => OnUiAsync<IReadOnlyList<McpLogMark>>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var through = _mcpJournal.Window.EvictedThrough;
            return LogMarks.Select(item => item.Mark with
            {
                Expired = item.Mark.IsBookmark ? item.Mark.Seq < through : item.Mark.Seq <= through,
            }).ToArray();
        });

    private LogMarkItem FindMark(string id)
    {
        _mcpJournal.Window.ValidateSession(id.Split('/', 2)[0]);
        return LogMarks.FirstOrDefault(item => item.Mark.Id == id)
            ?? throw new McpHistoryException(McpProtocol.Reasons.NotFound, "标记不存在或已被移除。");
    }

    private Task<long> ResolveBookmarkAsync(string id, long since) => OnUiAsync(() =>
    {
        var mark = FindMark(id).Mark;
        if (!mark.IsBookmark)
            throw new McpArgumentException("bookmarkId 必须指向书签，不能使用批注。");
        _mcpJournal.Window.ValidateBookmark(mark.Seq);
        return Math.Max(since, mark.Seq);
    });

    public Task<McpLogMark> RemoveMarkAsync(string id, CancellationToken cancellationToken)
        => OnUiAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = FindMark(id);
            RemoveLogMark(item);
            return item.Mark;
        });

    internal void RemoveLogMark(LogMarkItem item)
    {
        if (LogMarks.Remove(item))
            OnPropertyChanged(nameof(HasLogMarks));
    }

    /// <summary>仅响应用户点击。暂停或淘汰造成界面上没有目标行时，不用相近行代替。</summary>
    internal void LocateLogMark(LogMarkItem item)
    {
        var line = Log.Lines.FirstOrDefault(row => row.Sequence == item.TargetSequence);
        if (line is null)
        {
            StatusDetail = IsPaused ? "显示已暂停，恢复显示后再定位。" : "目标帧尚未显示、已被清空或已从显示缓冲淘汰。";
            return;
        }
        MoveToMatch(line);
    }
}
