using System.Numerics;
using System.Text;
using UILayout;

namespace ZorkML.UI
{
    /// <summary>
    /// Scrolling text, word-wrapped to the view's width, as in a console: text is added at the end, and the view
    /// follows it unless the player has scrolled back.
    /// </summary>
    /// <remarks>
    /// Text is kept as paragraphs (one per <see cref="AddText(string, UIColor)"/>), each wrapped into lines that are
    /// slices of its text, so drawing allocates nothing. Everything is wrapped again only when the width changes;
    /// added text wraps only itself. Only the lines in view are drawn. A paragraph can mix colours and fonts (bold,
    /// italic): each run is measured and drawn in its own font, and lines are as high as <see cref="TextFont"/>'s.
    /// <para>
    /// Text the player hasn't had the chance to read never scrolls off the top: when more is added than fits, the view
    /// stops at a screenful, with <see cref="PauseText"/> on its last line (<see cref="IsPaused"/>), until
    /// <see cref="Continue"/>. <see cref="MarkRead"/> says that everything so far has been read.
    /// </para>
    /// <para>
    /// It scrolls with the mouse wheel, and by dragging it with the middle button. With the left one, or a finger, dragging scrolls
    /// (<see cref="ScrollsByDragging"/>) or selects text to copy (<see cref="SelectsText"/>).
    /// </para>
    /// </remarks>
    public class ConsoleView : UIElement, IScrollable
    {
        /// <summary>A stretch of a paragraph's text, in one colour and font.</summary>
        private readonly record struct TextRun(int Start, int Length, UIColor Color, UIFont Font);

        private class Paragraph(int number, string text, TextRun[] runs)
        {
            /// <summary>Counts up: paragraphs further down have higher ones.</summary>
            public int Number { get; } = number;

            public string Text { get; } = text;

            /// <summary>Covering the text in order.</summary>
            public TextRun[] Runs { get; } = runs;

            /// <summary>How many lines it wrapped into.</summary>
            public int LineCount { get; set; }
        }

        private readonly record struct Line(Paragraph Paragraph, int Start, int Length);

        /// <summary>A place between two characters.</summary>
        private readonly record struct TextPlace(Paragraph Paragraph, int Offset);

        private const int WheelLines = 3;

        // a view with fewer lines than this never pauses: there'd be next to nothing on each page
        private const int MinLinesToPause = 4;

        private readonly List<Paragraph> paragraphs = [];
        private readonly List<Line> lines = [];
        private readonly StringBuilder cleaner = new();

        private float wrapWidth = -1;
        private int topLine;

        // the first line that may not have been read: following the end doesn't scroll past it
        private int unreadLine;

        private bool followEnd = true;
        private VerticalScrollBar? scrollBar;

        // the text after everything added (SetTail), with its lines kept last in the list
        private Paragraph? tail;
        private int tailCursor = -1;
        private float blinkSecs;

        // how far it was dragged that hasn't been scrolled yet
        private float dragged;
        private float lastDragY;

        // a finger is never quite still
        private const float MaxTapDistance = 8;

        private Vector2 pressedAt;
        private bool isTap;

        private bool isMiddleDragging;
        private bool wasMiddleDown;

        // the selected text is between these, in either order
        private TextPlace? selectionStart;
        private TextPlace? selectionEnd;

        // past the top or bottom, selecting scrolls a line each time this has gone by
        private const float SelectScrollSecs = 0.05f;

        private bool hadSelection;
        private float selectScrollWait;

        private int nextNumber;

        public ConsoleView()
        {
            TextFont = Layout.Current.Theme.Font;
            ClipToBounds = true;

            HorizontalAlignment = EHorizontalAlignment.Stretch;
            VerticalAlignment = EVerticalAlignment.Stretch;
        }

        /// <summary>
        /// The font, for text added without one of its own, and for the line height. Set it before adding text: text
        /// already added keeps the font it had.
        /// </summary>
        public UIFont TextFont { get; set; }

        /// <summary>The oldest paragraphs are dropped beyond this many.</summary>
        public int MaxParagraphs { get; set; } = 2000;

        private float LineHeight
        {
            get
            {
                TextFont.MeasureString("Ag", out _, out float height);

                return height;
            }
        }

        /// <summary>How many whole lines fit in the view (at least one).</summary>
        private int VisibleLines => Math.Max(1, (int)(ContentBounds.Height / LineHeight));

