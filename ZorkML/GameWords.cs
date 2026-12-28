using System.Globalization;

namespace ZorkML
{
    /// <summary>
    /// The words the game has used, as a help for the recognizer: names that the game made up are what it gets wrong. The
    /// game's own dictionary won't do for that, as early games only have the first 6 letters.
    /// </summary>
    public class GameWords
    {
        private const string Examples =
            "Playing a text adventure. North. Take the lamp. Examine it. Go southwest. Open the door. Inventory. Save. Restore. Where am I?";

        // more than this doesn't fit in the prompt, where a made-up name takes more room than other words
        private const int MaxNames = 30;
        private const int MaxWords = 50;

        // how different a name can sound from what was heard, and how many words it can have been heard as ("knit fall")
        private const float MaxDifference = 0.22f;
        private const int MaxWordsPerName = 3;

        // the same for a usual word: "shock" for "shack". There are more of those, and so more that sound alike by chance.
        private const float MaxUsualDifference = 0.15f;

        private const int MinLength = 3;

        // what a second command in a line comes after
        private static readonly string[] BetweenCommands = ["then", "and"];

        private readonly GameDictionary dictionary;
        private readonly Func<string, bool> isCommon;

        // words the game has printed, the latest last
        private readonly List<string> seen = [];
        private readonly List<string> seenNames = [];

        // printed yet or not: the player knows what they can try to do
        private readonly string[] verbs;

        /// <param name="isCommon">Whether the recognizer knows a word well. The others are taken for names, and get help.</param>
        public GameWords(GameDictionary dictionary, Func<string, bool> isCommon)
        {
            this.dictionary = dictionary;
            this.isCommon = isCommon;

            verbs = [.. dictionary.Verbs.Where(word => word.Length >= MinLength)];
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

                List<string> list = isCommon(word) ? seen : seenNames;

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
        /// Replaces what the game doesn't know in a line by the names that sound like it, by other words that sound very much like
        /// it, or by the two words it's made of. Names and things are only taken if the game has printed them: others would give
        /// away what the player hasn't found yet. Verbs are taken in any case, where a command starts. Only for a line that the
        /// game doesn't understand, and the result may be another one.
        /// </summary>
        /// <param name="changes">What was replaced, with how different it sounds, to show to a developer.</param>
        /// <returns>The new line, or nothing if there's something in it that sounds like none of them.</returns>
        public string? Correct(string line, out string changes)
        {
            List<string> replaced = [];

            changes = "";

            List<string> words = [.. SplitWords(line).SelectMany(SplitCompound)];

            while (words.FindIndex(word => !dictionary.Knows(word)) is int unknown and >= 0)
            {
                (int Start, int Count, string Name, float Difference) best = (0, 0, "", MaxDifference);

                for (int count = 1; count <= MaxWordsPerName; count++)
                {
                    for (int start = Math.Max(0, unknown - count + 1); start <= unknown && start + count <= words.Count; start++)
                    {
                        string heard = string.Concat(words.GetRange(start, count));

                        foreach (string name in seenNames)
                        {
                            float difference = SoundMatch.Difference(heard, name);

                            if (difference < best.Difference)
                            {
                                best = (start, count, name, difference);
                            }
                        }

                        bool isStart = start == 0 || BetweenCommands.Contains(words[start - 1]);

                        // of two that are as much alike, the one printed last, and verbs only after those
                        foreach (string word in Enumerable.Reverse(seen).Concat(isStart ? verbs : []))
                        {
                            float difference = SoundMatch.Difference(heard, word);

                            if (difference < MaxUsualDifference && difference < best.Difference)
                            {
                                best = (start, count, word, difference);
                            }
                        }
                    }
                }

                if (best.Count == 0)
                {
                    return null;
                }

                replaced.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{string.Join(' ', words.GetRange(best.Start, best.Count))} → {best.Name}, {best.Difference:0.00}"));

                words.RemoveRange(best.Start, best.Count);
                words.Insert(best.Start, best.Name);
            }

            string corrected = string.Join(" ", words);

            changes = string.Join("; ", replaced);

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
