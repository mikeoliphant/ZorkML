namespace ZorkML
{
    /// <summary>
    /// The words a game's parser knows, from the dictionary in its story file. Knowing a word isn't the same as
    /// understanding a command with it, but a word that isn't here can't be part of one.
    /// </summary>
    public class GameDictionary
    {
        // words are stored as 5-bit characters: 6-31 are a letter, 5 switches to the digits and punctuation for one
        // character, and 6 after that switch starts a character written out in full. Short words are filled up with 5.
        private const int FirstLetter = 6;
        private const int Shift = 5;
        private const int WrittenOut = 6;

        private readonly HashSet<string> entries = [];
        private readonly int wordLength;

        private readonly string letters = "abcdefghijklmnopqrstuvwxyz";

        // the first two aren't characters: the one written out in full, and a line break
        private readonly string symbols = "\0\n0123456789.,!?_#'\"/\\-:()";

        /// <param name="game">The game, which must have started.</param>
        public GameDictionary(ZGame game)
        {
            // 6 characters in 4 bytes, or 9 in 6
            int wordBytes = game.Version <= 3 ? 4 : 6;
            wordLength = wordBytes / 2 * 3;

            // later games can have an alphabet of their own: small letters, capitals, symbols
            int alphabet = game.Version >= 5 ? game.ReadWord(0x34) : 0;

            if (alphabet != 0)
            {
                letters = ReadText(game, alphabet, 26);
                symbols = "\0\n" + ReadText(game, alphabet + 2 * 26 + 2, 24);
            }

            int address = game.ReadWord(0x08);

            // the characters that separate words come first
            address += 1 + game.ReadByte(address);

            int entryLength = game.ReadByte(address);

            // negative if the words aren't sorted
            int count = Math.Abs((short)game.ReadWord(address + 1));

            address += 3;

            for (int i = 0; i < count; i++, address += entryLength)
            {
                entries.Add(ReadEntry(game, address, wordBytes));
            }
        }

        /// <summary>
        /// Whether the game knows a word. It only looks at the first letters (6, or 9 in later games), as the game does.
        /// </summary>
        public bool Knows(string word) => word.Length > 0 && entries.Contains(Encode(word));

        /// <summary>
        /// The words that are only letters, in lower case. Those with as many letters as fit (6, or 9 in later games) may be
        /// only the start of a word.
        /// </summary>
        public IEnumerable<string> Words =>
            entries.Select(entry => entry.TrimEnd((char)Shift))
                   .Where(entry => entry.Length > 0 && entry.All(c => c >= FirstLetter))
                   .Select(entry => string.Concat(entry.Select(c => letters[c - FirstLetter])));

        /// <summary>How many letters of a word the game looks at.</summary>
        public int WordLength => wordLength;

        /// <summary>A word as the dictionary has it: one char for each 5-bit character.</summary>
        private string Encode(string word)
        {
            List<char> encoded = [];

            foreach (char c in word.ToLowerInvariant())
            {
                int letter = letters.IndexOf(c);
                int symbol = symbols.IndexOf(c);

                if (letter >= 0)
                {
                    encoded.Add((char)(FirstLetter + letter));
                }
                else if (symbol >= 0)
                {
                    encoded.AddRange([(char)Shift, (char)(FirstLetter + symbol)]);
                }
                else
                {
                    encoded.AddRange([(char)Shift, (char)WrittenOut, (char)((c >> 5) & 31), (char)(c & 31)]);
                }
            }

            return new string([.. encoded.Take(wordLength)]).PadRight(wordLength, (char)Shift);
        }

        private static string ReadEntry(ZGame game, int address, int wordBytes)
        {
            string entry = "";

            for (int i = 0; i < wordBytes; i += 2)
            {
                int packed = game.ReadWord(address + i);

                entry += (char)((packed >> 10) & 31);
                entry += (char)((packed >> 5) & 31);
                entry += (char)(packed & 31);
            }

            return entry;
        }

        private static string ReadText(ZGame game, int address, int length) =>
            string.Concat(Enumerable.Range(address, length).Select(at => (char)game.ReadByte(at)));
    }
}