        private int MaxTopLine => Math.Max(0, lines.Count - VisibleLines);

        /// <summary>How many lines there are without the tail's, which are last.</summary>
        private int AddedLines => lines.Count - (tail?.LineCount ?? 0);

        /// <summary>The top line when following the end: as far as it goes without passing unread text.</summary>
        private int FollowTopLine => IsPaused ? unreadLine : MaxTopLine;

        /// <summary>
        /// True while there's more unread text than fits: the view waits for <see cref="Continue"/>, and the tail is
        /// out of sight.
        /// </summary>
        public bool IsPaused => PausesForUnread && VisibleLines >= MinLinesToPause && unreadLine < AddedLines && unreadLine < MaxTopLine;

        /// <summary>Whether it waits when there's more unread text than fits (<see cref="IsPaused"/>). Without that, it always
        /// goes on to the end, for a view that nobody is at.</summary>
        public bool PausesForUnread { get; set; } = true;

        /// <summary>Shown on the view's last line while it's paused.</summary>
        public string PauseText { get; set; } = "Press a key, click, or scroll to continue";

        /// <summary><see cref="PauseText"/>'s colour.</summary>
        public UIColor PauseColor { get; set; } = Layout.Current.Theme.Accent;

        /// <summary>
        /// Adds text at the end, as a paragraph of its own: wrapped at spaces, with line breaks kept. A trailing line
        /// break is dropped; empty text adds an empty line.
        /// </summary>
        public void AddText(string text, UIColor color) => AddText([new ConsoleSegment(text, color)]);

        /// <summary>
        /// Adds text in several colours or fonts at the end, as one paragraph: the segments run on, and wrap together,
        /// as for <see cref="AddText(string, UIColor)"/>.
        /// </summary>
        public void AddText(IEnumerable<ConsoleSegment> segments)
        {
            Paragraph paragraph = MakeParagraph(segments);

            paragraphs.Add(paragraph);

            // the tail stays last: its lines come off, and go back after the new paragraph's
            RemoveTailLines();

            if (wrapWidth > 0)
            {
                Wrap(paragraph);
            }

            WrapTail();

            TrimOldest();

            if (followEnd)
            {
                topLine = FollowTopLine;
            }

            Changed();
        }

        /// <summary>
        /// Sets the text that ends the view, after everything added, such as an input line being typed: it's replaced
        /// by the next call, not added to. Null removes it.
        /// </summary>
        /// <param name="cursor">Where to show a blinking cursor, as an index into the segments' text taken together;
        /// -1 for none.</param>
        public void SetTail(IEnumerable<ConsoleSegment>? segments, int cursor = -1)
        {
            RemoveTailLines();

            tail = (segments == null) ? null : MakeParagraph(segments);
            tailCursor = cursor;
            blinkSecs = 0;

            WrapTail();

            if (followEnd)
            {
                topLine = FollowTopLine;
            }

            Changed();
        }

        /// <summary>Everything added so far has been read, as when the player types: it can scroll off.</summary>
        public void MarkRead() => unreadLine = AddedLines;

        /// <summary>
        /// Shows the next screenful while paused, or goes back to the current one if the player has scrolled back
        /// from it.
        /// </summary>
        public void Continue()
        {
            if (!IsPaused)
            {
                return;
            }

            if (topLine >= unreadLine)
            {
                // the last line had the pause text
                unreadLine += VisibleLines - 1;
            }

            SetTopLine(FollowTopLine);

            Changed();
        }

        /// <summary>Scrolls to the end (and follows it again), as when the player types.</summary>
        public void ScrollToEnd() => ScrollTo(MaxTopLine);

        /// <summary>The cursor's colour.</summary>
        public UIColor CursorColor { get; set; } = Layout.Current.Theme.Text;

        private Paragraph MakeParagraph(IEnumerable<ConsoleSegment> segments)
        {
            cleaner.Clear();

            List<TextRun> runs = [];

            foreach (ConsoleSegment segment in segments)
            {
                UIFont font = segment.Font ?? TextFont;
                int start = cleaner.Length;

                Clean(segment.Text, font);

                if (cleaner.Length > start)
                {
                    runs.Add(new TextRun(start, cleaner.Length - start, segment.Color, font));
                }
            }

            // a trailing line break would add an empty line
            while (cleaner.Length > 0 && cleaner[^1] == '\n')
            {
                cleaner.Length--;
            }

            string text = cleaner.ToString();

            return new Paragraph(nextNumber++, text, ClipRuns(runs, text.Length));
        }

