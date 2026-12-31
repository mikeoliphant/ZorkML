using System.Text.Json;
using System.Text.Json.Serialization;

namespace ZorkML
{
    /// <summary>The colors that the player wants.</summary>
    public enum AppTheme
    {
        /// <summary>Light or dark, as the system's own.</summary>
        System,

        Dark,

        Light,
    }

    /// <summary>
    /// The player's settings, shared by the programs on this PC: a small file in the user's settings folder. What isn't
    /// set has a default.
    /// </summary>
    public class AppSettings
    {
        private static readonly JsonSerializerOptions Options = new()
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter() },
        };

        // where these are saved
        private string path = FilePath;

        /// <summary>Where the player keeps their games; null for <see cref="GameLibrary.DefaultFolder"/>.</summary>
        public string? GamesFolder { get; set; }

        /// <summary>Where the player last opened a story with the system's dialog; null if they haven't.</summary>
        public string? StoryFolder { get; set; }

        public AppTheme Theme { get; set; } = AppTheme.Dark;

        /// <summary>Whether text is read aloud, in the window.</summary>
        public bool IsReadingAloud { get; set; }

        /// <summary>Whether the window listens for what the player says.</summary>
        public bool IsListening { get; set; }

        /// <summary>Whether the text says what the app makes of the player's lines, for finding out what goes wrong.</summary>
        public bool IsDevMode { get; set; }

        /// <summary>The speech model to read with; null for the default one.</summary>
        public string? VoiceModel { get; set; }

        /// <summary>Whether the speech model runs on the graphics card, if it can.</summary>
        public bool IsVoiceOnGraphicsCard { get; set; }

        /// <summary>Whose voice to read with; null for a default.</summary>
        public string? Narrator { get; set; }

        /// <summary>Whether several sentences are read in one go.</summary>
        public bool AreSentencesJoined { get; set; }

        /// <summary>Where the language model is: its file, or the folder with it. Null for where it's downloaded to.</summary>
        public string? LanguageModelPath { get; set; }

        /// <summary>Where the Pocket TTS model is: its file, or the folder with it. Null for where it's downloaded to.</summary>
        public string? PocketTtsPath { get; set; }

        /// <summary>Where the Kokoro model is, in the same way.</summary>
        public string? KokoroPath { get; set; }

        /// <summary>Where the Whisper model is, in the same way.</summary>
        public string? WhisperPath { get; set; }

        /// <summary>The game played last, to go on with when the app starts, or null.</summary>
        public string? LastGame { get; set; }

        /// <summary>Whether another PC plays the game, with ZorkML.Server.</summary>
        public bool IsFromPC { get; set; }

        /// <summary>That PC's address; null if it isn't known yet.</summary>
        public string? PCAddress { get; set; }

        /// <summary>On a phone: whether the player types, and doesn't talk, while a PC plays the game.</summary>
        public bool IsTyping { get; set; }

        /// <summary>On a phone: how a game that a PC plays is read; null for the defaults.</summary>
        public string? PhoneVoice { get; set; }

        /// <summary>Whether a device only shows a PC's game; null for what's usual for it.</summary>
        public bool? IsDisplayOnly { get; set; }

        /// <summary>Whether the map is shown.</summary>
        public bool IsMapShown { get; set; } = true;

        /// <summary>On a screen that's higher than wide: the map's part of the height, or null if the player left it.</summary>
        public float? MapShareAbove { get; set; }

        /// <summary>On a screen that's wider than high: the map's part of the width, or null if the player left it.</summary>
        public float? MapShareBeside { get; set; }

        /// <summary>How large the map is drawn; 1 is the normal size.</summary>
        public float MapZoom { get; set; } = 1;

        /// <summary>The folder for what the player may want to get at: games, saves and downloaded models.</summary>
        public static string DocumentsFolder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ZorkML");

        /// <summary>Where the transcripts go. Not beside the program, which may be installed where only an administrator can write.</summary>
        public static string LogFolder => Path.Combine(DocumentsFolder, "Logs");

        /// <summary>Where the settings are, on Windows <c>%APPDATA%\ZorkML\settings.json</c>.</summary>
        public static string FilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ZorkML", "settings.json");

        /// <summary>The saved settings, or the defaults if there are none, or they can't be read.</summary>
        /// <param name="path">Another file than <see cref="FilePath"/>, for tests. They're saved there too.</param>
        public static AppSettings Load(string? path = null)
        {
            path ??= FilePath;

            AppSettings settings;

            try
            {
                settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Options) ?? new AppSettings();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                settings = new AppSettings();
            }

            settings.path = path;

            return settings;
        }

        /// <exception cref="IOException">The file can't be written.</exception>
        /// <exception cref="UnauthorizedAccessException">The file can't be written.</exception>
        public void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            File.WriteAllText(path, JsonSerializer.Serialize(this, Options));
        }
    }
}
