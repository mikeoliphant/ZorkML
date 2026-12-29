using System.Buffers.Binary;
using System.Text;

namespace ZorkML
{
    /// <summary>
    /// A game's save file, in the Quetzal format that all interpreters use, with sections of our own in it for what goes with
    /// the save: the map, and what the model remembers. Other interpreters skip those, as the format asks of them.
    /// </summary>
    /// <remarks>
    /// The file is an IFF one: "FORM", the length of the rest, "IFZS", and then the sections, each with a name of four
    /// characters, its length and its data, and a zero after an odd length.
    /// </remarks>
    public static class SaveFile
    {
        public const string Extension = ".qzl";

        public const string MapSection = "ZMmp";
        public const string HistorySection = "ZMhi";
        public const string PlaceSection = "ZMpl";
        public const string StateSection = "ZMst";

        private const int HeaderLength = 12;
        private const int SectionHeaderLength = 8;

        /// <summary>
        /// The data of one of a save file's sections. Null if it doesn't have it, or isn't a save file.
        /// </summary>
        public static byte[]? ReadSection(string path, string name)
        {
            byte[] file = File.ReadAllBytes(path);

            foreach ((string found, int start, int length) in Sections(file))
            {
                if (found == name)
                {
                    return file[(start + SectionHeaderLength)..(start + SectionHeaderLength + length)];
                }
            }

            return null;
        }

        /// <summary>Puts a section in a save file, in the place of the one it has with that name, if any.</summary>
        public static void WriteSection(string path, string name, byte[] data)
        {
            byte[] file = File.ReadAllBytes(path);

            using MemoryStream changed = new();
            changed.Write(file, 0, HeaderLength);

            foreach ((string found, int start, int length) in Sections(file))
            {
                if (found != name)
                {
                    WriteSection(changed, found, file.AsSpan(start + SectionHeaderLength, length));
                }
            }

            WriteSection(changed, name, data);

            byte[] result = changed.ToArray();
            BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(4), result.Length - 8);

            Write(path, result);
        }

        /// <summary>
        /// Makes a file with only a section of ours, for a place in a game that its own SAVE isn't used for. Makes its folder if that isn't
        /// there.
        /// </summary>
        public static void Create(string path, string name, byte[] data)
        {
            using MemoryStream file = new();

            file.Write("FORM\0\0\0\0IFZS"u8);
            WriteSection(file, name, data);

            byte[] contents = file.ToArray();
            BinaryPrimitives.WriteInt32BigEndian(contents.AsSpan(4), contents.Length - 8);

            Prepare(path);
            Write(path, contents);
        }

        /// <summary>
        /// Checks that a file can be written, before the game says that it's saved. Makes its folder if that isn't there.
        /// </summary>
        public static void Prepare(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

            string newPath = NewPathFor(path);

            File.WriteAllBytes(newPath, []);
            File.Delete(newPath);
        }

        /// <summary>Writes a whole file. If that fails, the file is still what it was before.</summary>
        public static void Write(string path, byte[] contents)
        {
            string newPath = NewPathFor(path);

            try
            {
                File.WriteAllBytes(newPath, contents);

                File.Move(newPath, path, overwrite: true);
            }
            catch
            {
                File.Delete(newPath);

                throw;
            }
        }

        /// <summary>Whether it's what can go wrong with a file. The last are for a path that can't be one.</summary>
        internal static bool IsFileProblem(Exception ex) =>
            ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

        private static string NewPathFor(string path) => path + ".new";

        private static void WriteSection(MemoryStream file, string name, ReadOnlySpan<byte> data)
        {
            Span<byte> length = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(length, data.Length);

            file.Write(Encoding.ASCII.GetBytes(name));
            file.Write(length);
            file.Write(data);

            if (data.Length % 2 == 1)
            {
                file.WriteByte(0);
            }
        }

        // up to the first that isn't all there, for a damaged file
        private static IEnumerable<(string Name, int Start, int Length)> Sections(byte[] file)
        {
            int start = HeaderLength;

            while (start + SectionHeaderLength <= file.Length)
            {
                string name = Encoding.ASCII.GetString(file, start, 4);
                int length = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(start + 4));

                if (length < 0 || length > file.Length - start - SectionHeaderLength)
                {
                    yield break;
                }

                yield return (name, start, length);

                start += SectionHeaderLength + length + length % 2;
            }
        }
    }
}
