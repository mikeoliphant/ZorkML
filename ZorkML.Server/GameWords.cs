namespace ZorkML.Server
{
    /// <summary>
    /// The words the game has used, as a help for the recognizer: names that the game made up are what it gets wrong. The
    /// game's own dictionary won't do for that, as early games only have the first 6 letters.
    /// </summary>
    public class GameWords
    {
        private const string Examples =
            "Playing a text adventure. North. Take the lamp. Examine it. Go southwest. Open the door. Inventory. Where am I?";

        // more than this doesn't fit in the prompt, where a made-up name takes more room than other words
        private const int MaxNames = 30;
        private const int MaxWords = 50;

        // how different a name can sound from what was heard, and how many words it can have been heard as ("knit fall")
        private const float MaxDifference = 0.22f;
        private const int MaxWordsPerName = 3;

        private const int MinLength = 3;

        private readonly GameDictionary dictionary;
        private readonly Func<string, bool> isEnglish;

        // words the game has printed, the latest last
        private readonly List<string> seen = [];
        private readonly List<string> seenNames = [];

        // the names in the dictionary, printed yet or not
        private readonly string[] names;

        /// <param name="isEnglish">Whether something is a usual word, and not a name. If that's never known, there are no
        /// names.</param>
        public GameWords(GameDictionary dictionary, Func<string, bool> isEnglish)
        {
            this.dictionary = dictionary;
            this.isEnglish = isEnglish;

            names = [.. dictionary.Words.Where(word => word.Length >= MinLength && !isEnglish(word))];
        }

        /// <summary>Takes in the words of some text that the game printed.</summary>
        public void Add(string text)
        {
            foreach (string word in SplitWords(text))
            {
                if (word.Length < MinLength || !dictionary.Knows(word))
                {
                    continue;
                }

                List<string> list = isEnglish(word) ? seen : seenNames;

                list.Remove(word);
                list.Add(word);
            }
        }

        /// <summary>
        /// Text for the recognizer to go on from. It takes over the style, short sentences, and the words.
        /// </summary>
        public string Prompt
        {
            get
            {
                List<string> latestNames = [.. seenNames.TakeLast(MaxNames)];

                // if it's too long after all, the recognizer drops the start
                IEnumerable<string> words = seen.TakeLast(MaxWords - latestNames.Count).Concat(latestNames);

                return $"{Examples} Words in the game: {string.Join(", ", words)}.";
            }
        }

        /// <summary>
        /// Replaces what the game doesn't know in a line by the names that sound like it, or by the two words it's made
        /// of. Only for a line that the game
        /// doesn't understand, and the result may be another one.
        /// </summary>
        /// <returns>The new line, or nothing if there's something in it that sounds like no name.</returns>
        public string? Correct(string line)
        {
            List<string> words = [.. SplitWords(line).SelectMany(SplitCompound)];

            while (words.FindIndex(word => !dictionary.Knows(word)) is int unknown and >= 0)
            {
                (int Start, int Count, string Name, float Difference) best = (0, 0, "", MaxDifference);

                for (int count = 1; count <= MaxWordsPerName; count++)
                {
                    for (int start = Math.Max(0, unknown - count + 1); start <= unknown && start + count <= words.Count; start++)
                    {
                        string heard = string.Concat(words.GetRange(start, count));

                        // Usual words are heard right, so they're only taken for a name that the player has seen. Others in
                        // the dictionary may be no names at all, but words cut off: "gargoy" for "garage".
                        bool isUsual = words.GetRange(start, count).All(isEnglish);

                        // those that were printed come first, as they're spelled in full
                        foreach (string name in isUsual ? seenNames : seenNames.Concat(names))
                        {
                            float difference = SoundMatch.Difference(heard, name);

                            if (difference < best.Difference)
                            {
                                best = (start, count, name, difference);
                            }
                        }
                    }
                }

                if (best.Count == 0)
                {
                    return null;
                }

                words.RemoveRange(best.Start, best.Count);
                words.Insert(best.Start, best.Name);
            }

            string corrected = string.Join(" ", words);

            return corrected == line ? null : corrected;
        }

        /// <summary>
        /// One word or two is up to the recognizer: "spellbook" for a game that knows "spell" and "book".
        /// </summary>
        private IEnumerable<string> SplitCompound(string word)
        {
            if (!dictionary.Knows(word))
            {
                for (int i = MinLength; i <= word.Length - MinLength; i++)
                {
                    if (dictionary.Knows(word[..i]) && dictionary.Knows(word[i..]))
                    {
                        return [word[..i], word[i..]];
                    }
                }
            }

            return [word];
        }

        /// <summary>The words in a text, in lower case, without numbers and the like.</summary>
        public static IEnumerable<string> SplitWords(string text)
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
