using System.Text.RegularExpressions;
using UILayout;

namespace ZorkML.UILayout
{
    /// <summary>
    /// Shows the game's upper window (ZGame.UpperWindow): lines of a fixed grid, in a monospaced font
    /// so that the game's columns line up. As high as its lines, and nothing when there are none.
    /// </summary>
    /// <remarks>
    /// Where the grid doesn't fit, it's in the small font. Where that doesn't fit either, as on a phone, the wide gaps in the
    /// lines are closed: the first part is at the left, and the rest at the right. A line that's still too long ends with
    /// "...", and can be dragged to see the rest.
    /// </remarks>
    public class UpperWindowView : UIElement
    {
        /// <summary>The grid's width, as games are told.</summary>
        private const int GridColumns = 80;

        // what's between the parts of a line
        private static readonly Regex Gap = new(" {2,}");

        private const string SmallGap = "  ";
        private const string Ellipsis = "...";

        private readonly UIFont normalFont;
        private readonly UIFont smallFont;

        private string[] lines = [];

        // what's drawn: the lines as they fit in this width, from this column on
        private string[] fitted = [];
        private float fittedWidth = -1;
        private UIFont font;
        private int firstColumn;
        private int maxFirstColumn;

        // where a drag started
        private float startX;
        private int startColumn;

        public UpperWindowView(UIFont normalFont, UIFont smallFont)
        {
            this.normalFont = normalFont;
            this.smallFont = smallFont;

            font = normalFont;
            ClipToBounds = true;
        }

        public UIColor TextColor { get; set; } = Layout.Current.Theme.Text;

        /// <summary>
        /// Shows new lines. Returns true if the number of lines changed, so the screen needs laying out again.
        /// </summary>
        public bool SetLines(string[] newLines)
        {
            if (newLines.SequenceEqual(lines))
            {
                return false;
            }

            bool resized = newLines.Length != lines.Length;

            lines = newLines;
            Visible = lines.Length > 0;

            ShowFrom(0);

            return resized;
        }

        // the same with either font, so that nothing below moves
        private float LineHeight => HeightOf(normalFont);

        protected override void GetContentSize(out float width, out float height)
        {
            width = 0;
            height = lines.Length * LineHeight;
        }

        protected override void DrawContents()
        {
            base.DrawContents();

            if (ContentBounds.Width != fittedWidth)
            {
                Fit();
            }

            float lineHeight = LineHeight;
            float y = ContentBounds.Y + (lineHeight - HeightOf(font)) / 2;

            foreach (string line in fitted)
            {
                Layout.Current.GraphicsContext.DrawText(line, font, ContentBounds.X, y, TextColor);

                y += lineHeight;
            }
        }

        /// <summary>Drags lines that are too long.</summary>
        public override bool HandleTouch(in Touch touch)
        {
            switch (touch.TouchState)
            {
                case ETouchState.Pressed when maxFirstColumn > 0:
                    CaptureTouch(touch);

                    startX = touch.Position.X;
                    startColumn = firstColumn;
                    return true;

                case ETouchState.Moved when HaveTouchCapture && touch.TouchID == CapturedTouchID:
                    int moved = (int)MathF.Round((startX - touch.Position.X) / ColumnWidth(font));
                    int column = Math.Clamp(startColumn + moved, 0, maxFirstColumn);

                    if (column != firstColumn)
                    {
                        ShowFrom(column);
                    }

                    return true;

                case ETouchState.Released or ETouchState.Invalid when HaveTouchCapture:
                    ReleaseTouch();
                    return true;
            }

            return base.HandleTouch(touch);
        }

        private void ShowFrom(int column)
        {
            firstColumn = column;
            fittedWidth = -1;

            InvalidateVisual();
        }

        private void Fit()
        {
            fittedWidth = ContentBounds.Width;

            font = ColumnsIn(normalFont) >= GridColumns ? normalFont : smallFont;

            int columns = ColumnsIn(font);

            if (columns >= GridColumns)
            {
                fitted = lines;
                firstColumn = 0;
                maxFirstColumn = 0;

                return;
            }

            string[] closed = [.. lines.Select(line => CloseGaps(line, columns))];

            maxFirstColumn = Math.Max(0, closed.Max(line => line.Length) - columns);
            firstColumn = Math.Min(firstColumn, maxFirstColumn);

            fitted = [.. closed.Select(line => Cut(line, firstColumn, columns))];
        }

        /// <summary>A line without its wide gaps, but for one that puts all after the first part at the right.</summary>
        private static string CloseGaps(string line, int columns)
        {
            string[] parts = Gap.Split(line.Trim());
            string right = string.Join(SmallGap, parts.Skip(1));

            if (right.Length == 0)
            {
                return parts[0];
            }

            return parts[0].PadRight(Math.Max(parts[0].Length + SmallGap.Length, columns - right.Length)) + right;
        }

        private static string Cut(string line, int start, int columns)
        {
            string rest = line[Math.Min(start, line.Length)..];

            if (rest.Length <= columns)
            {
                return rest;
            }

            return rest[..Math.Max(0, columns - Ellipsis.Length)] + Ellipsis;
        }

        private int ColumnsIn(UIFont font) => (int)(ContentBounds.Width / ColumnWidth(font));

        // of many, as one may be rounded
        private static float ColumnWidth(UIFont font)
        {
            font.MeasureString(new string('0', GridColumns), out float width, out _);

            return width / GridColumns;
        }

        private static float HeightOf(UIFont font)
        {
            font.MeasureString("Ag", out _, out float height);

            return height;
        }
    }
}
