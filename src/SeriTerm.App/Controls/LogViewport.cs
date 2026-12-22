using System.Text;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SeriTerm.App.Common;
using SeriTerm.Core.Documents;
using SeriTerm.Core.Pipeline;
using SeriTerm.Core.Search;
using Windows.Foundation;
using VirtualKey = Windows.System.VirtualKey;

namespace SeriTerm.App.Controls;

/// <summary>窗口化串口日志。只为视口和尾部测量保留文本元素。</summary>
public sealed partial class LogViewport : UserControl
{
    private const double LeftPadding = 10;
    private const double RightPadding = 6;
    private const double MinimumRowHeight = 12;
    private const double BottomTolerance = .001;

    public static readonly DependencyProperty RxBrushProperty = RegisterBrush(nameof(RxBrush));
    public static readonly DependencyProperty TxBrushProperty = RegisterBrush(nameof(TxBrush));
    public static readonly DependencyProperty SubtleBrushProperty = RegisterBrush(nameof(SubtleBrush));
    public static readonly DependencyProperty MatchBrushProperty = RegisterBrush(nameof(MatchBrush));
    public static readonly DependencyProperty MarkBrushProperty = RegisterBrush(nameof(MarkBrush));
    public static readonly DependencyProperty CurrentMatchBrushProperty = RegisterBrush(nameof(CurrentMatchBrush));
    public static readonly DependencyProperty SelectionHighlightBrushProperty = RegisterBrush(nameof(SelectionHighlightBrush));

    private readonly Canvas _canvas = new() { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
    private readonly RectangleGeometry _clip = new();
    private readonly ScrollBar _vertical = new()
    {
        Orientation = Orientation.Vertical,
        SmallChange = 1,
        Width = 18,
        HorizontalAlignment = HorizontalAlignment.Right,
        IndicatorMode = ScrollingIndicatorMode.MouseIndicator,
        IsTabStop = false
    };
    private readonly ScrollBar _horizontal = new()
    {
        Orientation = Orientation.Horizontal,
        SmallChange = 32,
        Height = 16,
        Visibility = Visibility.Collapsed,
        IndicatorMode = ScrollingIndicatorMode.MouseIndicator,
        IsTabStop = false
    };
    private readonly Dictionary<int, LogRow> _cache = [];
    private readonly List<int> _unusedRows = [];
    private readonly List<LogRow> _visible = [];
    private readonly Stack<LogRow> _pool = [];
    private readonly List<long> _lineNumbers = [];
    private readonly List<TextBlock> _continuationNumbers = [];
    private readonly DispatcherQueueTimer _selectionTimer;

    private LogDocument? _document;
    private int _recordCount;
    private double _offset;
    private double _bottom;
    private double _horizontalOffset;
    private double _highlightHorizontalOffset;
    private double _highlightTextWidth;
    private double _widestText;
    private double _textWidth;
    private double _gutterWidth;
    private bool _following = true;
    private bool _loaded;
    private bool _renderQueued;
    private bool _numberRenderQueued;
    private bool _thumbTracking;
    private bool _updatingBars;
    private bool _selecting;
    private RowCaret _selectionAnchor;
    private RowCaret _selectionEnd;
    private Point _dragPoint;
    private FontFamily _font = new("Consolas");
    private bool _showTimestamp = true;
    private int _presentationVersion;
    private int _highlightVersion;
    private long _nextLineNumber = 1;
    private string _searchQuery = string.Empty;
    private bool _searchCaseSensitive;
    private DisplayLine? _currentMatch;
    private HashSet<long> _markedSequences = [];
    private RowCaret? _pendingMatch;

    public LogViewport()
    {
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition());
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_vertical, 1);
        Grid.SetRow(_horizontal, 1);
        AutomationProperties.SetAutomationId(_vertical, "LogVerticalScrollBar");
        AutomationProperties.SetAutomationId(_horizontal, "LogHorizontalScrollBar");
        layout.Children.Add(_canvas);
        layout.Children.Add(_vertical);
        layout.Children.Add(_horizontal);
        Content = layout;

