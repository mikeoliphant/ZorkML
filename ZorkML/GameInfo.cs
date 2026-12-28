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
}