        // The tail's lines are always the last in the list
        private void RemoveTailLines()
        {
            if (tail == null || tail.LineCount == 0)
            {
                return;
            }

            lines.RemoveRange(lines.Count - tail.LineCount, tail.LineCount);
            tail.LineCount = 0;
        }

        private void WrapTail()
        {
            if (tail != null && wrapWidth > 0)
            {
                Wrap(tail);
            }
        }

        /// <summary>Removes all the text added (the tail stays).</summary>
        public void Clear()
        {
            paragraphs.Clear();
            lines.Clear();

            if (tail != null)
            {
                tail.LineCount = 0;
            }

            WrapTail();

            topLine = 0;
            unreadLine = 0;
            followEnd = true;

            ClearSelection();

            Changed();
        }

        /// <summary>Changes the colours of all the text there is, keeping the place in it. Others than those given stay.</summary>
        public void ReplaceColors(IReadOnlyDictionary<UIColor, UIColor> newColors)
        {
            foreach (Paragraph paragraph in paragraphs)
            {
                for (int i = 0; i < paragraph.Runs.Length; i++)
                {
                    if (newColors.TryGetValue(paragraph.Runs[i].Color, out UIColor color))
                    {
                        paragraph.Runs[i] = paragraph.Runs[i] with { Color = color };
                    }
                }
            }

            Changed();
        }

        public void SetScrollBar(VerticalScrollBar scrollBar)
        {
            this.scrollBar = scrollBar;

            scrollBar.Scrollable = this;

            UpdateScrollBar();
        }

        public override void UpdateContentLayout()
        {
            base.UpdateContentLayout();

            // with no width (not laid out yet, or minimized) there's nothing to wrap to
            if (ContentBounds.Width > 0 && ContentBounds.Width != wrapWidth)
            {
                WrapAll();
            }

            SetTopLine(followEnd ? FollowTopLine : topLine);

            UpdateScrollBar();
        }

        /// <summary>Whether dragging the text scrolls it, as on a touch screen.</summary>
        public bool ScrollsByDragging { get; set; }

        /// <summary>Whether dragging over the text selects it, as with a mouse, for Ctrl+C to copy. Not with <see cref="ScrollsByDragging"/>.</summary>
        public bool SelectsText { get; set; }

        /// <summary>Called when the text is tapped or clicked, and not dragged, if one of these two is set. A click that ends a
        /// selection isn't one.</summary>
        public Action? TapAction { get; set; }

        public override bool HandleTouch(in Touch touch)
        {
            if (!ScrollsByDragging)
            {
                return SelectsText ? HandleSelecting(touch) : base.HandleTouch(touch);
            }

            switch (touch.TouchState)
            {
                case ETouchState.Pressed:
                    CaptureTouch(touch);

                    lastDragY = touch.Position.Y;
                    dragged = 0;

                    pressedAt = touch.Position;
                    isTap = true;
                    break;

                case ETouchState.Moved:
                    if (HaveTouchCapture && touch.TouchID == CapturedTouchID)
                    {
                        dragged += lastDragY - touch.Position.Y;
                        lastDragY = touch.Position.Y;

                        isTap &= Vector2.Distance(touch.Position, pressedAt) < MaxTapDistance;

                        ScrollDragged();
                    }

                    break;

                case ETouchState.Released:
                case ETouchState.Invalid:
                    if (HaveTouchCapture)
                    {
                        ReleaseTouch();

                        if (isTap && touch.TouchState == ETouchState.Released)
                        {
                            TapAction?.Invoke();
                        }
                    }

                    break;
            }

            return true;
        }

        private bool HandleSelecting(in Touch touch)
        {
            switch (touch.TouchState)
            {
                case ETouchState.Pressed:
                    CaptureTouch(touch);

                    pressedAt = touch.Position;
                    isTap = true;
                    hadSelection = HasSelection;

                    ClearSelection();

                    selectionStart = PlaceAt(touch.Position);
                    break;

                case ETouchState.Moved:
                case ETouchState.Held:
                    if (!HaveTouchCapture)
                    {
                        break;
                    }

                    isTap &= Vector2.Distance(touch.Position, pressedAt) < MaxTapDistance;

                    if (!isTap)
                    {
                        SelectTo(touch.Position);
                    }

                    break;

                case ETouchState.Released:
                case ETouchState.Invalid:
                    if (!HaveTouchCapture)
                    {
                        break;
                    }

                    ReleaseTouch();

                    if (isTap && !hadSelection && touch.TouchState == ETouchState.Released)
                    {
                        TapAction?.Invoke();
                    }

                    break;
            }

            return true;
        }

