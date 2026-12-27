using System.Text.Json;
using System.Text.Json.Serialization;

namespace ZorkML
{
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
        };

        /// <summary>Where the player keeps their games; null for <see cref="GameLibrary.DefaultFolder"/>.</summary>
        public string? GamesFolder { get; set; }

        /// <summary>Whether the window has light colors, and not dark ones.</summary>
        public bool IsLightMode { get; set; }

        /// <summary>Whether text is read aloud, in the window.</summary>
        public bool IsReadingAloud { get; set; }

        /// <summary>Whether the window listens for what the player says.</summary>
        public bool IsListening { get; set; }

        /// <summary>The speech model to read with; null for the default one.</summary>
        public string? VoiceModel { get; set; }

        /// <summary>Whether the speech model runs on the graphics card, if it can.</summary>
        public bool IsVoiceOnGraphicsCard { get; set; }

        /// <summary>Whose voice to read with; null for a default.</summary>
        public string? Narrator { get; set; }

        /// <summary>Whether the voice says something before each sentence that isn't heard, for a better start.</summary>
        public bool IsVoiceWarmedUp { get; set; }

        /// <summary>Whether several sentences are read in one go.</summary>
        public bool AreSentencesJoined { get; set; }

        /// <summary>Where the settings are, on Windows <c>%APPDATA%\ZorkML\settings.json</c>.</summary>
        public static string FilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ZorkML", "settings.json");

        /// <summary>The saved settings, or the defaults if there are none, or they can't be read.</summary>
        public static AppSettings Load()
        {
            try
            {
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return new AppSettings();
            }
        }

        /// <exception cref="IOException">The file can't be written.</exception>
        /// <exception cref="UnauthorizedAccessException">The file can't be written.</exception>
        public void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);

            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Options));
        }
    }
}
