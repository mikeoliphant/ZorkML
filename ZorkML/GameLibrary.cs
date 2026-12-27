namespace ZorkML
{
    /// <summary>The games in the player's games folder. A game's saves and map are kept beside it.</summary>
    public class GameLibrary
    {
        /// <summary>The file extensions of story files, without the dot.</summary>
        public static readonly IReadOnlyList<string> Extensions =
            ["z1", "z2", "z3", "z4", "z5", "z6", "z7", "z8", "zblorb", "zlb", "blorb", "blb"];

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

        /// <summary>A ZorkML folder in the user's documents.</summary>
        public static string DefaultFolder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ZorkML");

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

        private static bool IsGame(string path) =>
            Extensions.Contains(Path.GetExtension(path).TrimStart('.'), StringComparer.OrdinalIgnoreCase);
    }
}