        private void SelectTo(Vector2 position)
        {
            bool isAbove = position.Y < ContentBounds.Y;
            bool isBelow = position.Y > ContentBounds.Bottom;

            selectScrollWait = isAbove || isBelow ? selectScrollWait + Layout.Current.SecondsElapsed : 0;

            if (selectScrollWait >= SelectScrollSecs)
            {
                selectScrollWait = 0;

                if (isAbove)
                {
                    ScrollBackward();
                }
                else
                {
                    ScrollForward();
                }
            }

            TextPlace? place = PlaceAt(position);

            if (place == selectionEnd)
            {
                return;
            }

            selectionEnd = place;

            InvalidateVisual();
        }

        public bool HasSelection => selectionStart is TextPlace start && selectionEnd is TextPlace end && start != end;

        public void ClearSelection()
        {
            if (HasSelection)
            {
                InvalidateVisual();
            }

            selectionStart = null;
            selectionEnd = null;
        }

        /// <summary>The selected text, with line breaks only where the text has them, and not where it's wrapped. Empty for none.</summary>
        public string GetSelectedText()
        {
            if (!HasSelection)
            {
                return "";
            }

            (TextPlace first, TextPlace last) = OrderedSelection();

            IEnumerable<string> parts = paragraphs
                .Where(paragraph => paragraph.Number >= first.Paragraph.Number && paragraph.Number <= last.Paragraph.Number)
                .Select(paragraph =>
                {
                    int start = paragraph == first.Paragraph ? first.Offset : 0;
                    int end = paragraph == last.Paragraph ? last.Offset : paragraph.Text.Length;

                    return paragraph.Text[start..end];
                });

            return string.Join('\n', parts);
        }

        private (TextPlace First, TextPlace Last) OrderedSelection()
        {
            TextPlace start = selectionStart!.Value;
            TextPlace end = selectionEnd!.Value;

            bool isForward = (start.Paragraph.Number, start.Offset).CompareTo((end.Paragraph.Number, end.Offset)) <= 0;

            return isForward ? (start, end) : (end, start);
        }

        /// <summary>The place in the text that's nearest to a point. Null if there's no text. The tail isn't part of it.</summary>
        private TextPlace? PlaceAt(Vector2 position)
        {
            // the last line has the pause text
            int count = IsPaused ? Math.Min(AddedLines, topLine + VisibleLines - 1) : AddedLines;

            if (count <= 0)
            {
                return null;
            }

            int index = topLine + (int)MathF.Floor((position.Y - ContentBounds.Y) / LineHeight);
            Line line = lines[Math.Clamp(index, 0, count - 1)];
            int end = line.Start + line.Length;

            if (index >= count)
            {
                return new TextPlace(line.Paragraph, end);
            }

            float x = position.X - ContentBounds.X;
            float left = 0;

            for (int i = line.Start; i < end; i++)
            {
                float right = Width(line.Paragraph, line.Start, i + 1);

                if (x < (left + right) / 2)
                {
                    return new TextPlace(line.Paragraph, i);
                }

                left = right;
            }

            return new TextPlace(line.Paragraph, end);
        }

        /// <summary>Dragging with the middle button moves the text along, as with a finger.</summary>
        private void HandleMiddleButton(InputManager inputManager)
        {
            bool isDown = inputManager.IsMouseButtonDown(EMouseButton.Middle);
            float y = inputManager.MousePosition.Y;

            if (isDown && !wasMiddleDown && IsMouseOver)
            {
                isMiddleDragging = true;

                dragged = 0;
                lastDragY = y;
            }

            wasMiddleDown = isDown;
            isMiddleDragging &= isDown;

            if (!isMiddleDragging || y == lastDragY)
            {
                return;
            }

            dragged += lastDragY - y;
            lastDragY = y;

            ScrollDragged();
        }

        private void ScrollDragged()
        {
            float lineHeight = LineHeight;

            while (dragged >= lineHeight)
            {
                ScrollForward();
                dragged -= lineHeight;
            }

            while (dragged <= -lineHeight)
            {
                ScrollBackward();
                dragged += lineHeight;
            }
        }

