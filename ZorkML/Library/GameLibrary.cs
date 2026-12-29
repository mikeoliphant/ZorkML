using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ZorkML
{
    /// <summary>What's known about a downloaded game: a small file in the game's folder.</summary>
    /// <param name="IfdbId">Its id on IFDB, or null if it's not from there.</param>
    public record GameInfo(string Title, string Author, string? IfdbId)
    {
        public const string FileName = "game.json";

        private static readonly JsonSerializerOptions Options = new()
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,

            // accents and quotes as they are, for people to read; it's never part of a web page
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        /// <summary>What's known about the game in a folder. Null if there's nothing, or it can't be read.</summary>
        public static GameInfo? Read(string folder)
        {
            string path = Path.Combine(folder, FileName);

            if (!File.Exists(path))
            {
                return null;
            }

            try
            {
                GameInfo? info = JsonSerializer.Deserialize<GameInfo>(File.ReadAllText(path));

                // the player can have changed it
                return string.IsNullOrWhiteSpace(info?.Title) ? null : info;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return null;
            }
        }

        public void Write(string folder) => File.WriteAllText(Path.Combine(folder, FileName), JsonSerializer.Serialize(this, Options));
    }

    /// <summary>A game in the games folder.</summary>
    /// <param name="Path">Its story file.</param>
    /// <param name="Name">What it's called in lists. No other game there has the same.</param>
    public record LibraryGame(string Path, string Name);

    /// <summary>
    /// The games in the player's games folder. A game has a folder of its own there, with its saves and what else belongs to it
    /// (<see cref="GameInstaller"/> makes them, and the player can too). A story file that's just in the games folder is fine as well.
    /// </summary>
    public class GameLibrary
    {
        /// <summary>Folders that start with this aren't games, but something unfinished.</summary>
        public const char HiddenPrefix = '.';

        /// <summary>
        /// The file extensions of story files, without the dot. Not "z6": those need graphics (<see cref="StoryFile.NeedsGraphics"/>).
        /// </summary>
        public static readonly IReadOnlyList<string> Extensions =
            ["z1", "z2", "z3", "z4", "z5", "z7", "z8", "zblorb", "zlb", "ulx", "gblorb", "glb", "blorb", "blb"];

        // these can be for another interpreter
        private static readonly string[] SharedExtensions = [".blorb", ".blb"];

        // deep enough for what's in a zip file
        private static readonly EnumerationOptions InGameFolder = new() { RecurseSubdirectories = true, MaxRecursionDepth = 5 };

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

        /// <summary>The games there now, by name. None if the folder can't be read.</summary>
        public IReadOnlyList<LibraryGame> GetGames()
        {
            // each with a longer name, for when another game has the same
            List<(string Path, string Name, string LongName)> games = [];

            try
            {
                games.AddRange(Directory.EnumerateFiles(Folder)
                                        .Where(HasStoryExtension)
                                        .Select(path => (path, Path.GetFileNameWithoutExtension(path), Path.GetFileName(path))));

                foreach (string folder in GetGameFolders())
                {
                    IReadOnlyList<string> stories = FindStories(folder);

                    string folderName = Path.GetFileName(folder);
                    string title = GameInfo.Read(folder)?.Title ?? folderName;

                    games.AddRange(stories.Select(path => stories.Count == 1
                        ? (path, title, folderName)
                        : (path, $"{title} - {Path.GetFileName(path)}", $"{folderName} - {Path.GetRelativePath(folder, path)}")));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return [];
            }

            HashSet<string> shared = new(games.GroupBy(game => game.Name, StringComparer.OrdinalIgnoreCase)
                                              .Where(group => group.Count() > 1)
                                              .Select(group => group.Key), StringComparer.OrdinalIgnoreCase);

            return [.. games.Select(game => new LibraryGame(game.Path, shared.Contains(game.Name) ? game.LongName : game.Name))
                            .OrderBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase)];
        }

        /// <summary>The name of a game, also of one that's somewhere else.</summary>
        public string NameOf(string storyPath)
        {
            string path = Path.GetFullPath(storyPath);

            LibraryGame? known = GetGames().FirstOrDefault(game => game.Path.Equals(path, StringComparison.OrdinalIgnoreCase));

            return known?.Name ?? Path.GetFileNameWithoutExtension(path);
        }

        /// <summary>Whether a file is somewhere in the games folder.</summary>
        public bool Contains(string path)
        {
            string relativePath = Path.GetRelativePath(Folder, Path.GetFullPath(path));

            // it stays a full path if it's on another drive
            return !Path.IsPathRooted(relativePath) && relativePath.Split(Path.DirectorySeparatorChar)[0] != "..";
        }

        /// <summary>The game there that's the same as a story file from somewhere else, whatever it's called. Null if there's none.</summary>
        /// <exception cref="IOException">A file can't be read.</exception>
        /// <exception cref="UnauthorizedAccessException">A file can't be read.</exception>
        public LibraryGame? FindSame(string storyPath) => GetGames().FirstOrDefault(game => HaveSameContents(game.Path, storyPath));

        public static bool HaveSameContents(string path, string otherPath) =>
            new FileInfo(path).Length == new FileInfo(otherPath).Length &&
            File.ReadAllBytes(path).AsSpan().SequenceEqual(File.ReadAllBytes(otherPath));

        /// <summary>The folder of a game from IFDB, or null if it isn't there.</summary>
        public string? FindFolder(GameInfo info) => info.IfdbId == null || !Directory.Exists(Folder)
            ? null
            : GetGameFolders().FirstOrDefault(folder => GameInfo.Read(folder)?.IfdbId == info.IfdbId);

        /// <summary>The story files in a game's folder, also in those within it.</summary>
        public static IReadOnlyList<string> FindStories(string folder) =>
        [
            .. Directory.EnumerateFiles(folder, "*", InGameFolder)
                        .Where(path => HasStoryExtension(path) && !IsForOtherInterpreter(path))
                        .Order(StringComparer.OrdinalIgnoreCase),
        ];

        public static bool HasStoryExtension(string path) =>
            Extensions.Contains(Path.GetExtension(path).TrimStart('.'), StringComparer.OrdinalIgnoreCase);

        private IEnumerable<string> GetGameFolders() => Directory.EnumerateDirectories(Folder).Where(folder =>
            Path.GetFileName(folder) is string name && !name.StartsWith(HiddenPrefix) &&
            !name.Equals(GameSaves.FolderName, StringComparison.OrdinalIgnoreCase));

        private static bool IsForOtherInterpreter(string path) =>
            SharedExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase) && FindProblem(path) == StoryFile.NotAStory;

        /// <summary>
        /// The game meant by a path, or by the name of a game in the folder or of its file: all of it, or the start of it. More
        /// than one if the name fits several.
        /// </summary>
        public IReadOnlyList<LibraryGame> Find(string name)
        {
            if (File.Exists(name))
            {
                string path = Path.GetFullPath(name);

                return [new LibraryGame(path, NameOf(path))];
            }

            IReadOnlyList<LibraryGame> games = GetGames();

            List<LibraryGame> exact = [.. games.Where(game =>
                game.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileName(game.Path).Equals(name, StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileNameWithoutExtension(game.Path).Equals(name, StringComparison.OrdinalIgnoreCase))];

            if (exact.Count > 0)
            {
                return exact;
            }

            return [.. games.Where(game =>
                game.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileName(game.Path).StartsWith(name, StringComparison.OrdinalIgnoreCase))];
        }

        /// <summary>
        /// The path of the one game meant by what the player asked for (see <see cref="Find"/>), or null with a message that says
        /// why not, and lists the games there are.
        /// </summary>
        /// <param name="name">Null if they asked for none.</param>
        public string? FindOne(string? name, out string message)
        {
            IReadOnlyList<LibraryGame> found = (name == null) ? [] : Find(name);

            if (found.Count == 1)
            {
                if (FindProblem(found[0].Path) == StoryFile.NeedsGraphics)
                {
                    message = StoryFile.NeedsGraphics;

                    return null;
                }

                message = "";

                return found[0].Path;
            }

            IReadOnlyList<LibraryGame> listed = (found.Count > 1) ? found : GetGames();

            string problem = (name == null) ? "" : (found.Count > 1)
                ? $"\"{name}\" fits more than one game. "
                : $"There's no game \"{name}\". ";

            message = problem + ((listed.Count == 0)
                ? $"There are no games in {Folder}."
                : $"Games in {Folder}:\n" + string.Join("\n", listed.Select(game => $"  {game.Name}")));

            return null;
        }

        /// <summary>Why a file can't be played, as far as can be told. Null if it can.</summary>
        private static string? FindProblem(string path)
        {
            try
            {
                return StoryFile.FindProblem(File.ReadAllBytes(path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return StoryFile.NotAStory;
            }
        }
    }
}
