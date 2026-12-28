using System.Text.Json;

namespace ZorkML
{
    /// <summary>
    /// Where the player is in a game, kept in a file after each command, so that they can go on from there after the app has
    /// ended without a warning, as a phone's can. It's apart from the player's own saves (<see cref="GameSaves"/>).
    /// </summary>
    /// <remarks>
    /// The file is a save like any other, with the text on the screen in it too. The game makes it with its own SAVE command, but
    /// in a copy (<see cref="ShadowGame"/>), so that nothing shows of it. Where that can't be done, such as in a menu, the file
    /// from before that stays.
    /// </remarks>
    public class KeptPlace(string storyPath) : IAsyncDisposable
    {
        // about as much as anyone scrolls back
        private const int MaxTexts = 200;

        private readonly ShadowGame shadow = new(storyPath, canSave: true);

        /// <summary>Not a save's extension: it isn't one of those that the player can restore.</summary>
        public string FilePath { get; } = Path.Combine(new GameSaves(storyPath).Folder, "Last place.zorkml");

        public bool Exists => File.Exists(FilePath);

        /// <summary>What there is beside the game's own state and the map.</summary>
        /// <param name="Rooms">What was learned about where games keep the player (<see cref="RoomTracker"/>).</param>
        /// <param name="UpperWindow">Its lines (<see cref="ZGame.UpperWindow"/>), without a status line of ours.</param>
        private record Details(List<KeptText> Texts, KeptRooms Rooms, string[] UpperWindow);

        /// <summary>Keeps the place. The game must be waiting for input.</summary>
        /// <param name="texts">What was printed and entered so far.</param>
        /// <returns>Whether it could be done at this point of the game.</returns>
        /// <exception cref="IOException">The file can't be written.</exception>
        /// <exception cref="UnauthorizedAccessException">The file can't be written.</exception>
        public async Task<bool> KeepAsync(ZGame game, GameMap map, IReadOnlyList<KeptText> texts)
        {
            string newPath = FilePath + ".part";

            if (!await shadow.SaveAsync(game, newPath))
            {
                return false;
            }

            Details details = new([.. texts.TakeLast(MaxTexts)], game.KeepRooms(), game.KeepUpperWindow());

            map.ToSaved(game.StoryId).Write(newPath);
            SaveFile.WriteSection(newPath, SaveFile.PlaceSection, JsonSerializer.SerializeToUtf8Bytes(details));

            File.Move(newPath, FilePath, overwrite: true);

            return true;
        }

        /// <summary>Starts a game at the place that was kept.</summary>
        /// <param name="game">Not started yet. If this fails, it can't be used any more.</param>
        /// <param name="map">Gets the map from then.</param>
        /// <returns>What was printed and entered up to there, or null if it failed.</returns>
        public async Task<IReadOnlyList<KeptText>?> ContinueAsync(ZGame game, GameMap map)
        {
            try
            {
                if (SaveFile.ReadSection(FilePath, SaveFile.PlaceSection) is not byte[] json ||
                    JsonSerializer.Deserialize<Details>(json) is not Details details ||
                    !await game.ContinueAsync(FilePath))
                {
                    return null;
                }

                game.RestoreRooms(details.Rooms);
                game.RestoreUpperWindow(details.UpperWindow);

                if (SavedMap.Read(FilePath, game.StoryId) is SavedMap saved)
                {
                    map.Restore(saved);
                }

                return details.Texts;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return null;
            }
        }

        /// <summary>Forgets the place, as when the game has ended.</summary>
        public void Forget()
        {
            try
            {
                if (Exists)
                {
                    File.Delete(FilePath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // then the game goes on from before its end the next time
            }
        }

        public async ValueTask DisposeAsync()
        {
            await shadow.DisposeAsync();

            GC.SuppressFinalize(this);
        }
    }

    /// <summary>A piece of text that was on the screen.</summary>
    /// <param name="Kind">What kind of text it is, for whoever shows it.</param>
    public record KeptText(string Kind, string Text, List<ZTextRun> Runs)
    {
        public static KeptText From(string kind, ZText text) => new(kind, text.Text, [.. text.Runs]);

        public ZText ToZText() => new(Text, Runs);
    }
}