        public override bool HandleMouseWheel(int delta)
        {
            ScrollTo(topLine - (delta * WheelLines / 120));

            return true;
        }

        public override void HandleInput(InputManager inputManager)
        {
            base.HandleInput(inputManager);

            // the cursor blinks twice a second; redrawn when it turns on or off
            if (tail != null && tailCursor >= 0)
            {
                bool wasOn = CursorOn;

                blinkSecs += Layout.Current.SecondsElapsed;

                if (CursorOn != wasOn)
                {
                    InvalidateVisual();
                }
            }

            HandleMiddleButton(inputManager);

            // Not with the right Alt: Windows reports AltGr as Ctrl+Alt
            if (HasSelection && inputManager.WasPressed("TextCopy") && !inputManager.IsKeyDown(InputKey.RightAlt))
            {
                Layout.Current.SetClipboardText(GetSelectedText());
            }

            if (inputManager.WasPressed("NavPageUp"))
            {
                ScrollPageBackward();
            }
            else if (inputManager.WasPressed("NavPageDown"))
            {
                ScrollPageForward();
            }
        }

        public void ScrollBackward() => ScrollTo(topLine - 1);

        public void ScrollForward() => ScrollTo(topLine + 1);

        public void ScrollPageBackward() => ScrollTo(topLine - Math.Max(1, VisibleLines - 1));

        public void ScrollPageForward() => ScrollTo(topLine + Math.Max(1, VisibleLines - 1));

        public void SetScrollPercent(float scrollPercent) => ScrollTo((int)MathF.Round(scrollPercent * lines.Count));

        protected override void DrawContents()
        {
            base.DrawContents();

            float lineHeight = LineHeight;
            float y = ContentBounds.Y;

            // one line more than fit, partly shown at the bottom (clipped)
            int end = Math.Min(lines.Count, topLine + VisibleLines + 1);

            if (IsPaused)
            {
                // the pause text takes the last whole line
                end = Math.Min(lines.Count, topLine + VisibleLines - 1);

                Layout.Current.GraphicsContext.DrawText(PauseText, TextFont, ContentBounds.X,
                    ContentBounds.Y + (VisibleLines - 1) * lineHeight, PauseColor);
            }

            for (int i = topLine; i < end; i++)
            {
                if (HasSelection)
                {
                    DrawSelection(lines[i], y, lineHeight);
                }

                DrawLine(lines[i], y);

                y += lineHeight;
            }

            if (tail != null && tailCursor >= 0 && CursorOn)
            {
                DrawCursor(lineHeight, end);
            }
        }

        private bool CursorOn => ((int)(blinkSecs * 2)) % 2 == 0;

        /// <summary>Draws the cursor in the tail, after the character before it, if its line is in view.</summary>
        private void DrawCursor(float lineHeight, int endLine)
        {
            int first = lines.Count - tail!.LineCount;

            for (int i = first; i < lines.Count; i++)
            {
                Line line = lines[i];
                int lineEnd = line.Start + line.Length;

                // on the line it falls within (the last line takes anything past the end)
                if (tailCursor > lineEnd && i < lines.Count - 1)
                {
                    continue;
                }

                if (i < topLine || i >= endLine)
                {
                    return;
                }

                int upTo = Math.Clamp(tailCursor, line.Start, lineEnd);
                float x = ContentBounds.X + Width(tail, line.Start, upTo);
                float y = ContentBounds.Y + (i - topLine) * lineHeight;

                RectF rect = new()
                {
                    X = x + 1,
                    Y = y + 2,
                    Width = Math.Max(1, TextFont.TextHeight / 12.0f),
                    Height = lineHeight - 4,
                };

                Layout.Current.GraphicsContext.DrawRectangle(rect, CursorColor);

                return;
            }
        }

        /// <summary>Draws what's behind the selected part of a line, if there is one.</summary>
        private void DrawSelection(Line line, float y, float lineHeight)
        {
            (TextPlace first, TextPlace last) = OrderedSelection();

            Paragraph paragraph = line.Paragraph;

            if (paragraph.Number < first.Paragraph.Number || paragraph.Number > last.Paragraph.Number)
            {
                return;
            }

            int lineEnd = line.Start + line.Length;
            int start = paragraph == first.Paragraph ? Math.Max(first.Offset, line.Start) : line.Start;
            int end = paragraph == last.Paragraph ? Math.Min(last.Offset, lineEnd) : lineEnd;

            if (start > end)
            {
                return;
            }

            float left = Width(paragraph, line.Start, start);
            float right = Width(paragraph, line.Start, end);

            // a line break is seen too, above all on an empty line
            if (paragraph != last.Paragraph || last.Offset > lineEnd)
            {
                right += lineHeight / 4;
            }

            Layout.Current.GraphicsContext.DrawRectangle(new RectF(ContentBounds.X + left, y, right - left, lineHeight),
                Layout.Current.Theme.Active);
        }

