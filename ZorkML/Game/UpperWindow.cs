namespace ZorkML
{
    /// <summary>
    /// The Z-machine's upper window (window 1): a fixed grid of characters at the top of the screen that the game
    /// draws in with cursor moves, such as its own status line (V4+) or a boxed quotation. It's kept as text so that
    /// front ends can show it.
    /// </summary>
    /// <remarks>
    /// Cursor positions are 1-based, as the game gives them (ZLR passes <c>set_cursor</c> through as is, and our
    /// font is one unit per character). Text written past the right edge is dropped. Below the bottom, a real screen shows it over
    /// the lower window: Inform 6 menus are often longer than their window, and a status line can come after the window was
    /// removed. Here it makes the window taller, until a command goes by without the game drawing it again.
    /// </remarks>
    internal class UpperWindow
    {
        /// <summary>As far down as text is taken: games are told of a screen that's much higher.</summary>
        private const int MaxRows = 60;

        private readonly int width;
        private readonly List<char[]> rows = [];

        private int cursorX = 1;
        private int cursorY = 1;

        // the height the game gave it; any rows after that are text drawn below the bottom
        private int height;

        // the last row drawn in since the last command
        private int lastDrawnRow;

        public UpperWindow(int width)
        {
            this.width = width;
        }

        public int CursorX => cursorX;

        public int CursorY => cursorY;

        /// <summary>
        /// To be called when the game waits for a command: what it had drawn below the bottom before, and not again since, is gone.
        /// </summary>
        public void EndTurn()
        {
            int kept = Math.Max(height, lastDrawnRow);

            if (rows.Count > kept)
            {
                rows.RemoveRange(kept, rows.Count - kept);
            }

            lastDrawnRow = 0;
        }

        /// <summary>Sets the height in lines (0 to remove it), keeping what's drawn in the lines that remain.</summary>
        public void Split(int lines)
        {
            lines = Math.Max(0, lines);
            height = lines;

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

            // a blank shows nothing there
            while (c != ' ' && cursorX <= width && cursorY > rows.Count && cursorY <= MaxRows)
            {
                rows.Add(BlankRow());
            }

            if (cursorY <= rows.Count && cursorX <= width)
            {
                rows[cursorY - 1][cursorX - 1] = c;
                lastDrawnRow = Math.Max(lastDrawnRow, cursorY);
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

            height = rows.Count;
            lastDrawnRow = 0;
        }

        private char[] BlankRow()
        {
            char[] row = new char[width];

            Array.Fill(row, ' ');

            return row;
        }
    }
}
