using System.Text;

namespace ZorkML.Voice
{
    /// <summary>
    /// The words that Whisper writes in one piece, from its model. Those are the usual ones: it puts others together from
    /// pieces, such as the names that a game made up, and is more likely to get them wrong. Without a model, every word is usual.
    /// </summary>
    public class Vocabulary
    {
        // what a model file starts with: "ggml" as a number, and then the model's sizes, which aren't of use here
        private const uint Magic = 0x67676d6c;
        private const int SizeCount = 11;

        // pieces are short: with a longer one, it's something else
        private const int MaxPieceLength = 1000;

        private volatile HashSet<string>? words;

        /// <summary>Takes the words from a Whisper model, instead of those it had.</summary>
        public void Load(string modelPath)
        {
            using BinaryReader reader = new(new BufferedStream(File.OpenRead(modelPath)));

            try
            {
                words = Read(reader);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException)
            {
                // Whisper tells what's wrong with it, if it can't use it either
                words = null;
            }
        }

        public bool Contains(string word) => words is not HashSet<string> known || known.Contains(word);

        private static HashSet<string> Read(BinaryReader reader)
        {
            if (reader.ReadUInt32() != Magic)
            {
                throw new InvalidDataException();
            }

            for (int i = 0; i < SizeCount; i++)
            {
                reader.ReadInt32();
            }

            // filters, for the sound
            int filterCount = reader.ReadInt32();
            int filterSize = reader.ReadInt32();

            reader.BaseStream.Seek((long)filterCount * filterSize * sizeof(float), SeekOrigin.Current);

            HashSet<string> read = [];

            for (int left = reader.ReadInt32(); left > 0; left--)
            {
                int length = reader.ReadInt32();

                if (length is < 0 or > MaxPieceLength)
                {
                    throw new InvalidDataException();
                }

                string piece = Encoding.UTF8.GetString(reader.ReadBytes(length));

                // one that starts a word has the space before it
                if (piece.StartsWith(' '))
                {
                    read.Add(piece[1..].ToLowerInvariant());
                }
            }

            return read;
        }
    }
}
