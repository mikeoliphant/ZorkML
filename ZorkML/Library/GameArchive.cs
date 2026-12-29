using System.IO.Compression;

namespace ZorkML
{
    /// <summary>Unpacks a zip file that a game comes in. It's from somewhere on the internet, so nothing in it is trusted.</summary>
    public static class GameArchive
    {
        private const int MaxFiles = 5000;

        // of everything in it, unpacked
        private const long MaxSize = 512L << 20;

        // what a Mac adds
        private static readonly string[] IgnoredNames = ["__MACOSX", ".DS_Store"];

        public static bool IsZip(ReadOnlySpan<byte> file) => file.StartsWith("PK\x03\x04"u8);

        /// <summary>Unpacks all of the files into a folder. A folder in the zip that everything else is in is left out.</summary>
        /// <exception cref="IOException">It can't be unpacked, for the reason in the message.</exception>
        public static void Unpack(byte[] zip, string folder)
        {
            try
            {
                using ZipArchive archive = new(new MemoryStream(zip), ZipArchiveMode.Read);

                List<(ZipArchiveEntry Entry, string[] Path)> files = [.. archive.Entries
                    .Where(entry => !entry.FullName.EndsWith('/') && !entry.FullName.EndsWith('\\'))
                    .Select(entry => (entry, SplitPath(entry.FullName)))
                    .Where(file => file.Item2.Length > 0 && !file.Item2.Intersect(IgnoredNames).Any())];

                if (files.Count > MaxFiles)
                {
                    throw new IOException("There are too many files in the archive.");
                }

                int outer = CountOuterFolders([.. files.Select(file => file.Path)]);
                long left = MaxSize;

                foreach ((ZipArchiveEntry entry, string[] path) in files)
                {
                    string target = Path.Combine([folder, .. path[outer..]]);

                    // names that only differ in what isn't allowed, or in case
                    if (Path.Exists(target))
                    {
                        continue;
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);

                    left = Unpack(entry, target, left);
                }
            }
            catch (InvalidDataException ex)
            {
                throw new IOException("The archive can't be opened: it is damaged, needs a password, or is of an old kind.", ex);
            }
        }

        /// <summary>Unpacks a file.</summary>
        /// <param name="left">How large it can be. What the zip says its size is may not be true.</param>
        /// <returns>What's left of that for others.</returns>
        private static long Unpack(ZipArchiveEntry entry, string target, long left)
        {
            using Stream source = entry.Open();
            using FileStream file = File.Create(target);

            byte[] buffer = new byte[1 << 16];
            int count;

            while ((count = source.Read(buffer)) > 0)
            {
                left -= count;

                if (left < 0)
                {
                    throw new IOException("The archive is too large.");
                }

                file.Write(buffer, 0, count);
            }

            return left;
        }

        /// <summary>The parts of a path in a zip, without any that would lead out of the folder.</summary>
        private static string[] SplitPath(string path) =>
            [.. path.Split('/', '\\').Where(part => part is not ("" or "." or "..")).Select(FileNames.MakeSafe)];

        /// <summary>How many folders, one in the other, have everything in them.</summary>
        private static int CountOuterFolders(IReadOnlyList<string[]> paths)
        {
            int count = 0;

            // the last part is the file's name
            while (paths.Count > 0 && paths.All(path => path.Length > count + 1 && path[count] == paths[0][count]))
            {
                count++;
            }

            return count;
        }
    }
}
