namespace ZorkML.Recognition
{
    /// <summary>Cuts text into words, to compare what's said with what's written.</summary>
    public static class WordSplitter
    {
        /// <summary>The words in a text, in lower case, without numbers and the like.</summary>
        public static IEnumerable<string> Split(string text)
        {
            int start = 0;

            for (int i = 0; i <= text.Length; i++)
            {
                if (i < text.Length && (char.IsLetter(text[i]) || text[i] == '\''))
                {
                    continue;
                }

                string word = text[start..i].Trim('\'').ToLowerInvariant();

                start = i + 1;

                if (word.Length > 0)
                {
                    yield return word;
                }
            }
        }
    }
}
