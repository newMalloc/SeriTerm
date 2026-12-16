using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Automation.Text;
using SeriTerm.Core.Documents;
using Windows.Foundation;

namespace SeriTerm.App.Controls;

public sealed partial class LogViewport
{
    private sealed class LogAutomationPeer(LogViewport view) : FrameworkElementAutomationPeer(view), ITextProvider, IScrollProvider
    {
        public ITextRangeProvider DocumentRange => new LogRange(this, default, new RowCaret(view._recordCount, 0));

        public SupportedTextSelection SupportedTextSelection => SupportedTextSelection.Single;

        protected override object GetPatternCore(PatternInterface patternInterface) =>
            patternInterface is PatternInterface.Text or PatternInterface.Scroll ? this : base.GetPatternCore(patternInterface);

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Document;

        protected override string GetClassNameCore() => nameof(LogViewport);

        public ITextRangeProvider[] GetSelection()
        {
            var (start, end) = LogTextSelection.Normalize(view._selectionAnchor, view._selectionEnd);
            return [new LogRange(this, start, end)];
        }

        public ITextRangeProvider[] GetVisibleRanges()
        {
            if (view._visible.Count == 0)
                return [];
            var first = view._visible[0];
            var last = view._visible[^1];
            return [new LogRange(this, new RowCaret(first.Index, 0), new RowCaret(last.Index, last.Length))];
        }

        public ITextRangeProvider? RangeFromChild(IRawElementProviderSimple childElement) => null;

        public ITextRangeProvider RangeFromPoint(Point screenLocation)
        {
            var frame = GetBoundingRectangle();
            var scale = view.XamlRoot?.RasterizationScale ?? 1;
            var point = new Point((screenLocation.X - frame.X) / scale, (screenLocation.Y - frame.Y) / scale);
            var caret = view.HitTest(point) ?? default;
            return new LogRange(this, caret, caret);
        }

        public bool HorizontallyScrollable => view._horizontal.Maximum > 0;

        public double HorizontalScrollPercent => HorizontallyScrollable ? 100 * view._horizontalOffset / view._horizontal.Maximum : -1;

        public double HorizontalViewSize => HorizontallyScrollable ? 100 * view._textWidth / view._widestText : 100;

        public bool VerticallyScrollable => view._bottom > 0;

        public double VerticalScrollPercent => VerticallyScrollable ? 100 * view._offset / view._bottom : -1;

        public double VerticalViewSize => VerticallyScrollable ? 100 * view._visible.Count / view._recordCount : 100;

        public void Scroll(ScrollAmount horizontalAmount, ScrollAmount verticalAmount)
        {
            if (horizontalAmount != ScrollAmount.NoAmount)
                MoveHorizontally(view._horizontalOffset + Amount(horizontalAmount, view._horizontal));
            if (verticalAmount != ScrollAmount.NoAmount)
                view.ScrollByUser(view._offset + Amount(verticalAmount, view._vertical), allowResume: true);
        }

        public void SetScrollPercent(double horizontalPercent, double verticalPercent)
        {
            if (horizontalPercent >= 0)
                MoveHorizontally(view._horizontal.Maximum * horizontalPercent / 100);
            if (verticalPercent >= 0)
                view.ScrollByUser(view._bottom * verticalPercent / 100, allowResume: true);
        }

        private void MoveHorizontally(double offset)
        {
            view._horizontalOffset = Math.Clamp(offset, 0, view._horizontal.Maximum);
            view.QueueRender();
        }

        private static double Amount(ScrollAmount amount, Microsoft.UI.Xaml.Controls.Primitives.ScrollBar bar) => amount switch
        {
            ScrollAmount.LargeDecrement => -bar.LargeChange,
            ScrollAmount.SmallDecrement => -bar.SmallChange,
            ScrollAmount.SmallIncrement => bar.SmallChange,
            ScrollAmount.LargeIncrement => bar.LargeChange,
            _ => 0
        };

        private sealed class LogRange(LogAutomationPeer peer, RowCaret start, RowCaret end) : ITextRangeProvider
        {
            private LogViewport View => (LogViewport)peer.Owner;
            private RowCaret _start = start;
            private RowCaret _end = end;

            public ITextRangeProvider Clone() => new LogRange(peer, _start, _end);

            public bool Compare(ITextRangeProvider textRangeProvider) =>
                textRangeProvider is LogRange other && ReferenceEquals(View, other.View)
                && _start == other._start && _end == other._end;

            public int CompareEndpoints(TextPatternRangeEndpoint endpoint, ITextRangeProvider textRangeProvider,
                TextPatternRangeEndpoint targetEndpoint) => CompareCarets(Endpoint(endpoint), RangeOf(textRangeProvider).Endpoint(targetEndpoint));

