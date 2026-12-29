using System.Globalization;
using System.Text.RegularExpressions;

namespace ZorkML
{
    /// <summary>A question for the player: which file to save the game to, or to restore it from.</summary>
    /// <param name="Folder">Where the game's saves are. It may not be there yet.</param>
    /// <param name="SuggestedName">For saving: a name for the file that isn't taken.</param>
    /// <param name="Latest">For restoring: the newest save. Null if there's none.</param>
    public record SaveRequest(bool IsSaving, string Folder, string SuggestedName, string? Latest);

    /// <summary>
    /// The saves of one game, in a folder of their own: the ones the player gave a name, and the quicksaves, of which only the
    /// newest are kept.
    /// </summary>
    public class GameSaves
    {
        /// <summary>The folder beside a story that has a folder for its saves, and those of other stories there.</summary>
        public const string FolderName = "Saves";

        /// <summary>How many quicksaves are kept.</summary>
        public const int MaxQuicksaves = 5;

        private const string TimeFormat = "yyyy-MM-dd HH.mm.ss";

        // Only names that we gave: a save the player called "Quicksave before the troll" is theirs, and is never deleted
        private static readonly Regex QuicksaveName = new(@"^Quicksave \d{4}-\d\d-\d\d \d\d\.\d\d\.\d\d( \(\d+\))?$");

        private static readonly string[] QuickSaveCommands = ["quicksave", "quick save", "quick-save"];

        private static readonly string[] QuickRestoreCommands =
            ["quickrestore", "quick restore", "quick-restore", "quickload", "quick load", "quick-load"];

        // from when there was only one save, beside the story
        private readonly string oldPath;

        public GameSaves(string storyPath)
        {
            string fullPath = Path.GetFullPath(storyPath);

            Folder = Path.Combine(Path.GetDirectoryName(fullPath)!, FolderName, Path.GetFileNameWithoutExtension(fullPath));
            oldPath = Path.ChangeExtension(fullPath, SaveFile.Extension);
        }

        public string Folder { get; }

        /// <summary>
        /// The game's own command for one that saves or restores without asking for a file ("quicksave"). Null for any other.
        /// </summary>
        public static string? GameCommandFor(string command)
        {
            string line = Normalize(command);

            return QuickSaveCommands.Contains(line) ? "save" : QuickRestoreCommands.Contains(line) ? "restore" : null;
        }

        /// <summary>
        /// The command to use for one that was spoken: saving and restoring then never ask for a file, as the player may not be
        /// at the screen.
        /// </summary>
        public static string WithoutAsking(string command) => Normalize(command) switch
        {
            "save" or "save game" => "quicksave",
            "restore" or "restore game" or "load" or "load game" => "quickrestore",
            _ => command,
        };

        private static string Normalize(string command) => command.Trim().TrimEnd('.', '!').ToLowerInvariant();

        /// <summary>The newest save, of either kind. Null if there's none.</summary>
        public string? FindLatest()
        {
            IEnumerable<string> saves = SavesInFolder();

            if (File.Exists(oldPath))
            {
                saves = saves.Append(oldPath);
            }

            return saves.MaxBy(File.GetLastWriteTimeUtc);
        }

        /// <summary>Copies all of the saves to those of a copy of the game, which has none yet.</summary>
        public void CopyTo(GameSaves other)
        {
            // copies keep the time of the file, so the latest is still the latest
            foreach (string path in SavesInFolder())
            {
                Directory.CreateDirectory(other.Folder);

                File.Copy(path, Path.Combine(other.Folder, Path.GetFileName(path)));
            }

            if (File.Exists(oldPath))
            {
                File.Copy(oldPath, other.oldPath);
            }
        }

        /// <summary>The path for a new quicksave.</summary>
        public string NewQuicksavePath() => Path.Combine(Folder,
            Unused($"Quicksave {DateTime.Now.ToString(TimeFormat, CultureInfo.InvariantCulture)}") + SaveFile.Extension);

        public static bool IsQuicksave(string path) => QuicksaveName.IsMatch(Path.GetFileNameWithoutExtension(path));

        /// <summary>Deletes the oldest quicksaves, if there are too many.</summary>
        /// <param name="newest">The one just made, which stays whatever the files' times say.</param>
        public void RemoveOldQuicksaves(string newest)
        {
            foreach (string path in SavesInFolder().Where(IsQuicksave)
                                                   .OrderByDescending(path => path == newest)
                                                   .ThenByDescending(File.GetLastWriteTimeUtc)
                                                   .Skip(MaxQuicksaves))
            {
                try
                {
                    File.Delete(path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // the next time, then
                }
            }
        }

        /// <summary>What the player is asked when they save.</summary>
        /// <param name="place">Where they are in the game (<see cref="Describe"/>).</param>
        public SaveRequest AskToSave(string place) => new(true, Folder, Unused(place) + SaveFile.Extension, null);

        public SaveRequest AskToRestore() => new(false, Folder, "", FindLatest());

        /// <summary>A name for a save, from where the player is and how far they've come: "West of House, score 15, move 40".</summary>
        public static string Describe(ZStatusLine? status, ZLocation? location)
        {
            string room = status?.Location ?? location?.Name ?? "";

            string progress = status switch
            {
                null => "",
                { IsTime: true } => $"{status.ScoreOrHours}.{status.TurnsOrMinutes:00}",
                _ => $"score {status.ScoreOrHours}, move {status.TurnsOrMinutes}",
            };

            string name = string.Join(", ", new[] { room, progress }.Where(part => part.Length > 0));

            // what no system's file names can have in them
            string valid = string.Concat(name.Where(c => !char.IsControl(c) && !"<>:\"/\\|?*".Contains(c))).Trim(' ', '.');

            return valid.Length > 0 ? valid : "Save";
        }

        // with a number, if there's a save with that name
        private string Unused(string name)
        {
            string unused = name;

            for (int i = 2; File.Exists(Path.Combine(Folder, unused + SaveFile.Extension)); i++)
            {
                unused = $"{name} ({i})";
            }

            return unused;
        }

        private IReadOnlyList<string> SavesInFolder()
        {
            try
            {
                return Directory.Exists(Folder) ? Directory.GetFiles(Folder, "*" + SaveFile.Extension) : [];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return [];
            }
        }
    }
}
