namespace ZorkML.UILayout
{
    /// <summary>
    /// The lines the player has entered, to step through with up and down, as in a shell. Stepping back from the
    /// line being typed keeps it, and stepping forward past the newest entry brings it back.
    /// </summary>
    public class CommandHistory
    {
        private readonly List<string> entries = [];

        // where stepping has got to: entries.Count is the line being typed, not an entry
        private int position;
        private string draft = "";

        /// <summary>The oldest entries are dropped beyond this many.</summary>
        public int MaxEntries { get; set; } = 200;

        /// <summary>
        /// Adds an entered line, and starts stepping again from the newest. A line the same as the newest entry
        /// isn't added again.
        /// </summary>
        public void Add(string line)
        {
            if (entries.Count == 0 || entries[^1] != line)
            {
                entries.Add(line);

                if (entries.Count > MaxEntries)
                {
                    entries.RemoveAt(0);
                }
            }

            position = entries.Count;
            draft = "";
        }

        /// <summary>
        /// The entry before the current one, or null if there's none. <paramref name="currentText"/> is what's in the
        /// box now: kept, when stepping back from the line being typed.
        /// </summary>
        public string? Previous(string currentText)
        {
            if (position == 0)
            {
                return null;
            }

            if (position == entries.Count)
            {
                draft = currentText;
            }

            position--;

            return entries[position];
        }

        /// <summary>The entry after the current one, the line being typed after the newest, or null if there's none.</summary>
        public string? Next()
        {
            if (position >= entries.Count)
            {
                return null;
            }

            position++;

            return (position == entries.Count) ? draft : entries[position];
        }
    }
}