        /// <summary>Draws a line, each part of it in its run's colour and font, one after the other.</summary>
        private void DrawLine(Line line, float y)
        {
            string text = line.Paragraph.Text;
            int lineEnd = line.Start + line.Length;
            float x = ContentBounds.X;

            foreach (TextRun run in line.Paragraph.Runs)
            {
                int start = Math.Max(run.Start, line.Start);
                int end = Math.Min(run.Start + run.Length, lineEnd);

                if (start >= end)
                {
                    continue;
                }

                ReadOnlySpan<char> part = text.AsSpan(start, end - start);

                Layout.Current.GraphicsContext.DrawText(part, run.Font, x, y, run.Color);

                run.Font.MeasureString(part, out float width, out _);
                x += width;
            }
        }

        /// <summary>Scrolls for the player: what they scroll past counts as read.</summary>
        private void ScrollTo(int line)
        {
            bool wasPaused = IsPaused;

            unreadLine = Math.Max(unreadLine, Math.Clamp(line, 0, MaxTopLine));

            SetTopLine(line);

            // the pause text goes, even if the top line is the same
            if (IsPaused != wasPaused)
            {
                Changed();
            }
        }

        private void SetTopLine(int line)
        {
            int newTop = Math.Clamp(line, 0, MaxTopLine);

            followEnd = newTop >= FollowTopLine;

            if (newTop == topLine)
            {
                return;
            }

            topLine = newTop;

            Changed();
        }

        // The lines shown changed: redrawn, and the scroll bar moved
        private void Changed()
        {
            UpdateScrollBar();

            InvalidateVisual();
        }

        private void UpdateScrollBar()
        {
            if (scrollBar == null)
            {
                return;
            }

            if (lines.Count <= VisibleLines)
            {
                scrollBar.SetVisiblePercent(1);
                scrollBar.SetScrollPercent(0);

                return;
            }

            scrollBar.SetVisiblePercent((float)VisibleLines / lines.Count);
            scrollBar.SetScrollPercent((float)topLine / lines.Count);
        }

        private void TrimOldest()
        {
            int removedLines = 0;
            int removedParagraphs = paragraphs.Count - MaxParagraphs;

            if (removedParagraphs <= 0)
            {
                return;
            }

            for (int i = 0; i < removedParagraphs; i++)
            {
                removedLines += paragraphs[i].LineCount;
            }

            paragraphs.RemoveRange(0, removedParagraphs);
            lines.RemoveRange(0, Math.Min(removedLines, lines.Count));

            topLine = Math.Max(0, topLine - removedLines);
            unreadLine = Math.Max(0, unreadLine - removedLines);

            // some of it may be gone
            if (HasSelection && OrderedSelection().First.Paragraph.Number < paragraphs[0].Number)
            {
                ClearSelection();
            }
        }

        private void WrapAll()
        {
            // the first unread line is found again by its text, as its number changes
            bool allRead = lines.Count > 0 && unreadLine >= AddedLines;
            Line? unread = (unreadLine < AddedLines) ? lines[unreadLine] : null;

            wrapWidth = ContentBounds.Width;
            lines.Clear();

            if (tail != null)
            {
                tail.LineCount = 0;
            }

            if (wrapWidth <= 0)
            {
                return;
            }

            foreach (Paragraph paragraph in paragraphs)
            {
                Wrap(paragraph);
            }

            if (allRead)
            {
                unreadLine = lines.Count;
            }
            else if (unread is Line line)
            {
                unreadLine = lines.FindLastIndex(l => l.Paragraph == line.Paragraph && l.Start <= line.Start);
            }

            WrapTail();
        }

