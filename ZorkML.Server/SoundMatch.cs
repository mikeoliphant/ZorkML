using System.Text.RegularExpressions;

namespace ZorkML.Server
{
    /// <summary>
    /// How alike two words sound. For names that a game made up: the recognizer writes those down as it thinks they would be
    /// spelled, such as "nitfall" for "nitfol".
    /// </summary>
    public static class SoundMatch
    {
        private const string Vowels = "aeiouy";

        // what costs less to mix up or leave out than other sounds, which cost 1
        private const float OtherVowel = 0.2f;
        private const float AlikeConsonant = 0.25f;
        private const float ExtraVowel = 0.4f;
        private const float ExtraWeakSound = 0.3f;

        // T is "th", S is "sh" and C is "ch"
        private const string WeakSounds = "hw";
        private static readonly string[] Alike = ["bp", "bv", "dt", "gk", "vf", "sz", "Tt", "Ts", "Tf", "Ss", "Sz", "CS", "mn"];

        // spellings of the same sound, in the order to replace them
        private static readonly (Regex Spelling, string Sound)[] Spellings =
        [
            (new Regex("^[gk]n"), "n"),
            (new Regex("ph"), "f"),
            (new Regex("th"), "T"),
            (new Regex("sh"), "S"),
            (new Regex("ch"), "C"),
            (new Regex("wh"), "w"),
            (new Regex("c(?=[eiy])"), "s"),
            (new Regex("ck|[cq]"), "k"),
            (new Regex("x"), "ks"),
            (new Regex("(?<=[^aeiouy])e$"), ""),
            (new Regex("([aeiouy])[aeiouy]+"), "$1"),
            (new Regex(@"(.)\1+"), "$1"),
        ];

        /// <returns>0 for words that sound the same, up to about 1 for those that have nothing in common.</returns>
        public static float Difference(string word, string other)
        {
            string a = SoundsOf(word);
            string b = SoundsOf(other);

            // the cost of turning the start of one word into the start of the other
            float[,] costs = new float[a.Length + 1, b.Length + 1];

            for (int i = 1; i <= a.Length; i++)
            {
                costs[i, 0] = costs[i - 1, 0] + CostOfExtra(a[i - 1]);
            }

            for (int j = 1; j <= b.Length; j++)
            {
                costs[0, j] = costs[0, j - 1] + CostOfExtra(b[j - 1]);
            }

            for (int i = 1; i <= a.Length; i++)
            {
                for (int j = 1; j <= b.Length; j++)
                {
                    float extra = Math.Min(costs[i - 1, j] + CostOfExtra(a[i - 1]), costs[i, j - 1] + CostOfExtra(b[j - 1]));

                    costs[i, j] = Math.Min(extra, costs[i - 1, j - 1] + CostOfOther(a[i - 1], b[j - 1]));
                }
            }

            return costs[a.Length, b.Length] / Math.Max(1, Math.Max(a.Length, b.Length));
        }

        private static string SoundsOf(string word)
        {
            string sounds = word.ToLowerInvariant();

            foreach ((Regex spelling, string sound) in Spellings)
            {
                sounds = spelling.Replace(sounds, sound);
            }

            return sounds;
        }

        private static float CostOfExtra(char sound) =>
            Vowels.Contains(sound) ? ExtraVowel : WeakSounds.Contains(sound) ? ExtraWeakSound : 1;

        private static float CostOfOther(char a, char b)
        {
            if (a == b)
            {
                return 0;
            }

            if (Vowels.Contains(a) && Vowels.Contains(b))
            {
                return OtherVowel;
            }

            return Alike.Any(pair => pair.Contains(a) && pair.Contains(b)) ? AlikeConsonant : 1;
        }
    }
}
