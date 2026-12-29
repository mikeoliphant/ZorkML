namespace ZorkML
{
    /// <summary>
    /// The words a game's parser knows, from the dictionary in its story file. Knowing a word isn't the same as
    /// understanding a command with it, but a word that isn't here can't be part of one.
    /// </summary>
    public class GameDictionary : IGameDictionary
    {
        // words are stored as 5-bit characters: 6-31 are a letter, 5 switches to the digits and punctuation for one
        // character, and 6 after that switch starts a character written out in full. Short words are filled up with 5.
        private const int FirstLetter = 6;
        private const int Shift = 5;
        private const int WrittenOut = 6;

        // What kinds of word an entry can be, in the byte after its text. Infocom's compiler and Inform have their own bits.
        private const int InfocomVerb = 0x40;
        private const int InfocomNoun = 0x80;
        private const int InformVerb = 0x01;
        private const int InformNoun = 0x80;

        private readonly HashSet<string> entries = [];
        private readonly List<string> verbs = [];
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

            (int verb, int noun) = KindsOf(game);

            for (int i = 0; i < count; i++, address += entryLength)
            {
                string entry = ReadEntry(game, address, wordBytes);

                entries.Add(entry);

                int kinds = entryLength > wordBytes ? game.ReadByte(address + wordBytes) : 0;

                if ((kinds & verb) != 0 && (kinds & noun) == 0)
                {
                    verbs.Add(entry);
                }
            }
        }

        /// <summary>The bits for a verb and for a noun. None if there's no telling who made the game.</summary>
        private static (int Verb, int Noun) KindsOf(ZGame game)
        {
            // Inform puts its version there, such as "6.30"
            if (char.IsAsciiDigit((char)game.ReadByte(0x3C)) && game.ReadByte(0x3D) == '.')
            {
                return (InformVerb, InformNoun);
            }

            // Infocom's games have a date of the eighties there. The parser of its last ones, version 6, was another.
            bool isInfocom = game.ReadByte(0x12) == '8' && game.Version < 6;

            return isInfocom ? (InfocomVerb, InfocomNoun) : (0, 0);
        }

        public bool IsKnown => true;

        /// <summary>
        /// Whether the game knows a word. It only looks at the first letters (6, or 9 in later games), as the game does.
        /// </summary>
        public bool Knows(string word) => word.Length > 0 && entries.Contains(Encode(word));

        /// <summary>
        /// The words that are verbs and not nouns, in lower case: they give away little of the story. Infocom's spells are among
        /// them. Without those that have as many letters as fit (6, or 9 in later games), which may be only the start of a word.
        /// None if there's no telling.
        /// </summary>
        public IEnumerable<string> Verbs =>
            verbs.Select(entry => entry.TrimEnd((char)Shift))
                 .Where(entry => entry.Length < wordLength && entry.Length > 0 && entry.All(c => c >= FirstLetter))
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