            public void MoveEndpointByRange(TextPatternRangeEndpoint endpoint, ITextRangeProvider textRangeProvider,
                TextPatternRangeEndpoint targetEndpoint) => SetEndpoint(endpoint, RangeOf(textRangeProvider).Endpoint(targetEndpoint));

            public void ExpandToEnclosingUnit(TextUnit unit)
            {
                _start = Coerce(_start);
                if (unit == TextUnit.Document)
                {
                    _start = default;
                    _end = new RowCaret(View._recordCount, 0);
                    return;
                }
                if (_start.Row == View._recordCount)
                {
                    _end = _start;
                    return;
                }
                if (unit == TextUnit.Word && _start.Char < View.GetRowLength(_start.Row))
                {
                    var (from, to) = LogTextSelection.WordRange(View._document!.Lines[_start.Row].ToDisplayText(View._showTimestamp), _start.Char);
                    _start = _start with { Char = from };
                    _end = _start with { Char = to };
                }
                else if (unit == TextUnit.Character)
                {
                    _end = MoveCharacters(_start, 1, out _);
                }
                else
                {
                    _start = _start with { Char = 0 };
                    _end = new RowCaret(_start.Row + 1, 0);
                }
            }

            public ITextRangeProvider? FindAttribute(int attributeId, object value, bool backward) =>
                Equals(GetAttributeValue(attributeId), value) ? Clone() : null;

            public object? GetAttributeValue(int attributeId) => (AutomationTextAttributesEnum)attributeId switch
            {
                AutomationTextAttributesEnum.IsReadOnlyAttribute => true,
                AutomationTextAttributesEnum.FontNameAttribute => View.PresentationFontFamily,
                AutomationTextAttributesEnum.FontSizeAttribute => View.PresentationFontSize,
                _ => null
            };

            public ITextRangeProvider? FindText(string text, bool backward, bool ignoreCase)
            {
                if (string.IsNullOrEmpty(text))
                    return null;
                var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                var first = Coerce(_start);
                var last = Coerce(_end);
                if (text.Contains(LogTextSelection.LineSeparator) || text.Contains('\r') || text.Contains('\n'))
                {
                    var content = GetText(-1);
                    var match = backward ? content.LastIndexOf(text, comparison) : content.IndexOf(text, comparison);
                    return match < 0 ? null : MatchAt(first, match, text.Length);
                }

                var lastRow = Math.Min(last.Row, View._recordCount - 1);
                for (var row = backward ? lastRow : first.Row; row >= first.Row && row <= lastRow; row += backward ? -1 : 1)
                {
                    var record = View._document!.Lines[row].ToDisplayText(View._showTimestamp);
                    var from = row == first.Row ? Math.Min(first.Char, record.Length) : 0;
                    var to = row == last.Row ? Math.Min(last.Char, record.Length) : record.Length;
                    var span = record.AsSpan(from, Math.Max(0, to - from));
                    var match = backward ? span.LastIndexOf(text.AsSpan(), comparison) : span.IndexOf(text.AsSpan(), comparison);
                    if (match >= 0)
                        return MatchAt(new RowCaret(row, from), match, text.Length);
                }
                return null;
            }

            public string GetText(int maxLength)
            {
                if (maxLength == 0)
                    return string.Empty;
                var first = Coerce(_start);
                var last = Coerce(_end);
                var result = new StringBuilder();
                for (var row = first.Row; row < View._recordCount && row <= last.Row; row++)
                {
                    var segment = View._document!.Lines[row].ToDisplayText(View._showTimestamp) + LogTextSelection.LineSeparator;
                    var from = row == first.Row ? first.Char : 0;
                    var to = row == last.Row ? last.Char : segment.Length;
                    var available = to - from;
                    var count = maxLength < 0 ? available : Math.Min(available, maxLength - result.Length);
                    if (count > 0)
                        result.Append(segment, from, count);
                    if (result.Length == maxLength)
                        break;
                }
                return result.ToString();
            }

            public void GetBoundingRectangles(out double[] returnValue)
            {
                var rectangles = new List<double>();
                var root = peer.GetBoundingRectangle();
                var scale = View.XamlRoot?.RasterizationScale ?? 1;
                var textLeft = LeftPadding + View._gutterWidth - View._horizontalOffset;
                foreach (var row in View._visible)
                {
                    if (row.Index < _start.Row || row.Index > _end.Row)
                        continue;
                    var from = row.Index == _start.Row ? _start.Char : 0;
                    var to = row.Index == _end.Row ? Math.Min(_end.Char, row.Length) : row.Length;
                    if (from >= to || row.GetCaretBounds(from) is not { } first || row.GetCaretBounds(to - 1) is not { } last)
                        continue;

                    var left = Math.Max(0, textLeft + (first.Top == last.Top ? first.Left : 0));
                    var right = Math.Min(View._canvas.ActualWidth, textLeft + (first.Top == last.Top ? last.Right : row.Text.ActualWidth));
                    var top = Math.Max(0, row.Top + first.Top);
                    var bottom = Math.Min(View._canvas.ActualHeight, row.Top + last.Bottom);
                    if (right > left && bottom > top)
                        rectangles.AddRange([root.X + left * scale, root.Y + top * scale, (right - left) * scale, (bottom - top) * scale]);
                }
                returnValue = rectangles.ToArray();
            }

