using System.Buffers.Binary;

namespace ZorkML
{
    /// <summary>What can be told about a story file from its contents, before it's played.</summary>
    public static class StoryFile
    {
        /// <summary>Why version 6 is refused: the interpreter has neither its pictures nor its windows.</summary>
        public const string NeedsGraphics = "This game needs graphics that ZorkML doesn't support.";

        public const string NotAStory = "This isn't a Z-machine or Glulx game.";

        /// <summary>The version with graphics, which can't be played.</summary>
        public const int GraphicalVersion = 6;

        private const int MaxVersion = 8;

        // of the story itself
        private const int HeaderSize = 64;

        // of a Blorb: "FORM", the size and "IFRS"; then for each chunk, its type and size
        private const int BlorbHeaderSize = 12;
        private const int ChunkHeaderSize = 8;

        /// <summary>Whether it's a Blorb: a story packed together with its pictures and sounds.</summary>
        public static bool IsBlorb(ReadOnlySpan<byte> file) =>
            file.Length >= BlorbHeaderSize && file.StartsWith("FORM"u8) && file[8..].StartsWith("IFRS"u8);

        /// <summary>Whether it's a Glulx game, or a Blorb with one.</summary>
        public static bool IsGlulx(ReadOnlySpan<byte> file) =>
            (IsBlorb(file) ? FindStory(file, "GLUL"u8) : file).StartsWith("Glul"u8);

        /// <summary>The Z-machine version (1 to 8) of a story file, or of the story in a Blorb. Null if it isn't one.</summary>
        public static int? FindVersion(ReadOnlySpan<byte> file)
        {
            ReadOnlySpan<byte> story = IsBlorb(file) ? FindStory(file, "ZCOD"u8) : file;

            if (story.Length < HeaderSize || story[0] < 1 || story[0] > MaxVersion)
            {
                return null;
            }

            // Any file could start with such a byte, but not have the tables that the header points to
            foreach (int field in (ReadOnlySpan<int>)[0x08, 0x0A, 0x0C, 0x0E])
            {
                int address = BinaryPrimitives.ReadUInt16BigEndian(story[field..]);

                if (address < HeaderSize || address > story.Length)
                {
                    return null;
                }
            }

            return story[0];
        }

        /// <summary>
        /// Whether a story file has a serial number, mostly the date it was made, as all but the oldest do. For files that don't have
        /// the extension of a story: <see cref="FindVersion"/> alone can take something else for one.
        /// </summary>
        public static bool HasSerialNumber(ReadOnlySpan<byte> story) =>
            story.Length >= HeaderSize && !story.Slice(0x12, 6).ContainsAnyExceptInRange((byte)' ', (byte)'~');

        /// <summary>Why a file can't be played, or null if it can.</summary>
        public static string? FindProblem(ReadOnlySpan<byte> file) => FindVersion(file) switch
        {
            null => IsGlulx(file) ? null : NotAStory,
            GraphicalVersion => NeedsGraphics,
            _ => null,
        };

        /// <summary>The story in a Blorb, or nothing if there's none, as when it's for another interpreter.</summary>
        /// <param name="type">What a Blorb calls that kind of story.</param>
        private static ReadOnlySpan<byte> FindStory(ReadOnlySpan<byte> blorb, ReadOnlySpan<byte> type)
        {
            ReadOnlySpan<byte> rest = blorb[BlorbHeaderSize..];

            while (rest.Length >= ChunkHeaderSize)
            {
                uint size = BinaryPrimitives.ReadUInt32BigEndian(rest[4..]);
                bool isStory = rest.StartsWith(type);

                rest = rest[ChunkHeaderSize..];

                if (size > rest.Length)
                {
                    break;
                }

                if (isStory)
                {
                    return rest[..(int)size];
                }

                // the next one starts at an even position
                rest = rest[Math.Min(rest.Length, (int)size + ((int)size & 1))..];
            }

            return [];
        }
    }
}
