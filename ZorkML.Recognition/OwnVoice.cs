namespace ZorkML.Recognition
{
    /// <summary>Tells the app's own voice, as the microphone hears it, from whoever is talking to it.</summary>
    public static class OwnVoice
    {
        // Fewer words than this in a row may well be in a text by chance: "north"
        private const int MinWordsRead = 3;

        /// <summary>Whether something that was heard is mostly what was being read.</summary>
        /// <param name="spoken">The texts that were read, one after the other.</param>
        public static bool IsHeardIn(string heard, IEnumerable<string> spoken)
        {
            string[] words = [.. WordSplitter.Split(heard)];
            string[] spokenWords = [.. spoken.SelectMany(WordSplitter.Split)];

            bool[] isRead = new bool[words.Length];

            for (int i = 0; i + MinWordsRead <= words.Length; i++)
            {
                if (spokenWords.AsSpan().IndexOf(words.AsSpan(i, MinWordsRead)) >= 0)
                {
                    isRead.AsSpan(i, MinWordsRead).Fill(true);
                }
            }

            int count = isRead.Count(read => read);

            return count > 0 && count * 2 >= words.Length;
        }
    }
}
