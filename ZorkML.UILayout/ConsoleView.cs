using System.Text;
using UILayout;

namespace ZorkML.UILayout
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
    /// </remarks>
    public class ConsoleView : UIElement, IScrollable
    {
        /// <summary>A stretch of a paragraph's text, in one colour and font.</summary>
        private readonly record struct TextRun(int Start, int Length, UIColor Color, UIFont Font);

        private class Paragraph(string text, TextRun[] runs)
        {
            public string Text { get; } = text;

            /// <summary>Covering the text in order.</summary>
            public TextRun[] Runs { get; } = runs;

            /// <summary>How many lines it wrapped into.</summary>
            public int LineCount { get; set; }
        }

        private readonly record struct Line(Paragraph Paragraph, int Start, int Length);

        private const int WheelLines = 3;

        private readonly List<Paragraph> paragraphs = [];
        private readonly List<Line> lines = [];
        private readonly StringBuilder cleaner = new();

        private float wrapWidth = -1;
        private int topLine;
        private bool followEnd = true;
        private VerticalScrollBar? scrollBar;

        public ConsoleView()
        {
            TextFont = Layout.Current.Theme.Font;
            ClipToBounds = true;

            HorizontalAlignment = EHorizontalAlignment.Stretch;
            VerticalAlignment = EVerticalAlignment.Stretch;

            InputManager input = Layout.Current.InputManager;

            if (!input.MappingExists("PageUp"))
            {
                input.AddMapping("PageUp", new KeyMapping(InputKey.PageUp) { DoRepeat = true });
                input.AddMapping("PageDown", new KeyMapping(InputKey.PageDown) { DoRepeat = true });
            }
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

            Paragraph paragraph = new(text, ClipRuns(runs, text.Length));

            paragraphs.Add(paragraph);

            if (wrapWidth > 0)
            {
                Wrap(paragraph);
            }

            TrimOldest();

            if (followEnd)
            {
                topLine = MaxTopLine;
            }

            Changed();
        }

        /// <summary>Removes all the text.</summary>
        public void Clear()
        {
            paragraphs.Clear();
            lines.Clear();

            topLine = 0;
            followEnd = true;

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

            if (ContentBounds.Width != wrapWidth)
            {
                WrapAll();
            }

            ScrollTo(followEnd ? MaxTopLine : topLine);

            UpdateScrollBar();
        }

        public override bool HandleMouseWheel(int delta)
        {
            ScrollTo(topLine - (delta * WheelLines / 120));

            return true;
        }

        public override void HandleInput(InputManager inputManager)
        {
            base.HandleInput(inputManager);

            if (inputManager.WasPressed("PageUp"))
            {
                ScrollPageBackward();
            }
            else if (inputManager.WasPressed("PageDown"))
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

            for (int i = topLine; i < end; i++)
            {
                DrawLine(lines[i], y);

                y += lineHeight;
            }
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

        private void ScrollTo(int line)
        {
            int newTop = Math.Clamp(line, 0, MaxTopLine);

            followEnd = newTop >= MaxTopLine;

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
        }

        private void WrapAll()
        {
            wrapWidth = ContentBounds.Width;
            lines.Clear();

            if (wrapWidth <= 0)
            {
                return;
            }

            foreach (Paragraph paragraph in paragraphs)
            {
                Wrap(paragraph);
            }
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
