using UILayout;

namespace ZorkML.UILayout
{
    /// <summary>
    /// Shows the game's upper window (<see cref="ZGame.UpperWindow"/>): lines of a fixed grid, in a monospaced font
    /// so that the game's columns line up. As high as its lines, and nothing when there are none.
    /// </summary>
    public class UpperWindowView : UIElement
    {
        private string[] lines = [];

        public UpperWindowView(UIFont font)
        {
            TextFont = font;
        }

        public UIFont TextFont { get; }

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

            InvalidateVisual();

            return resized;
        }

        private float LineHeight
        {
            get
            {
                TextFont.MeasureString("Ag", out _, out float height);

                return height;
            }
        }

        protected override void GetContentSize(out float width, out float height)
        {
            width = 0;
            height = lines.Length * LineHeight;
        }

        protected override void DrawContents()
        {
            base.DrawContents();

            float lineHeight = LineHeight;
            float y = ContentBounds.Y;

            foreach (string line in lines)
            {
                Layout.Current.GraphicsContext.DrawText(line, TextFont, ContentBounds.X, y, TextColor);

                y += lineHeight;
            }
        }
    }
}
