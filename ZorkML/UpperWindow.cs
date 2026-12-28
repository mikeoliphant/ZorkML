namespace ZorkML
{
    /// <summary>
    /// The Z-machine's upper window (window 1): a fixed grid of characters at the top of the screen that the game
    /// draws in with cursor moves, such as its own status line (V4+) or a boxed quotation. It's kept as text so that
    /// front ends can show it.
    /// </summary>
    /// <remarks>
    /// Cursor positions are 1-based, as the game gives them (ZLR passes <c>set_cursor</c> through as is, and our
    /// font is one unit per character). Text written past the right edge or below the bottom is dropped.
    /// </remarks>
    internal class UpperWindow
    {
        private readonly int width;
        private readonly List<char[]> rows = [];

        private int cursorX = 1;
        private int cursorY = 1;

        public UpperWindow(int width)
        {
            this.width = width;
        }

        public int CursorX => cursorX;

        public int CursorY => cursorY;

        /// <summary>Sets the height in lines (0 to remove it), keeping what's drawn in the lines that remain.</summary>
        public void Split(int lines)
        {
            lines = Math.Max(0, lines);

            while (rows.Count > lines)
            {
                rows.RemoveAt(rows.Count - 1);
            }

            while (rows.Count < lines)
            {
                rows.Add(BlankRow());
            }

            if (cursorY > Math.Max(1, lines))
            {
                Home();
            }
        }

        public void Erase()
        {
            for (int i = 0; i < rows.Count; i++)
            {
                rows[i] = BlankRow();
            }

            Home();
        }

        /// <summary>Erases from the cursor to the end of its line; the cursor stays where it is.</summary>
        public void EraseLine()
        {
            if (cursorY > rows.Count)
            {
                return;
            }

            Array.Fill(rows[cursorY - 1], ' ', Math.Min(cursorX - 1, width), Math.Max(0, width - cursorX + 1));
        }

        public void MoveCursor(int x, int y)
        {
            cursorX = Math.Max(1, x);
            cursorY = Math.Max(1, y);
        }

        public void Home() => MoveCursor(1, 1);

        public void Put(char c)
        {
            if (c == '\n')
            {
                cursorX = 1;
                cursorY++;

                return;
            }

            if (c == '\r')
            {
                return;
            }

            if (cursorY <= rows.Count && cursorX <= width)
            {
                rows[cursorY - 1][cursorX - 1] = c;
            }

            cursorX++;
        }

        public void Put(string text)
        {
            foreach (char c in text)
            {
                Put(c);
            }
        }

        /// <summary>
        /// The window's lines, with trailing spaces trimmed; an empty array when there's no upper window, or nothing
        /// is drawn in it.
        /// </summary>
        public string[] Lines()
        {
            string[] lines = rows.Select(row => new string(row).TrimEnd()).ToArray();

            return lines.All(line => line.Length == 0) ? [] : lines;
        }

        /// <summary>All of its lines, also blank ones, for <see cref="Restore"/>.</summary>
        public string[] Keep() => [.. rows.Select(row => new string(row).TrimEnd())];

        /// <summary>Makes it as high as it was, with what was in it.</summary>
        public void Restore(IReadOnlyList<string> lines)
        {
            rows.Clear();
            rows.AddRange(lines.Select(line => line.PadRight(width)[..width].ToCharArray()));
        }

        private char[] BlankRow()
        {
            char[] row = new char[width];

            Array.Fill(row, ' ');

            return row;
        }
    }
}
