using System.Buffers.Binary;

namespace ZorkML
{
    /// <summary>
    /// The words that the parser of a Glulx game knows, if the game was made with Inform, as nearly all are. What <see cref="GameDictionary"/>
    /// is for the Z-machine.
    /// </summary>
    /// <remarks>
    /// The file doesn't say where they are, so they're found by their form: the number of words, and then an entry of the same size for
    /// each, in alphabetical order. An entry is the byte 0x60, the letters, filled up with zeros, and three numbers of two bytes, of which the
    /// first says what kinds of word it can be. A letter is one byte, or four if the author asked for Unicode. Then there are three more
    /// bytes before the letters, and two at the end.
    /// </remarks>
    internal class InformDictionary : IGameDictionary
    {
        private const byte EntryType = 0x60;

        // usually 9, but the author can choose
        private const int MinWordLength = 6;
        private const int MaxWordLength = 64;

        // every game has far more: the directions and the usual verbs
        private const int MinCount = 40;

        // the kinds of word
        private const int Verb = 0x01;
        private const int Noun = 0x80;

        private readonly HashSet<string> entries = [];
        private readonly List<string> verbs = [];
        private readonly int wordLength;

        private InformDictionary(ReadOnlySpan<byte> ram, int at, int count, Form form)
        {
            wordLength = form.WordLength;

            for (int i = 0; i < count; i++, at += form.Size)
            {
                ReadOnlySpan<byte> entry = ram.Slice(at, form.Size);
                string word = form.ReadWord(entry);

                entries.Add(word);

                int kinds = BinaryPrimitives.ReadUInt16BigEndian(entry[form.KindsOffset..]);

                if ((kinds & Verb) != 0 && (kinds & Noun) == 0)
                {
                    verbs.Add(word);
                }
            }
        }

        /// <summary>How long the words can be, and how many bytes each letter has.</summary>
        private record struct Form(int WordLength, int LetterBytes)
        {
            public readonly int LettersOffset => LetterBytes;

            public readonly int KindsOffset => LettersOffset + WordLength * LetterBytes;

            public readonly int Size => KindsOffset + (LetterBytes == 1 ? 6 : 8);

            public readonly ReadOnlySpan<byte> LettersOf(ReadOnlySpan<byte> entry) => entry[LettersOffset..KindsOffset];

            public readonly string ReadWord(ReadOnlySpan<byte> entry)
            {
                ReadOnlySpan<byte> letters = LettersOf(entry);
                string word = "";

                for (int i = 0; i < letters.Length; i += LetterBytes)
                {
                    int letter = LetterBytes == 1 ? letters[i] : BinaryPrimitives.ReadInt32BigEndian(letters[i..]);

                    if (letter == 0)
                    {
                        break;
                    }

                    // those beyond (such as emoji) aren't worth the trouble
                    word += letter <= char.MaxValue ? (char)letter : '?';
                }

                return word;
            }
        }

        /// <summary>Finds the dictionary of a game. Null if it doesn't seem to be made with Inform.</summary>
        /// <param name="ram">The game's RAM, as it is in the file.</param>
        public static InformDictionary? Find(ReadOnlySpan<byte> ram)
        {
            const int CountBytes = 4;

            InformDictionary? best = null;

            int at = CountBytes;

            while (at < ram.Length)
            {
                int skipped = ram[at..].IndexOf(EntryType);

                if (skipped < 0)
                {
                    break;
                }

                at += skipped;

                int count = BinaryPrimitives.ReadInt32BigEndian(ram[(at - CountBytes)..]);

                if (count >= MinCount && count > (best?.entries.Count ?? 0) && FindForm(ram[at..], count) is Form form)
                {
                    best = new InformDictionary(ram, at, count, form);
                }

                at++;
            }

            return best;
        }

        public bool IsKnown => true;

        /// <summary>Whether the game knows a word. It only looks at the first letters, usually 9, as the game does.</summary>
        public bool Knows(string word) => word.Length > 0 && entries.Contains(Shorten(word.ToLowerInvariant()));

        /// <summary>
        /// The words that are verbs and not nouns, in lower case: they give away little of the story. Without those that have as many
        /// letters as fit, which may be only the start of a word.
        /// </summary>
        public IEnumerable<string> Verbs =>
            verbs.Where(word => word.Length > 0 && word.Length < wordLength && word.All(char.IsLetter));

        private string Shorten(string word) => word.Length <= wordLength ? word : word[..wordLength];

        /// <summary>The form of so many entries in a row. Null if that's not what is there.</summary>
        private static Form? FindForm(ReadOnlySpan<byte> entries, int count)
        {
            for (int wordLength = MinWordLength; wordLength <= MaxWordLength; wordLength++)
            {
                foreach (int letterBytes in (ReadOnlySpan<int>)[1, 4])
                {
                    Form form = new(wordLength, letterBytes);

                    if (AreEntries(entries, count, form))
                    {
                        return form;
                    }
                }
            }

            return null;
        }

        private static bool AreEntries(ReadOnlySpan<byte> entries, int count, Form form)
        {
            if ((long)count * form.Size > entries.Length)
            {
                return false;
            }

            ReadOnlySpan<byte> previous = [];

            for (int i = 0; i < count; i++)
            {
                ReadOnlySpan<byte> entry = entries.Slice(i * form.Size, form.Size);
                ReadOnlySpan<byte> letters = form.LettersOf(entry);

                if (entry[0] != EntryType || letters.SequenceCompareTo(previous) <= 0)
                {
                    return false;
                }

                previous = letters;
            }

            return true;
        }
    }
}