            public IRawElementProviderSimple GetEnclosingElement() => peer.ProviderFromPeer(peer);

            public IRawElementProviderSimple[] GetChildren() => [];

            public int Move(TextUnit unit, int count)
            {
                _start = MoveCaret(Coerce(_start), unit, count, out var moved);
                if (moved != 0)
                    ExpandToEnclosingUnit(unit);
                return moved;
            }

            public int MoveEndpointByUnit(TextPatternRangeEndpoint endpoint, TextUnit unit, int count)
            {
                var position = MoveCaret(Coerce(Endpoint(endpoint)), unit, count, out var moved);
                SetEndpoint(endpoint, position);
                return moved;
            }

            public void Select() => View.SelectRange(_start, _end);

            public void AddToSelection() => Select();

            public void RemoveFromSelection() => View.SelectRange(_start, _start);

            public void ScrollIntoView(bool alignToTop)
            {
                var row = alignToTop ? _start.Row : _end.Row - View._visible.Count + 1;
                View.ScrollByUser(row, allowResume: false);
            }

            private LogRange RangeOf(ITextRangeProvider other) =>
                other is LogRange target && ReferenceEquals(View, target.View)
                    ? target
                    : throw new ArgumentException("The text range belongs to another element.", nameof(other));

            private RowCaret Endpoint(TextPatternRangeEndpoint endpoint) =>
                endpoint == TextPatternRangeEndpoint.Start ? _start : _end;

            private void SetEndpoint(TextPatternRangeEndpoint endpoint, RowCaret position)
            {
                if (endpoint == TextPatternRangeEndpoint.Start)
                {
                    _start = position;
                    if (CompareCarets(_start, _end) > 0)
                        _end = position;
                }
                else
                {
                    _end = position;
                    if (CompareCarets(_start, _end) > 0)
                        _start = position;
                }
            }

            private static int CompareCarets(RowCaret first, RowCaret second) =>
                first.Row == second.Row ? first.Char.CompareTo(second.Char) : first.Row.CompareTo(second.Row);

            private RowCaret Coerce(RowCaret value)
            {
                var row = Math.Clamp(value.Row, 0, View._recordCount);
                var col = row < View._recordCount ? Math.Clamp(value.Char, 0, SegmentLength(row) - 1) : 0;
                return new RowCaret(row, col);
            }

            private int SegmentLength(int row) => View.GetRowLength(row) + LogTextSelection.LineSeparator.Length;

            private LogRange MatchAt(RowCaret origin, int offset, int length)
            {
                var first = MoveCharacters(origin, offset, out _);
                return new LogRange(peer, first, MoveCharacters(first, length, out _));
            }

            private RowCaret MoveCaret(RowCaret position, TextUnit unit, int count, out int moved)
            {
                if (unit == TextUnit.Character)
                    return MoveCharacters(position, count, out moved);
                if (count == 0)
                {
                    moved = 0;
                    return position;
                }

                var unitSize = unit == TextUnit.Page ? Math.Max(1, View._visible.Count) : 1;
                var row = unit == TextUnit.Document
                    ? (count > 0 ? View._recordCount : 0)
                    : (int)Math.Clamp(position.Row + (long)unitSize * count, 0, View._recordCount);
                moved = unit == TextUnit.Document
                    ? Math.Sign(row - position.Row)
                    : (int)Math.Ceiling(Math.Abs(row - position.Row) / (double)unitSize) * Math.Sign(count);
                return new RowCaret(row, 0);
            }

            private RowCaret MoveCharacters(RowCaret position, int count, out int moved)
            {
                var row = position.Row;
                var column = position.Char;
                var remaining = (long)count;
                while (remaining > 0 && row < View._recordCount)
                {
                    var length = SegmentLength(row);
                    var take = (int)Math.Min(remaining, length - column);
                    remaining -= take;
                    column += take;
                    if (column == length)
                    {
                        row++;
                        column = 0;
                    }
                }
                while (remaining < 0)
                {
                    var take = (int)Math.Min(-remaining, column);
                    remaining += take;
                    column -= take;
                    if (remaining == 0 || row == 0)
                        break;
                    column = SegmentLength(--row);
                }
                moved = (int)(count - remaining);
                return new RowCaret(row, column);
            }
        }
    }
}
