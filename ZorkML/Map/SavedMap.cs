using System.Text.Json;

namespace ZorkML
{
    /// <summary>
    /// A <see cref="GameMap"/> as it's kept in the game's save file.
    /// </summary>
    /// <param name="Format">The version of this format, for files from other versions of ZorkML.</param>
    /// <param name="Story">Which story file it belongs to (<see cref="IGame.StoryId"/>): room numbers mean nothing in
    /// another.</param>
    /// <param name="Rooms">In the order they were found.</param>
    /// <param name="Exits">In the order they were found, room by room.</param>
    /// <param name="Layout">The version of the rules that the rooms were placed by. 0 in older files.</param>
    /// <param name="Things">What the player left somewhere. Null in older files.</param>
    public record SavedMap(int Format, string Story, List<SavedRoom> Rooms, List<SavedExit> Exits, int Layout = 0,
        List<SavedThing>? Things = null)
    {
        public const int CurrentFormat = 1;

        /// <summary>1: what's down is below, and what's up is above.</summary>
        public const int CurrentLayout = 1;

        /// <summary>
        /// Reads the map that goes with a save. Null if there's none, or if it's for another story or from a later version.
        /// </summary>
        public static SavedMap? Read(string savePath, string story)
        {
            byte[]? json = SaveFile.ReadSection(savePath, SaveFile.MapSection);

            // older versions kept it beside the save
            string oldPath = Path.ChangeExtension(savePath, ".map.json");

            if (json == null && File.Exists(oldPath))
            {
                json = File.ReadAllBytes(oldPath);
            }

            SavedMap? map = json == null ? null : JsonSerializer.Deserialize<SavedMap>(json);

            return (map != null && map.Format == CurrentFormat && map.Story == story) ? map : null;
        }

        /// <summary>Puts the map in a save file.</summary>
        public void Write(string savePath) =>
            SaveFile.WriteSection(savePath, SaveFile.MapSection, JsonSerializer.SerializeToUtf8Bytes(this));
    }

    /// <param name="Opening">The first line of its description, as first seen.</param>
    /// <param name="DrawnAs">The room that's drawn for this one, if they look alike. This one then has no place.</param>
    /// <param name="PinnedTo">For a pinned room, the rooms that keep their distance from it.</param>
    /// <param name="KnownLines">What the game has printed there, line by line. Null in older files.</param>
    /// <param name="MentionedExits">The directions that its description mentions and that lead somewhere. Null if they weren't tried out.</param>
    /// <param name="SameWays">For a direction that leads to the same room as another one, the one that counts. Null in older files.</param>
    public record SavedRoom(ushort Id, string Name, string? Description, string? Opening, ushort? DrawnAs,
        bool HasLookalikes, MapStep? Place, List<ushort>? PinnedTo, List<string>? KnownLines = null, List<string>? MentionedExits = null,
        Dictionary<string, string>? SameWays = null);

    public record SavedExit(ushort From, string Way, ushort To, bool Inferred, string Command);

    /// <summary>A thing that the player had, and where they last saw it.</summary>
    /// <param name="Id">Its object number.</param>
    /// <param name="Holder">What it's in or on, or who has it. The room itself if it just lies there.</param>
    /// <param name="HolderName">Empty for the room.</param>
    public record SavedThing(ushort Id, string Name, ushort Room, ushort Holder, string HolderName);
}