        _canvas.Clip = _clip;
        _canvas.SizeChanged += (_, e) =>
        {
            _clip.Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height);
            QueueRender();
        };
        _canvas.PointerPressed += OnSelectionPressed;
        _canvas.PointerMoved += OnSelectionMoved;
        _canvas.PointerReleased += OnSelectionReleased;
        _canvas.PointerCaptureLost += (_, _) => EndSelection();
        _canvas.DoubleTapped += OnSelectWord;
        _canvas.ManipulationMode = ManipulationModes.TranslateY | ManipulationModes.TranslateInertia;
        _canvas.ManipulationDelta += (_, e) =>
        {
            if (e.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse)
                MoveByPixels(-e.Delta.Translation.Y, fromUser: true);
        };
        AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(OnMouseWheel), true);
        _vertical.Scroll += OnVerticalScroll;
        _horizontal.Scroll += (_, e) =>
        {
            if (_updatingBars)
                return;
            _horizontalOffset = e.NewValue;
            QueueRender();
        };

        _selectionTimer = DispatcherQueue.CreateTimer();
        _selectionTimer.Interval = TimeSpan.FromMilliseconds(35);
        _selectionTimer.Tick += (_, _) => ExtendSelectionOutsideViewport();
        Loaded += (_, _) =>
        {
            _loaded = true;
            QueueRender();
        };
        Unloaded += (_, _) =>
        {
            _loaded = false;
            EndSelection();
        };
    }

    public event EventHandler? FollowPaused;
    public event EventHandler? FollowResumed;

    public Brush? RxBrush { get => (Brush?)GetValue(RxBrushProperty); set => SetValue(RxBrushProperty, value); }
    public Brush? TxBrush { get => (Brush?)GetValue(TxBrushProperty); set => SetValue(TxBrushProperty, value); }
    public Brush? SubtleBrush { get => (Brush?)GetValue(SubtleBrushProperty); set => SetValue(SubtleBrushProperty, value); }
    public Brush? MatchBrush { get => (Brush?)GetValue(MatchBrushProperty); set => SetValue(MatchBrushProperty, value); }
    public Brush? CurrentMatchBrush { get => (Brush?)GetValue(CurrentMatchBrushProperty); set => SetValue(CurrentMatchBrushProperty, value); }
    public Brush? SelectionHighlightBrush { get => (Brush?)GetValue(SelectionHighlightBrushProperty); set => SetValue(SelectionHighlightBrushProperty, value); }
    public Brush? MarkBrush { get => (Brush?)GetValue(MarkBrushProperty); set => SetValue(MarkBrushProperty, value); }

    public string PresentationFontFamily { get; private set; } = "Consolas";
    public double PresentationFontSize { get; private set; } = 13;
    public bool ShowsLineNumbers { get; private set; }
    public bool Wraps { get; private set; } = true;
    public string SelectedText => ReadText(_selectionAnchor, _selectionEnd);
    internal int FirstVisibleIndex => _visible.Count == 0 ? -1 : _visible[0].Index;
    internal int RealizedRecordCount => _visible.Count;
    internal int RecordCount => _recordCount;

    protected override AutomationPeer OnCreateAutomationPeer() => new LogAutomationPeer(this);

    private static DependencyProperty RegisterBrush(string name) =>
        DependencyProperty.Register(name, typeof(Brush), typeof(LogViewport), new PropertyMetadata(null, OnBrushChanged));

    private static void OnBrushChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var view = (LogViewport)sender;
        view._presentationVersion++;
        view._highlightVersion++;
        view.QueueRender();
    }

    internal void SetDocument(LogDocument? document)
    {
        _document = document;
        _offset = 0;
        _horizontalOffset = 0;
        UpdateDocument(new(0, IsReset: true));
    }

    internal void UpdateDocument(LogContentChange change)
    {
        var previousCount = _recordCount;
        _recordCount = _document?.Lines.Count ?? 0;
        if (change.IsReset)
        {
            _selectionAnchor = _selectionEnd = default;
            _pendingMatch = null;
            _widestText = 0;
            _presentationVersion++;
        }
        else if (change.RemovedLines > 0)
        {
            var removed = Math.Min(change.RemovedLines, previousCount);
            _offset = Math.Max(_offset - removed, 0);
            _selectionAnchor = TrimCaret(_selectionAnchor, removed);
            _selectionEnd = TrimCaret(_selectionEnd, removed);
            if (_pendingMatch is { } match)
                _pendingMatch = match.Row < removed ? null : TrimCaret(match, removed);
            _presentationVersion++;
        }
        UpdateLineNumberIndex(change.IsReset, change.RemovedLines);
        QueueRender();
    }

    private static RowCaret TrimCaret(RowCaret value, int removed) =>
        value.Row < removed ? default : value with { Row = value.Row - removed };

    internal void SetPresentation(string fontFamily, double fontSize, bool showTimestamp, bool lineNumbers, bool wrap)
    {
        if (PresentationFontFamily == fontFamily && PresentationFontSize == fontSize
            && _showTimestamp == showTimestamp && ShowsLineNumbers == lineNumbers && Wraps == wrap)
            return;

        if (PresentationFontFamily != fontFamily)
            _font = new FontFamily(fontFamily);
        if (_showTimestamp != showTimestamp)
            _selectionAnchor = _selectionEnd = default;

        PresentationFontFamily = fontFamily;
        PresentationFontSize = fontSize;
        _showTimestamp = showTimestamp;
        if (ShowsLineNumbers != lineNumbers)
        {
            ShowsLineNumbers = lineNumbers;
            UpdateLineNumberIndex(reset: true, removed: 0);
        }
        Wraps = wrap;
        _widestText = 0;
        if (wrap)
            _horizontalOffset = 0;
        _presentationVersion++;
        _highlightVersion++;
        QueueRender();
    }

    internal void SetFollowing(bool follow)
    {
        if (_following == follow)
            return;
        _following = follow;
        if (follow)
            QueueRender();
    }

    internal void SetMarks(IEnumerable<long> sequences)
    {
        _markedSequences = sequences.ToHashSet();
        _highlightVersion++;
        QueueRender();
    }

    internal void SetSearch(string query, bool caseSensitive, DisplayLine? currentMatch)
    {
        if (_searchQuery == query && _searchCaseSensitive == caseSensitive && ReferenceEquals(_currentMatch, currentMatch))
            return;
        _searchQuery = query;
        _searchCaseSensitive = caseSensitive;
        _currentMatch = currentMatch;
        _highlightVersion++;
        QueueRender();
    }

    internal void ScrollToLatest()
    {
        _pendingMatch = null;
        QueueRender();
    }

    internal void ScrollToMatch(int index)
    {
        if (_document is null || index < 0 || index >= _recordCount)
            return;

        var record = _document.Lines[index];
        var hit = record.Text.IndexOf(_searchQuery, SearchMatchFinder.Comparison(_searchCaseSensitive));
        _pendingMatch = new RowCaret(index, PrefixLength(record) + Math.Max(hit, 0));
        _offset = index;
        QueueRender();
    }

    public void SelectAll()
    {
        if (_recordCount > 0)
            SelectRange(default, new RowCaret(_recordCount, 0));
    }

    internal void SelectRange(RowCaret anchor, RowCaret end)
    {
        _selectionAnchor = CoerceCaret(anchor);
        _selectionEnd = CoerceCaret(end);
        _highlightVersion++;
        if (_selectionAnchor != _selectionEnd)
            FollowPaused?.Invoke(this, EventArgs.Empty);
        QueueRender();
    }

    private RowCaret CoerceCaret(RowCaret value)
    {
        var row = Math.Clamp(value.Row, 0, _recordCount);
        return new RowCaret(row, row < _recordCount ? Math.Clamp(value.Char, 0, GetRowLength(row)) : 0);
    }

    public void CopySelection()
    {
        var text = SelectedText;
        if (text.Length != 0)
            ClipboardText.TrySet(text);
    }

    internal string ReadText(RowCaret first, RowCaret second)
    {
        if (_document is null)
            return string.Empty;

        var (start, end) = LogTextSelection.Normalize(CoerceCaret(first), CoerceCaret(second));
        if (start == end)
            return string.Empty;
        var builder = new StringBuilder();
        for (var index = start.Row; index <= end.Row; index++)
        {
            if (index != start.Row)
                builder.Append(LogTextSelection.LineSeparator);
            if (index >= _recordCount)
                break;

            var row = _document.Lines[index].ToDisplayText(_showTimestamp);
            var from = index == start.Row ? start.Char : 0;
            var to = index == end.Row ? end.Char : row.Length;
            builder.Append(row, from, to - from);
        }
        return builder.ToString();
    }

    private int GetRowLength(int row)
    {
        var record = _document!.Lines[row];
        return PrefixLength(record) + record.Text.Length;
    }

    private int PrefixLength(DisplayLine record) => _showTimestamp ? record.TimeText.Length + 4 : 3;

    private void QueueRender()
    {
        if (_loaded && !_renderQueued)
            _renderQueued = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, Render);
    }

    private void Render()
    {
        _renderQueued = false;
        if (!_loaded)
            return;

        var height = _canvas.ActualHeight;
        if (_canvas.ActualWidth <= 0 || height <= 0)
            return;

        _gutterWidth = _lineNumbers.Count != 0
            ? Math.Max(28, ((_nextLineNumber - _lineNumbers[0]).ToString().Length + 1) * PresentationFontSize * .66)
            : 0;
        _textWidth = Math.Max(1, _canvas.ActualWidth - LeftPadding - RightPadding - _gutterWidth);

        var used = _visible;
        used.Clear();
        _bottom = FindBottom(height);
        _offset = _following && !_thumbTracking ? _bottom : Math.Clamp(_offset, 0, _bottom);
        var index = (int)_offset;
        var top = index < _recordCount ? -(_offset - index) * GetRow(index).Height : 0;
        while (index < _recordCount && top < height)
        {
            var row = GetRow(index++);
            row.Top = top;
            top += row.Height;
            used.Add(row);
            if (!Wraps)
                _widestText = Math.Max(_widestText, row.Width);
        }

        UpdateBars();
        if (_highlightHorizontalOffset != _horizontalOffset || _highlightTextWidth != _textWidth)
        {
            _highlightHorizontalOffset = _horizontalOffset;
            _highlightTextWidth = _textWidth;
            _highlightVersion++;
        }
        var (selectionStart, selectionEnd) = LogTextSelection.Normalize(_selectionAnchor, _selectionEnd);
        foreach (var row in used)
        {
            EnsureVisible(row);
            var textLeft = LeftPadding + _gutterWidth - _horizontalOffset;
            Canvas.SetLeft(row.Text, textLeft);
            Canvas.SetTop(row.Text, row.Top);
            UpdateHorizontalClip(row);
            if (row.Number is { } number)
            {
                Canvas.SetLeft(number, LeftPadding);
                Canvas.SetTop(number, row.Top);
            }

            if (row.HighlightVersion != _highlightVersion)
                UpdateHighlights(row, selectionStart, selectionEnd);
        }

        DropUnusedRows();
        if (!_numberRenderQueued && (ShowsLineNumbers || _continuationNumbers.Count > 0))
            _numberRenderQueued = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, RenderContinuationNumbers);
        if (_pendingMatch is not null)
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, RevealMatch);
    }

    private void UpdateHorizontalClip(LogRow row)
    {
        if (_horizontalOffset <= 0 || _gutterWidth <= 0)
        {
            row.Text.Clip = null;
            return;
        }

        row.HorizontalClip.Rect = new Rect(_horizontalOffset, 0, _textWidth, row.Height);
        row.Text.Clip = row.HorizontalClip;
    }

    private double FindBottom(double height)
    {
        for (var index = _recordCount - 1; index >= 0; index--)
        {
            var row = GetRow(index);
            if (row.Height >= height)
                return index + (row.Height - height) / row.Height;
            height -= row.Height;
        }
        return 0;
    }

    private LogRow GetRow(int index)
    {
        if (!_cache.TryGetValue(index, out var row))
        {
            row = _pool.TryPop(out var recycled) ? recycled : new LogRow();
            row.PresentationVersion = -1;
            row.Index = index;
            _cache.Add(index, row);
        }

        if (row.PresentationVersion != _presentationVersion)
        {
            var record = _document!.Lines[index];
            row.PresentationVersion = _presentationVersion;
            row.HighlightVersion = -1;
            row.Text.FontSize = PresentationFontSize;
            row.Text.FontFamily = _font;
            row.Text.TextWrapping = Wraps ? TextWrapping.Wrap : TextWrapping.NoWrap;
            row.Text.TextHighlighters.Clear();
            var prefix = _showTimestamp ? $"{record.TimeText} {record.DirectionText} " : $"{record.DirectionText} ";
            row.Text.Text = prefix + record.Text;
            row.PrefixLength = prefix.Length;
            row.Length = prefix.Length + record.Text.Length;
            row.IsAsciiSingleLine = record.Text.AsSpan().IndexOfAnyExceptInRange(' ', '~') < 0;
            row.Text.Foreground = record.Direction switch
            {
                LineDirection.Rx => RxBrush,
                LineDirection.Tx => TxBrush,
                _ => SubtleBrush
            };
            row.MinimumHeight = Math.Max(MinimumRowHeight, Math.Ceiling(PresentationFontSize * 1.25));
            row.MeasuredWidth = -1;
            UpdateLineNumber(row, record.Text);
        }

        var width = Wraps ? _textWidth : double.PositiveInfinity;
        if (row.MeasuredWidth != width)
        {
            row.MeasuredWidth = width;
            row.Text.Width = Wraps ? width : double.NaN;
            row.Text.Measure(new Size(width, double.PositiveInfinity));
            row.Height = Math.Max(Math.Max(row.Text.DesiredSize.Height, row.Text.ActualHeight), row.MinimumHeight);
            row.Width = Math.Max(row.Text.DesiredSize.Width, row.Text.ActualWidth);
        }
        return row;
    }

    private void UpdateLineNumber(LogRow row, string payload)
    {
        if (!ShowsLineNumbers)
        {
            if (row.Number is not null)
                _canvas.Children.Remove(row.Number);
            row.Number = null;
            row.ContinuationStarts = [];
            return;
        }

        row.Number ??= CreateLineNumber();
        UpdateLineNumber(row.Number, _lineNumbers[row.Index] - _lineNumbers[0] + 1);
        row.ContinuationStarts = PhysicalLineStarts(payload).ToArray();
    }

    private void UpdateLineNumberIndex(bool reset, int removed)
    {
        if (reset || removed >= _lineNumbers.Count)
        {
            _lineNumbers.Clear();
            _nextLineNumber = 1;
        }
        else if (removed > 0)
        {
            _lineNumbers.RemoveRange(0, removed);
        }

        if (!ShowsLineNumbers)
            return;

        for (var index = _lineNumbers.Count; index < _recordCount; index++)
        {
            _lineNumbers.Add(_nextLineNumber);
            _nextLineNumber += 1 + PhysicalLineStarts(_document!.Lines[index].Text).Count();
        }
    }

    private static IEnumerable<int> PhysicalLineStarts(string text)
    {
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n')
                index++;
            if (text[index] is '\r' or '\n')
                yield return index + 1;
        }
    }

    private static TextBlock CreateLineNumber()
    {
        var number = new TextBlock { IsHitTestVisible = false };
        AutomationProperties.SetAccessibilityView(number, AccessibilityView.Raw);
        return number;
    }

    private void UpdateLineNumber(TextBlock number, long value)
    {
        number.FontSize = PresentationFontSize;
        number.FontFamily = _font;
        number.Foreground = SubtleBrush;
        number.Text = value.ToString();
    }

    private void RenderContinuationNumbers()
    {
        _numberRenderQueued = false;
        if (!_loaded)
            return;
        var used = 0;
        foreach (var row in _visible)
        {
            if (row.ContinuationStarts.Length == 0 || row.Index >= _lineNumbers.Count)
                continue;

            var firstNumber = _lineNumbers[row.Index] - _lineNumbers[0] + 1;
            var prefix = row.PrefixLength;
            var first = 0;
            if (row.Top < 0)
            {
                var caret = row.FindCaret(new Point(0, -row.Top));
                var found = Array.BinarySearch(row.ContinuationStarts, caret - prefix);
                first = Math.Max(0, found >= 0 ? found : ~found - 1);
            }
            for (var index = first; index < row.ContinuationStarts.Length; index++)
            {
                var offset = row.ContinuationStarts[index] + prefix;
                if (row.GetCaretBounds(offset) is not { } bounds)
                    continue;
                var y = row.Top + bounds.Top;
                if (y >= _canvas.ActualHeight)
                    break;
                if (y + bounds.Height <= 0)
                    continue;

                if (used == _continuationNumbers.Count)
                {
                    var next = CreateLineNumber();
                    _continuationNumbers.Add(next);
                    _canvas.Children.Add(next);
                }
                var number = _continuationNumbers[used++];
                UpdateLineNumber(number, firstNumber + index + 1);
                Canvas.SetLeft(number, LeftPadding);
                Canvas.SetTop(number, y);
            }
        }

        for (var index = _continuationNumbers.Count - 1; index >= used; index--)
        {
            _canvas.Children.Remove(_continuationNumbers[index]);
            _continuationNumbers.RemoveAt(index);
        }
    }

    private void EnsureVisible(LogRow row)
    {
        if (row.Text.Parent is null)
            _canvas.Children.Add(row.Text);
        if (row.Number is { Parent: null } number)
            _canvas.Children.Add(number);
    }

    private void DropUnusedRows()
    {
        var first = _visible.Count == 0 ? _recordCount : _visible[0].Index;
        var last = _visible.Count == 0 ? -1 : _visible[^1].Index;
        var bottomFirst = (int)_bottom;
        _unusedRows.Clear();
        foreach (var (index, row) in _cache)
        {
            if (index >= first && index <= last)
                continue;

            _canvas.Children.Remove(row.Text);
            if (row.Number is not null)
                _canvas.Children.Remove(row.Number);
            if (index < bottomFirst || index >= _recordCount)
                _unusedRows.Add(index);
        }
        foreach (var index in _unusedRows)
        {
            var row = _cache[index];
            _cache.Remove(index);
            row.Text.Text = string.Empty;
            row.Text.TextHighlighters.Clear();
            if (_pool.Count < 64)
                _pool.Push(row);
        }
    }

    private void UpdateBars()
    {
        _updatingBars = true;
        try
        {
            _vertical.Maximum = _bottom;
            _vertical.Value = _offset;
            _vertical.ViewportSize = Math.Max(1, _visible.Count);
            _vertical.LargeChange = Math.Max(1, _visible.Count - 1);
            _vertical.IsEnabled = _bottom > 0;

            var width = Wraps ? 0 : Math.Max(0, _widestText - _textWidth);
            _horizontalOffset = Math.Clamp(_horizontalOffset, 0, width);
            _horizontal.Visibility = width > 0 ? Visibility.Visible : Visibility.Collapsed;
            _horizontal.Maximum = width;
            _horizontal.Value = _horizontalOffset;
            _horizontal.ViewportSize = _textWidth;
            _horizontal.LargeChange = _textWidth;
        }
        finally
        {
            _updatingBars = false;
        }
    }

    private void UpdateHighlights(LogRow row, RowCaret selectionStart, RowCaret selectionEnd)
    {
        row.HighlightVersion = _highlightVersion;
        row.Text.TextHighlighters.Clear();
        var record = _document!.Lines[row.Index];
        var marked = _markedSequences.Contains(record.Sequence) && MarkBrush is SolidColorBrush;
        if (SubtleBrush is SolidColorBrush prefixColor)
        {
            var prefix = new TextHighlighter { Foreground = prefixColor, Background = marked ? MarkBrush : _canvas.Background };
            prefix.Ranges.Add(new TextRange { StartIndex = 0, Length = row.PrefixLength });
            row.Text.TextHighlighters.Add(prefix);
        }
        if (marked && row.Length > row.PrefixLength)
        {
            var marker = new TextHighlighter { Foreground = row.Text.Foreground, Background = MarkBrush };
            marker.Ranges.Add(new TextRange { StartIndex = row.PrefixLength, Length = row.Length - row.PrefixLength });
            row.Text.TextHighlighters.Add(marker);
        }
        if (_searchQuery.Length != 0 && record.IsMatch)
        {
            var foreground = row.Text.Foreground;
            var background = record.IsCurrentMatch ? CurrentMatchBrush : MatchBrush;
            if (foreground is SolidColorBrush && background is SolidColorBrush)
            {
                var highlights = new TextHighlighter { Foreground = foreground, Background = background };
                AddSearchRanges(highlights, record.Text, row);
                if (highlights.Ranges.Count > 0)
                    row.Text.TextHighlighters.Add(highlights);
            }
        }

        if (selectionStart != selectionEnd && row.Index >= selectionStart.Row && row.Index <= selectionEnd.Row
            && SelectionHighlightBrush is SolidColorBrush selection && row.Text.Foreground is SolidColorBrush color)
        {
            var start = row.Index == selectionStart.Row ? selectionStart.Char : 0;
            var end = row.Index == selectionEnd.Row ? selectionEnd.Char : row.Length;
            if (end > start)
            {
                var highlighter = new TextHighlighter { Foreground = color, Background = selection };
                highlighter.Ranges.Add(new TextRange { StartIndex = start, Length = end - start });
                row.Text.TextHighlighters.Add(highlighter);
            }
        }
    }

    private void AddSearchRanges(TextHighlighter highlighter, string text, LogRow row)
    {
        const int maxHighlightRanges = 128;
        var comparison = SearchMatchFinder.Comparison(_searchCaseSensitive);
        var from = 0;
        var to = text.Length;
        if (!Wraps && row.IsAsciiSingleLine && row.Width > 0)
        {
            // For long unwrapped HEX/ASCII rows, send WinUI only the match ranges near the visible columns.
            var advance = row.Width / row.Length;
            from = Math.Clamp((int)(_horizontalOffset / advance) - row.PrefixLength - _searchQuery.Length - 8, 0, text.Length);
            to = Math.Clamp((int)((_horizontalOffset + _textWidth) / advance) - row.PrefixLength + _searchQuery.Length + 8, from, text.Length);
        }
        for (var count = 0; count < maxHighlightRanges && from <= to - _searchQuery.Length; count++)
        {
            var hit = text.IndexOf(_searchQuery, from, to - from, comparison);
            if (hit < 0)
                break;
            from = hit + _searchQuery.Length;
            while (from <= to - _searchQuery.Length && text.AsSpan(from, _searchQuery.Length).Equals(_searchQuery.AsSpan(), comparison))
                from += _searchQuery.Length;
            highlighter.Ranges.Add(new TextRange { StartIndex = row.PrefixLength + hit, Length = from - hit });
        }
    }

    private void RevealMatch()
    {
        if (!_loaded || _pendingMatch is not { } match || !_cache.TryGetValue(match.Row, out var row) || row.Text.Parent is null)
            return;
        _pendingMatch = null;
        _ = row.Text.ContentStart;
        _canvas.UpdateLayout();
        if (row.GetCaretBounds(match.Char) is not { } bounds)
            return;

        if (bounds.Bottom + row.Top > _canvas.ActualHeight || bounds.Top + row.Top < 0)
            _offset = match.Row + Math.Clamp(bounds.Top / row.Height, 0, .999);
        if (!Wraps && (bounds.Left < _horizontalOffset || bounds.Right > _horizontalOffset + _textWidth))
            _horizontalOffset = Math.Max(0, bounds.Left - 16);
        QueueRender();
    }

    private void OnVerticalScroll(object sender, ScrollEventArgs e)
    {
        if (!_updatingBars)
            HandleVerticalScroll(e.ScrollEventType, e.NewValue);
    }

    internal void HandleVerticalScroll(ScrollEventType type, double value)
    {
        _thumbTracking = type == ScrollEventType.ThumbTrack;
        ScrollByUser(value, allowResume: !_thumbTracking);
    }

    private void ScrollByUser(double value, bool allowResume)
    {
        _pendingMatch = null;
        _offset = Math.Clamp(value, 0, _bottom);
        if (_bottom <= 0)
            return;
        if (_offset < _bottom - BottomTolerance || !allowResume)
            FollowPaused?.Invoke(this, EventArgs.Empty);
        else if (!_selecting)
            FollowResumed?.Invoke(this, EventArgs.Empty);
        QueueRender();
    }

    private void MoveByPixels(double delta, bool fromUser)
    {
        if (_recordCount == 0 || delta == 0)
            return;

        var index = Math.Min((int)_offset, _recordCount - 1);
        var height = GetRow(index).Height;
        var position = (_offset - index) * height + delta;
        while (position < 0 && index > 0)
        {
            height = GetRow(--index).Height;
            position += height;
        }
        while (position > height && index + 1 < _recordCount)
        {
            position -= height;
            height = GetRow(++index).Height;
        }
        var offset = index + Math.Clamp(position / height, 0, .999);
        if (fromUser)
            ScrollByUser(offset, allowResume: !_selecting);
        else
            _offset = Math.Clamp(offset, 0, _bottom);
    }

    private void OnMouseWheel(object sender, PointerRoutedEventArgs e)
    {
        var delta = e.GetCurrentPoint(this).Properties.MouseWheelDelta / 120d;
        if (e.GetCurrentPoint(this).Properties.IsHorizontalMouseWheel || LogView.IsKeyDown(VirtualKey.Shift))
        {
            _horizontalOffset = Math.Clamp(_horizontalOffset - delta * 48, 0, _horizontal.Maximum);
            QueueRender();
        }
        else
        {
            MoveByPixels(-delta * PresentationFontSize * 4, fromUser: true);
        }
        e.Handled = true;
    }

    private void OnSelectionPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(_canvas);
        if (e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse || !point.Properties.IsLeftButtonPressed
            || HitTest(point.Position) is not { } caret)
            return;

        Focus(FocusState.Pointer);
        _selecting = _canvas.CapturePointer(e.Pointer);
        _dragPoint = point.Position;
        SelectRange(LogView.IsKeyDown(VirtualKey.Shift) ? _selectionAnchor : caret, caret);
        e.Handled = true;
    }

    private void OnSelectionMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_selecting)
            return;

        _dragPoint = e.GetCurrentPoint(_canvas).Position;
        if (HitTest(_dragPoint) is { } caret)
            SelectRange(_selectionAnchor, caret);
        if (_dragPoint.Y < 0 || _dragPoint.Y >= _canvas.ActualHeight)
            _selectionTimer.Start();
        else
            _selectionTimer.Stop();
    }

    private void OnSelectionReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_selecting)
            _canvas.ReleasePointerCapture(e.Pointer);
        EndSelection();
    }

    private void EndSelection()
    {
        if (!_selecting)
            return;
        _selecting = false;
        _selectionTimer.Stop();
    }

    private void ExtendSelectionOutsideViewport()
    {
        if (!_selecting)
            return;

        var edge = Math.Clamp(_dragPoint.Y, 0, _canvas.ActualHeight);
        var delta = Math.Clamp((_dragPoint.Y - edge) * .25, -100, 100);
        MoveByPixels(delta, fromUser: false);
        Render();
        if (HitTest(_dragPoint) is { } caret)
            SelectRange(_selectionAnchor, caret);
    }

    private RowCaret? HitTest(Point point)
    {
        if (_visible.Count == 0)
            return null;

        var row = _visible.Find(item => item.Top + item.Height > point.Y) ?? _visible[^1];
        var textPoint = new Point(point.X - LeftPadding - _gutterWidth + _horizontalOffset, point.Y - row.Top);
        if (point.Y >= row.Top + row.Height)
            return new RowCaret(row.Index, row.Length);
        return new RowCaret(row.Index, row.FindCaret(textPoint));
    }

    private void OnSelectWord(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (_document is null || HitTest(e.GetPosition(_canvas)) is not { } caret)
            return;
        var text = _document.Lines[caret.Row].ToDisplayText(_showTimestamp);
        var (start, end) = LogTextSelection.WordRange(text, caret.Char);
        SelectRange(new RowCaret(caret.Row, start), new RowCaret(caret.Row, end));
    }

    protected override void OnKeyDown(KeyRoutedEventArgs e)
    {
        base.OnKeyDown(e);
        var control = LogView.IsKeyDown(VirtualKey.Control);
        var extend = LogView.IsKeyDown(VirtualKey.Shift);
        switch (e.Key)
        {
            case VirtualKey.A when control:
                SelectAll();
                break;
            case VirtualKey.C when control:
                CopySelection();
                break;
            case VirtualKey.PageUp:
                MoveByPixels(-_canvas.ActualHeight, fromUser: true);
                break;
            case VirtualKey.PageDown:
                MoveByPixels(_canvas.ActualHeight, fromUser: true);
                break;
            case VirtualKey.Home when control:
                ScrollByUser(0, allowResume: true);
                if (extend)
                    SelectRange(_selectionAnchor, default);
                break;
            case VirtualKey.End when control:
                ScrollByUser(_bottom, allowResume: !extend);
                if (extend)
                    SelectRange(_selectionAnchor, new RowCaret(_recordCount, 0));
                break;
            case VirtualKey.Up or VirtualKey.Down when !extend:
                MoveByPixels(e.Key == VirtualKey.Up ? -PresentationFontSize * 1.4 : PresentationFontSize * 1.4, fromUser: true);
                break;
            case VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down or VirtualKey.Home or VirtualKey.End:
                MoveCaret(e.Key, extend);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void MoveCaret(VirtualKey key, bool extend)
    {
        if (_recordCount == 0)
            return;

        var row = Math.Min(_selectionEnd.Row, _recordCount - 1);
        var column = Math.Min(_selectionEnd.Char, GetRowLength(row));
        var next = key switch
        {
            VirtualKey.Left when column == 0 && row > 0 => new RowCaret(row - 1, GetRowLength(row - 1)),
            VirtualKey.Right when column == GetRowLength(row) && row < _recordCount - 1 => new RowCaret(row + 1, 0),
            VirtualKey.Left => new RowCaret(row, column - 1),
            VirtualKey.Right => new RowCaret(row, column + 1),
            VirtualKey.Up => new RowCaret(Math.Max(0, row - 1), column),
            VirtualKey.Down => new RowCaret(Math.Min(_recordCount - 1, row + 1), column),
            VirtualKey.Home => new RowCaret(row, 0),
            _ => new RowCaret(row, GetRowLength(row))
        };
        SelectRange(extend ? _selectionAnchor : next, next);
        if (next.Row < FirstVisibleIndex || (_visible.Count > 0 && next.Row > _visible[^1].Index))
            ScrollByUser(next.Row, allowResume: !extend);
    }

    private sealed class LogRow
    {
        public TextBlock Text { get; } = new() { IsHitTestVisible = false };
        public RectangleGeometry HorizontalClip { get; } = new();
        public TextBlock? Number { get; set; }
        public int[] ContinuationStarts { get; set; } = [];
        public int PrefixLength { get; set; }
        public int Length { get; set; }
        public bool IsAsciiSingleLine { get; set; }
        public int Index { get; set; }
        public int PresentationVersion { get; set; } = -1;
        public int HighlightVersion { get; set; } = -1;
        public double Top { get; set; }
        public double Height { get; set; }
        public double Width { get; set; }
        public double MinimumHeight { get; set; }
        public double MeasuredWidth { get; set; } = -1;
        public Rect? GetCaretBounds(int charIndex)
        {
            // WinUI reserves two logical positions before the text in an implicit Run.
            var pointer = Text.ContentStart?.GetPositionAtOffset(charIndex + 2, LogicalDirection.Forward);
            if (pointer is null)
                return null;
            var bounds = pointer.GetCharacterRect(charIndex == Length ? LogicalDirection.Backward : LogicalDirection.Forward);
            if (bounds.Height <= 0 || !double.IsFinite(bounds.X) || !double.IsFinite(bounds.Y))
                return null;

            // TextPointer returns the insertion edge, so use the trailing edge for the glyph extent.
            var next = charIndex < Length ? pointer.GetPositionAtOffset(1, LogicalDirection.Backward) : null;
            var trailing = next?.GetCharacterRect(LogicalDirection.Backward);
            return trailing is { Height: > 0 } end && Math.Abs(bounds.Top - end.Top) < 1
                ? new Rect(Math.Min(bounds.X, end.X), bounds.Y, Math.Abs(end.X - bounds.X), bounds.Height)
                : bounds;
        }

        public int FindCaret(Point point)
        {
            if (point.Y < 0)
                return 0;

            // TextPointer spans the native shaped and wrapped line, including tabs and CJK.
            var low = 0;
            var high = Length;
            while (low < high)
            {
                var mid = low + (high - low) / 2;
                if (GetCaretBounds(mid) is not { } bounds)
                    return low;
                if (point.Y >= bounds.Bottom || (point.Y >= bounds.Top && point.X > bounds.Left + bounds.Width / 2))
                    low = mid + 1;
                else
                    high = mid;
            }
            return low;
        }
    }
}
