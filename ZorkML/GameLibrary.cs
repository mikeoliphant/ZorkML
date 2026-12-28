namespace ZorkML
{
    /// <summary>The games in the player's games folder. Their saves are in a folder beside them.</summary>
    public class GameLibrary
    {
        /// <summary>
        /// The file extensions of story files, without the dot. Not "z6": those need graphics (<see cref="StoryFile.NeedsGraphics"/>).
        /// </summary>
        public static readonly IReadOnlyList<string> Extensions =
            ["z1", "z2", "z3", "z4", "z5", "z7", "z8", "zblorb", "zlb", "blorb", "blb"];

        /// <param name="folder">The games folder; null for <see cref="DefaultFolder"/>, which is made if it isn't there.</param>
        public GameLibrary(string? folder = null)
        {
            Folder = string.IsNullOrWhiteSpace(folder) ? DefaultFolder : Path.GetFullPath(folder);

            if (Folder == DefaultFolder)
            {
                try
                {
                    Directory.CreateDirectory(Folder);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // then it's a folder without games
                }
            }
        }

        /// <summary>A folder in the user's documents.</summary>
        public static string DefaultFolder => Path.Combine(AppSettings.DocumentsFolder, "Games");

        public string Folder { get; }

        /// <summary>The paths of the games there now, by name. None if the folder can't be read.</summary>
        public IReadOnlyList<string> GetGames()
        {
            try
            {
                return [.. Directory.EnumerateFiles(Folder)
                    .Where(IsGame)
                    .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return [];
            }
        }

        /// <summary>
        /// Puts a story file in the folder, under its own name if no other game has that. One that's there already, under any name,
        /// isn't added again.
        /// </summary>
        /// <param name="fileName">What it was called where it comes from.</param>
        /// <returns>The path of the game.</returns>
        /// <exception cref="IOException">It can't be written.</exception>
        /// <exception cref="UnauthorizedAccessException">It can't be written.</exception>
        public string Add(string fileName, byte[] story)
        {
            Directory.CreateDirectory(Folder);

            IReadOnlyList<string> games = GetGames();

            if (games.FirstOrDefault(game => HasContents(game, story)) is string same)
            {
                return same;
            }

            string path = Path.Combine(Folder, FindFreeName(fileName, story, games));
            string partPath = path + ModelDownload.PartExtension;

            try
            {
                File.WriteAllBytes(partPath, story);

                File.Move(partPath, path);
            }
            finally
            {
                File.Delete(partPath);
            }

            return path;
        }

        private static bool HasContents(string path, byte[] contents)
        {
            try
            {
                return new FileInfo(path).Length == contents.Length && File.ReadAllBytes(path).AsSpan().SequenceEqual(contents);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>
        /// A file name for a new game. The extension isn't enough to tell it from another game: the folder with a game's saves is
        /// named without it.
        /// </summary>
        private static string FindFreeName(string fileName, byte[] story, IReadOnlyList<string> games)
        {
            // the name comes from somewhere else: only what's allowed on every system
            string safeName = string.Concat(fileName.Select(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c) ? '_' : c));

            string extension = Path.GetExtension(safeName);

            if (!Extensions.Contains(extension.TrimStart('.'), StringComparer.OrdinalIgnoreCase))
            {
                extension = StoryFile.IsBlorb(story) ? ".zblorb" : $".z{StoryFile.FindVersion(story)}";
            }

            string name = Path.GetFileNameWithoutExtension(safeName).Trim(' ', '.');

            if (name.Length == 0)
            {
                name = "story";
            }

            HashSet<string> taken = new(games.Select(game => Path.GetFileNameWithoutExtension(game)), StringComparer.OrdinalIgnoreCase);

            string freeName = name;

            for (int i = 2; taken.Contains(freeName); i++)
            {
                freeName = $"{name} ({i})";
            }

            return freeName + extension;
        }

        /// <summary>
        /// The game meant by a path, or by the name of a game in the folder: all of it, or the start of it. More than one if
        /// the name fits several.
        /// </summary>
        public IReadOnlyList<string> Find(string name)
        {
            if (File.Exists(name))
            {
                return [Path.GetFullPath(name)];
            }

            IReadOnlyList<string> games = GetGames();

            List<string> exact = [.. games.Where(game =>
                Path.GetFileName(game).Equals(name, StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileNameWithoutExtension(game).Equals(name, StringComparison.OrdinalIgnoreCase))];

            if (exact.Count > 0)
            {
                return exact;
            }

            return [.. games.Where(game => Path.GetFileName(game).StartsWith(name, StringComparison.OrdinalIgnoreCase))];
        }

        /// <summary>
        /// The one game meant by what the player asked for (see <see cref="Find"/>), or null with a message that says why
        /// not, and lists the games there are.
        /// </summary>
        /// <param name="name">Null if they asked for none.</param>
        public string? FindOne(string? name, out string message)
        {
            IReadOnlyList<string> found = (name == null) ? [] : Find(name);

            if (found.Count == 1)
            {
                if (NeedsGraphics(found[0]))
                {
                    message = StoryFile.NeedsGraphics;

                    return null;
                }

                message = "";

                return found[0];
            }

            IReadOnlyList<string> listed = (found.Count > 1) ? found : GetGames();

            string problem = (name == null) ? "" : (found.Count > 1)
                ? $"\"{name}\" fits more than one game. "
                : $"There's no game \"{name}\". ";

            message = problem + ((listed.Count == 0)
                ? $"There are no games in {Folder}."
                : $"Games in {Folder}:\n" + string.Join("\n", listed.Select(game => $"  {Path.GetFileName(game)}")));

            return null;
        }

        private static bool NeedsGraphics(string path)
        {
            try
            {
                return StoryFile.FindVersion(File.ReadAllBytes(path)) == StoryFile.GraphicalVersion;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // starting it says what's wrong
                return false;
            }
        }

        private static bool IsGame(string path) =>
            Extensions.Contains(Path.GetExtension(path).TrimStart('.'), StringComparer.OrdinalIgnoreCase);
    }
}