        /// <summary>Wraps a paragraph to <see cref="wrapWidth"/>, adding its lines at the end.</summary>
        private void Wrap(Paragraph paragraph)
        {
            string text = paragraph.Text;
            int before = lines.Count;
            int hardStart = 0;

            while (true)
            {
                int hardEnd = text.IndexOf('\n', hardStart);

                if (hardEnd < 0)
                {
                    hardEnd = text.Length;
                }

                WrapHardLine(paragraph, hardStart, hardEnd);

                if (hardEnd >= text.Length)
                {
                    break;
                }

                hardStart = hardEnd + 1;
            }

            paragraph.LineCount = lines.Count - before;
        }

        /// <summary>
        /// Wraps the text between two line breaks: as many whole words on a line as fit, and a word wider than a
        /// whole line split where it has to be. Spaces at a wrap are dropped; leading spaces (an indent) are kept.
        /// </summary>
        private void WrapHardLine(Paragraph paragraph, int start, int end)
        {
            string text = paragraph.Text;

            if (start == end)
            {
                lines.Add(new Line(paragraph, start, 0));

                return;
            }

            int lineStart = start;

            while (lineStart < end)
            {
                int lineEnd = lineStart;

                while (lineEnd < end)
                {
                    // the next word, with the spaces before it
                    int next = lineEnd;

                    while (next < end && text[next] == ' ')
                    {
                        next++;
                    }

                    while (next < end && text[next] != ' ')
                    {
                        next++;
                    }

                    if (Width(paragraph, lineStart, next) > wrapWidth)
                    {
                        break;
                    }

                    lineEnd = next;
                }

                if (lineEnd == lineStart)
                {
                    // the first word alone is too wide: as many of its characters as fit, at least one
                    lineEnd = lineStart + 1;

                    while (lineEnd < end && Width(paragraph, lineStart, lineEnd + 1) <= wrapWidth)
                    {
                        lineEnd++;
                    }
                }

                lines.Add(new Line(paragraph, lineStart, lineEnd - lineStart));

                lineStart = lineEnd;

                while (lineStart < end && text[lineStart] == ' ')
                {
                    lineStart++;
                }
            }
        }

        /// <summary>The width of part of a paragraph, each run's part measured in its own font (as it's drawn).</summary>
        private static float Width(Paragraph paragraph, int start, int end)
        {
            float width = 0;

            foreach (TextRun run in paragraph.Runs)
            {
                int partStart = Math.Max(run.Start, start);
                int partEnd = Math.Min(run.Start + run.Length, end);

                if (partStart >= partEnd)
                {
                    continue;
                }

                run.Font.MeasureString(paragraph.Text.AsSpan(partStart, partEnd - partStart), out float partWidth, out _);
                width += partWidth;
            }

            return width;
        }

        /// <summary>
        /// Appends the text to <see cref="cleaner"/> as the font can draw it: line breaks as \n, tabs as spaces, a few
        /// common typographic characters (which models like to write) as plain ones, and anything else the font lacks
        /// as '?'.
        /// </summary>
        private void Clean(string text, UIFont font)
        {
            foreach (char c in text)
            {
                switch (c)
                {
                    case '\r':
                        break;
                    case '\n':
                        cleaner.Append('\n');
                        break;
                    case '\t':
                        cleaner.Append("    ");
                        break;
                    case '‘' or '’':
                        cleaner.Append('\'');
                        break;
                    case '“' or '”':
                        cleaner.Append('"');
                        break;
                    case '–' or '—':
                        cleaner.Append('-');
                        break;
                    case '…':
                        cleaner.Append("...");
                        break;
                    case '→':
                        cleaner.Append("->");
                        break;
                    default:
                        cleaner.Append(font.HasGlyph(c) ? c : '?');
                        break;
                }
            }
        }

        /// <summary>Runs cut back to the text's length (after trailing line breaks were dropped).</summary>
        private static TextRun[] ClipRuns(List<TextRun> runs, int length)
        {
            List<TextRun> clipped = new(runs.Count);

            foreach (TextRun run in runs)
            {
                int end = Math.Min(run.Start + run.Length, length);

                if (end > run.Start)
                {
                    clipped.Add(run with { Length = end - run.Start });
                }
            }

            return [.. clipped];
        }
    }

    /// <summary>Text for <see cref="ConsoleView.AddText(IEnumerable{ConsoleSegment})"/>, in one colour and font.</summary>
    /// <param name="Font">Its font; null for the view's <see cref="ConsoleView.TextFont"/>.</param>
    public readonly record struct ConsoleSegment(string Text, UIColor Color, UIFont? Font = null);
}
