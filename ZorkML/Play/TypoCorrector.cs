using System.Text.RegularExpressions;
using ZorkML.Recognition;

namespace ZorkML
{
    /// <summary>
    /// Corrects words that were typed wrong, such as "latern" and "frozt". What <see cref="GameWords"/> does for speech goes by sound
    /// alone, where two swapped letters make another word.
    /// </summary>
    public class TypoCorrector
    {
        private const int MinLength = 3;

        // Shorter words are too much alike: "hat" isn't a "hut". Only letters in the wrong order count there.
        private const int MinLengthForSlip = 4;
        private const int MinLengthForTwoSlips = 8;

        // for a word that's spelled as it sounds, which can take several letters
        private const int MinLengthForSound = 5;
        private const float MaxSoundDifference = 0.15f;

        private const float SwapBonus = 0.5f;

        private static readonly Regex Words = new(@"[\p{L}\d'-]+");

        // what most games know and players type, besides the words of the game's text. They give nothing away.
        private static readonly string[] UsualWords =
        [
            "north", "south", "east", "west", "northeast", "northwest", "southeast", "southwest", "up", "down",
            "examine", "inventory", "look", "open", "close", "read", "take", "drop", "enter", "climb", "unlock", "light", "push", "pull",
            "turn", "wear", "eat", "drink", "attack", "throw", "give", "show", "search", "move", "wait", "again", "restore", "restart",
            "the", "with", "from", "into", "under", "behind", "about", "all", "and", "then",
        ];

        // what a second command in a line comes after
        private static readonly string[] BetweenCommands = ["then", "and"];

        private readonly IGameDictionary dictionary;
        private readonly string[] usual;
        private readonly string[] verbs;

        // words the game has printed, the latest last
        private readonly List<string> seen = [];

        public TypoCorrector(IGameDictionary dictionary)
        {
            this.dictionary = dictionary;

            usual = [.. UsualWords.Where(dictionary.Knows)];
            verbs = [.. dictionary.Verbs.Where(word => word.Length >= MinLength)];
        }

        /// <summary>Takes in the words of some text that the game printed.</summary>
        public void Add(string text)
        {
            if (!dictionary.IsKnown)
            {
                return;
            }

            foreach (string word in WordSplitter.Split(text))
            {
                if (word.Length >= MinLength && dictionary.Knows(word))
                {
                    seen.Remove(word);
                    seen.Add(word);
                }
            }
        }

        /// <summary>Whether there's a word in a line that the game doesn't know. Never without a dictionary.</summary>
        public bool HasUnknown(string line) => dictionary.IsKnown && Words.Matches(line).Any(word => !dictionary.Knows(word.Value));

        /// <summary>
        /// Replaces the words that the game doesn't know by those that the player most likely meant. As with speech, names and things
        /// are only taken if the game has printed them: others would give away what the player hasn't found yet. Verbs are taken in any
        /// case, where a command starts.
        /// </summary>
        /// <returns>The new line, or null if there's a word in it that's like none of them.</returns>
        public string? Correct(string line)
        {
            bool isCertain = true;

            string corrected = Words.Replace(line, match =>
            {
                if (dictionary.Knows(match.Value))
                {
                    return match.Value;
                }

                string? word = Find(match.Value.ToLowerInvariant(), IsCommandStart(line, match.Index));

                isCertain &= word != null;

                return word ?? match.Value;
            });

            return isCertain && corrected != line ? corrected : null;
        }

        private static bool IsCommandStart(string line, int index)
        {
            string before = line[..index].TrimEnd();

            return before.Length == 0 || before[^1] is '.' or ',' ||
                BetweenCommands.Contains(before.Split(' ')[^1], StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>The word that's most like one that was typed. Null if none is enough like it.</summary>
        private string? Find(string typed, bool isCommandStart)
        {
            string? best = null;
            float bestDifference = float.MaxValue;

            // of two that are as much alike, the one printed last, and verbs that the player hasn't seen only after those
            foreach (string word in seen.AsEnumerable().Reverse().Concat(usual).Concat(isCommandStart ? verbs : []))
            {
                if (DifferenceOf(typed, word) is float difference && difference < bestDifference)
                {
                    best = word;
                    bestDifference = difference;
                }
            }

            return best;
        }

        /// <summary>How different a word is from what was typed. Null if it can't be what was meant.</summary>
        private static float? DifferenceOf(string typed, string word)
        {
            int length = Math.Max(typed.Length, word.Length);

            // each letter more or less is a slip
            if (typed.Length < 2 || Math.Abs(typed.Length - word.Length) > 2)
            {
                return null;
            }

            int slips = CountSlips(typed, word);
            float sound = SoundMatch.Difference(typed, word);

            bool isSwap = slips == 1 && typed.Length == word.Length && typed.Order().SequenceEqual(word.Order());

            // hardly anyone gets the first letter wrong
            bool isSlip = isSwap || (typed[0] == word[0] &&
                ((slips == 1 && length >= MinLengthForSlip) || (slips == 2 && length >= MinLengthForTwoSlips)));

            bool isSpelledBySound = length >= MinLengthForSound && sound < MaxSoundDifference;

            // the most usual slip: "wiat" is "wait" rather than "what"
            float swapBonus = isSwap ? SwapBonus : 0;

            return isSlip || isSpelledBySound ? slips + sound - swapBonus : null;
        }

        /// <summary>
        /// How many slips it takes to type one word for another: a letter that's wrong, missing or too many, or two in the wrong order.
        /// </summary>
        private static int CountSlips(string typed, string word)
        {
            // for the start of one word and the start of the other
            int[,] slips = new int[typed.Length + 1, word.Length + 1];

            for (int i = 0; i <= typed.Length; i++)
            {
                for (int j = 0; j <= word.Length; j++)
                {
                    if (i == 0 || j == 0)
                    {
                        slips[i, j] = i + j;

                        continue;
                    }

                    int other = slips[i - 1, j - 1] + (typed[i - 1] == word[j - 1] ? 0 : 1);
                    int fewest = Math.Min(other, Math.Min(slips[i - 1, j], slips[i, j - 1]) + 1);

                    if (i > 1 && j > 1 && typed[i - 1] == word[j - 2] && typed[i - 2] == word[j - 1])
                    {
                        fewest = Math.Min(fewest, slips[i - 2, j - 2] + 1);
                    }

                    slips[i, j] = fewest;
                }
            }

            return slips[typed.Length, word.Length];
        }
    }
}
