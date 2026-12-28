using UILayout;

namespace ZorkML.UILayout
{
    /// <summary>The games that a search found: the title of each, and under it who made it, when, and how it's rated.</summary>
    public class FoundGameList : SwipeList
    {
        private const float Spacing = 4;

        private readonly List<Row> rows = [];
        private readonly UIFont detailFont;
        private readonly UIColor detailColor;

        // what the rows' texts were cut to
        private float fittedWidth = -1;

        public FoundGameList()
        {
            UITheme theme = Layout.Current.Theme;

            detailFont = theme.SmallFont;
            detailColor = theme.MutedText;

            HorizontalAlignment = EHorizontalAlignment.Stretch;
            VerticalAlignment = EVerticalAlignment.Stretch;

            ItemHeight = Font.TextHeight + detailFont.TextHeight + (Spacing * 2);
            ItemYOffset = Spacing;
            ItemXOffset = 6;

            Items = rows;
        }

        private class Row(IfdbGame game)
        {
            public IfdbGame Game { get; } = game;

            /// <summary>Its texts as they're drawn, or null if they haven't been cut to the width yet.</summary>
            public (string Title, string Details)? Fitted { get; set; }
        }

        /// <summary>The one that's selected, or null.</summary>
        public IfdbGame? Selected => LastSelectedItem >= 0 && LastSelectedItem < rows.Count ? rows[LastSelectedItem].Game : null;

        /// <summary>A rating as text, such as "4.5 of 5 (120 ratings)".</summary>
        public static string RatingOf(IfdbGame game) => game.Rating is double rating
            ? $"{rating:0.0} of 5 ({game.RatingCount} {(game.RatingCount == 1 ? "rating" : "ratings")})"
            : "Not rated";

        public void Clear()
        {
            rows.Clear();

            LastSelectedItem = -1;

            // from the top again
            Items = rows;
        }

        /// <summary>Adds the games that aren't in the list yet.</summary>
        public void Add(IEnumerable<IfdbGame> games)
        {
            HashSet<string> known = [.. rows.Select(row => row.Game.Id)];

            rows.AddRange(games.Where(game => known.Add(game.Id)).Select(game => new Row(game)));

            ItemsChanged();
        }

        public override void DrawItemContents(int item, float x, float y)
        {
            float width = ContentBounds.Right - ItemXOffset - x;

            if (width != fittedWidth)
            {
                fittedWidth = width;

                rows.ForEach(row => row.Fitted = null);
            }

            Row row = rows[item];

            row.Fitted ??= (Fit(row.Game.Title, Font, width), Fit(DetailsOf(row.Game), detailFont, width));

            (string title, string details) = row.Fitted.Value;

            Layout.Current.GraphicsContext.DrawText(title, Font, x, y, TextColor);
            Layout.Current.GraphicsContext.DrawText(details, detailFont, x, y + Font.TextHeight, detailColor);
        }

        private static string DetailsOf(IfdbGame game)
        {
            string[] parts = [game.Rating is double rating ? $"{rating:0.0}" : "", game.Year, game.Author];

            return string.Join("  -  ", parts.Where(part => part.Length > 0));
        }

        private static string Fit(string text, UIFont font, float width)
        {
            string fitted = text;

            for (int length = text.Length - 1; length > 0; length--)
            {
                font.MeasureString(fitted, out float fittedWidth, out _);

                if (fittedWidth <= width)
                {
                    break;
                }

                fitted = text[..length].TrimEnd() + "...";
            }

            return fitted;
        }
    }
}
