using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace ZorkML.GameAssistant
{
    /// <summary>
    /// What the model knows of a game so far, as it's kept in the game's save file.
    /// </summary>
    /// <param name="Format">The version of this format, for files from other versions of ZorkML.</param>
    /// <param name="Save">Only for the files that older versions kept beside the save: which save it belongs to
    /// (<see cref="IdOf"/>). It could be an older one's.</param>
    /// <param name="Turns">The exchanges, oldest first; the first is the game's opening text.</param>
    /// <param name="Summary">What happened between the first exchange and the second, if the model has summarized that.</param>
    /// <param name="PastTurns">The exchanges that aren't among the others any more, as they were. The model doesn't get them:
    /// they're for making another summary some day.</param>
    public record SavedHistory(int Format, string Save, List<List<SavedMessage>> Turns, string? Summary = null,
        List<List<SavedMessage>>? PastTurns = null)
    {
        // 2: with a summary
        public const int CurrentFormat = 2;

        /// <summary>
        /// Identifies a save file by its contents.
        /// </summary>
        private static string IdOf(string savePath) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(savePath)));

        /// <summary>
        /// Reads the history that goes with a save. Null if there's none, or if it's for another save or from a later version.
        /// </summary>
        public static SavedHistory? Read(string savePath)
        {
            if (SaveFile.ReadSection(savePath, SaveFile.HistorySection) is byte[] json)
            {
                SavedHistory? history = JsonSerializer.Deserialize<SavedHistory>(json);

                return history?.Format <= CurrentFormat ? history : null;
            }

            string oldPath = Path.ChangeExtension(savePath, ".history.json");

            if (!File.Exists(oldPath))
            {
                return null;
            }

            SavedHistory? old = JsonSerializer.Deserialize<SavedHistory>(File.ReadAllBytes(oldPath));

            return (old != null && old.Format <= CurrentFormat && old.Save == IdOf(savePath)) ? old : null;
        }

        public static List<List<SavedMessage>> From(IEnumerable<List<ChatMessage>> turns) =>
            [.. turns.Select(turn => turn.Select(SavedMessage.From).ToList())];

        /// <summary>
        /// The other way around, but for exchanges with the model, which older files have: it's better off without them.
        /// </summary>
        public static List<List<ChatMessage>> ToTurns(IEnumerable<List<SavedMessage>> turns) =>
            [.. turns.Where(turn => !turn.Any(message => message.ByModel))
                     .Select(turn => turn.Select(message => message.ToChatMessage()).ToList())];

        /// <summary>The history from <see cref="ToBytes"/>. Null if there's none, or if it's from a later version or can't be read.</summary>
        public static SavedHistory? From(byte[]? json)
        {
            try
            {
                return json != null && JsonSerializer.Deserialize<SavedHistory>(json) is { Format: <= CurrentFormat } history ? history : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        public byte[] ToBytes() => JsonSerializer.SerializeToUtf8Bytes(this);

        /// <summary>Puts the history in a save file.</summary>
        public void Write(string savePath) =>
            SaveFile.WriteSection(savePath, SaveFile.HistorySection, ToBytes());
    }

    /// <param name="ByModel">Whether the model said it, rather than the player or the game.</param>
    public record SavedMessage(bool ByModel, string Text)
    {
        public static SavedMessage From(ChatMessage message) => new(message.Role == ChatRole.Assistant, message.Text);

        public ChatMessage ToChatMessage() => new(ByModel ? ChatRole.Assistant : ChatRole.User, Text);
    }
}
