using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace ZorkML
{
    /// <summary>
    /// What the model knows of a game so far, as it's kept in a file, beside the game's save file.
    /// </summary>
    /// <param name="Format">The version of this format, for files from other versions of ZorkML.</param>
    /// <param name="Save">The save file it belongs to (<see cref="IdOf"/>). The game can also be saved without a model
    /// playing along, which leaves the history of an older save.</param>
    /// <param name="Turns">The exchanges, oldest first; the first is the game's opening text.</param>
    public record SavedHistory(int Format, string Save, List<List<SavedMessage>> Turns)
    {
        public const int CurrentFormat = 1;

        private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

        /// <summary>The file for a game's history: beside its save file, with the same name.</summary>
        public static string FilePathFor(ZGame game) => Path.ChangeExtension(game.SavePath, ".history.json");

        /// <summary>
        /// Identifies a save file by its contents.
        /// </summary>
        public static string IdOf(string savePath) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(savePath)));

        /// <summary>
        /// Reads a history from a file. Null if there's none, or if it's for another save or from a later version.
        /// </summary>
        public static SavedHistory? Read(string path, string savePath)
        {
            if (!File.Exists(path))
            {
                return null;
            }

            SavedHistory? history = JsonSerializer.Deserialize<SavedHistory>(File.ReadAllText(path), Options);

            return (history != null && history.Format == CurrentFormat && history.Save == IdOf(savePath)) ? history : null;
        }

        /// <summary>Writes the history to a file. If that fails, the file is still what it was before.</summary>
        public void Write(string path)
        {
            string newPath = path + ".new";

            File.WriteAllText(newPath, JsonSerializer.Serialize(this, Options));

            File.Move(newPath, path, overwrite: true);
        }
    }

    /// <param name="ByModel">Whether the model said it, rather than the player or the game.</param>
    public record SavedMessage(bool ByModel, string Text)
    {
        public static SavedMessage From(ChatMessage message) => new(message.Role == ChatRole.Assistant, message.Text);

        public ChatMessage ToChatMessage() => new(ByModel ? ChatRole.Assistant : ChatRole.User, Text);
    }
}
