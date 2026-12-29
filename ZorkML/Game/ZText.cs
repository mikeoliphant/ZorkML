using System.Text;

namespace ZorkML
{
    /// <summary>
    /// Z-machine text styles (set_text_style), which can be combined.
    /// </summary>
    [Flags]
    public enum ZTextStyle
    {
        Roman = 0,
        Reverse = 1,
        Bold = 2,
        Italic = 4,
        FixedPitch = 8,
    }

    /// <summary>A stretch of a <see cref="ZText"/> in one style.</summary>
    public readonly record struct ZTextRun(int Start, int Length, ZTextStyle Style);

    /// <summary>
    /// Text the game printed, with its styles: the plain <see cref="Text"/>, and <see cref="Runs"/> that cover it in
    /// order. Code that only needs the words uses <see cref="Text"/> (also what <see cref="ToString"/> gives); a front
    /// end can draw the runs.
    /// </summary>
    public class ZText
    {
        private readonly ZTextRun[] runs;

        /// <param name="runs">Runs covering the text in order, with no gaps or overlaps.</param>
        public ZText(string text, IEnumerable<ZTextRun> runs)
        {
            Text = text;
            this.runs = runs.ToArray();
        }

        public static ZText Empty { get; } = Plain("");

        public string Text { get; }

        public IReadOnlyList<ZTextRun> Runs => runs;

        /// <summary>Unstyled text.</summary>
        public static ZText Plain(string text) =>
            new(text, text.Length > 0 ? [new ZTextRun(0, text.Length, ZTextStyle.Roman)] : []);

        /// <summary>A copy with a style added to part of the text.</summary>
        public ZText WithStyle(int start, int length, ZTextStyle style)
        {
            ZTextStyle[] styles = CharStyles();

            for (int i = start; i < start + length; i++)
            {
                styles[i] |= style;
            }

            return FromCharStyles(Text, styles);
        }

        /// <summary>A copy with unstyled text added at the end.</summary>
        public ZText Append(string text)
        {
            if (text.Length == 0)
            {
                return this;
            }

            return new ZText(Text + text, [.. runs, new ZTextRun(Text.Length, text.Length, ZTextStyle.Roman)]);
        }

        /// <summary>A copy with other text added at the end, each in its own styles.</summary>
        public ZText Append(ZText other) =>
            new(Text + other.Text, [.. runs, .. other.runs.Select(run => run with { Start = run.Start + Text.Length })]);

        /// <summary>A copy without the white space at the start and the end.</summary>
        public ZText Trim()
        {
            int start = Text.Length - Text.TrimStart().Length;
            string trimmed = Text.Trim();

            return FromCharStyles(trimmed, trimmed.Length > 0 ? CharStyles()[start..(start + trimmed.Length)] : []);
        }

        public override string ToString() => Text;

        /// <summary>
        /// Normalizes line endings, and drops the trailing ">" prompt the game prints before reading a command,
        /// keeping the styles of what's left.
        /// </summary>
        internal ZText WithoutPrompt()
        {
            string raw = Text;
            ZTextStyle[] styles = CharStyles();
            StringBuilder cleaned = new(raw.Length);
            List<ZTextStyle> cleanedStyles = new(raw.Length);

            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];

                if (c == '\r')
                {
                    if (i + 1 < raw.Length && raw[i + 1] == '\n')
                    {
                        continue;
                    }

                    c = '\n';
                }

                cleaned.Append(c);
                cleanedStyles.Add(styles[i]);
            }

            int length = TrimmedLength(cleaned, cleaned.Length);

            if (length > 0 && cleaned[length - 1] == '>')
            {
                length = TrimmedLength(cleaned, length - 1);
            }

            return ZText.FromCharStyles(cleaned.ToString(0, length), cleanedStyles);
        }

        // the length without trailing white space
        private static int TrimmedLength(StringBuilder text, int length)
        {
            while (length > 0 && char.IsWhiteSpace(text[length - 1]))
            {
                length--;
            }

            return length;
        }

        /// <summary>The style of each character.</summary>
        internal ZTextStyle[] CharStyles()
        {
            ZTextStyle[] styles = new ZTextStyle[Text.Length];

            foreach (ZTextRun run in runs)
            {
                Array.Fill(styles, run.Style, run.Start, run.Length);
            }

            return styles;
        }

        /// <summary>Text from a style per character, joining neighbours in the same style into runs.</summary>
        internal static ZText FromCharStyles(string text, IReadOnlyList<ZTextStyle> styles)
        {
            List<ZTextRun> runs = [];
            int start = 0;

            for (int i = 1; i <= text.Length; i++)
            {
                if (i == text.Length || styles[i] != styles[start])
                {
                    runs.Add(new ZTextRun(start, i - start, styles[start]));

                    start = i;
                }
            }

            return new ZText(text, runs);
        }

        /// <summary>
        /// Builds a <see cref="ZText"/> as it's printed: text is appended in the current style, which can change at
        /// any point.
        /// </summary>
        internal class Builder
        {
            private readonly StringBuilder text = new();
            private readonly List<ZTextRun> runs = [];
            private int runStart;

            public ZTextStyle Style { get; private set; }

            public void Append(char ch) => text.Append(ch);

            public void Append(string str) => text.Append(str);

            /// <summary>
            /// Changes the style for what comes next. Roman turns every style off; others are added to the current
            /// ones, as the Z-machine standard (1.1) says.
            /// </summary>
            public void SetStyle(ZTextStyle style)
            {
                EndRun();

                Style = (style == ZTextStyle.Roman) ? ZTextStyle.Roman : Style | style;
            }

            /// <summary>Returns the text so far, and starts again empty (keeping the current style).</summary>
            public ZText Take()
            {
                EndRun();

                ZText result = new(text.ToString(), runs);

                text.Clear();
                runs.Clear();
                runStart = 0;

                return result;
            }

            private void EndRun()
            {
                if (text.Length > runStart)
                {
                    runs.Add(new ZTextRun(runStart, text.Length - runStart, Style));

                    runStart = text.Length;
                }
            }
        }
    }
}
