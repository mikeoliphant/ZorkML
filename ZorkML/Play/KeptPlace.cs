using System.Text.Json;

namespace ZorkML
{
    /// <summary>
    /// Where the player is in a game, kept in a file after each command, so that they can go on from there after the app has
    /// ended without a warning, as a phone's can. It's apart from the player's own saves (<see cref="GameSaves"/>).
    /// </summary>
    /// <remarks>
    /// The file is a save like any other, with the text on the screen in it too, and what the assistant remembers. The game makes it with its own SAVE command, but
    /// in a copy (<see cref="IShadowGame"/>), so that nothing shows of it. Where that can't be done, such as in a menu, the file
    /// from before that stays.
    /// </remarks>
    public class KeptPlace(string storyPath) : IAsyncDisposable
    {
        // about as much as anyone scrolls back
        private const int MaxTexts = 200;

        private IShadowGame? shadow;

        /// <summary>Not a save's extension: it isn't one of those that the player can restore.</summary>
        public string FilePath { get; } = Path.Combine(new GameSaves(storyPath).Folder, "Last place.zorkml");

        public bool Exists => File.Exists(FilePath);

        /// <summary>What there is beside the game's own state and the map.</summary>
        /// <param name="Rooms">What was learned about where games keep the player (<see cref="RoomTracker"/>).</param>
        /// <param name="UpperWindow">Its lines (<see cref="IGame.UpperWindow"/>), without a status line of ours.</param>
        private record Details(List<KeptText> Texts, KeptRooms Rooms, string[] UpperWindow);

        /// <summary>Keeps the place. The game must be waiting for input.</summary>
        /// <param name="texts">What was printed and entered so far.</param>
        /// <param name="memory">What the assistant remembers (<see cref="IGameAssistant.KeepMemory"/>); null without one.</param>
        /// <returns>Whether it could be done at this point of the game.</returns>
        /// <exception cref="IOException">The file can't be written.</exception>
        /// <exception cref="UnauthorizedAccessException">The file can't be written.</exception>
        public async Task<bool> KeepAsync(IGame game, GameMap map, IReadOnlyList<KeptText> texts, byte[]? memory = null)
        {
            string newPath = FilePath + ".part";

            shadow ??= game.CreateShadow(canSave: true);

            if (!await shadow.SaveAsync(game, newPath))
            {
                return false;
            }

            Details details = new([.. texts.TakeLast(MaxTexts)], game.KeepRooms(), game.KeepUpperWindow());

            map.ToSaved(game.StoryId).Write(newPath);
            if (memory != null)
            {
                SaveFile.WriteSection(newPath, SaveFile.HistorySection, memory);
            }

            SaveFile.WriteSection(newPath, SaveFile.PlaceSection, JsonSerializer.SerializeToUtf8Bytes(details));

            File.Move(newPath, FilePath, overwrite: true);

            return true;
        }

        /// <summary>Starts the game at the place that was kept.</summary>
        /// <param name="map">Gets the map from then.</param>
        /// <returns>Null if there's no such place, or if that failed (<see cref="Exists"/>).</returns>
        public async Task<KeptGame?> ContinueAsync(GameMap map)
        {
            if (!Exists)
            {
                return null;
            }

            IGame game = GameLoader.Load(storyPath);

            try
            {
                if (SaveFile.ReadSection(FilePath, SaveFile.PlaceSection) is byte[] json &&
                    JsonSerializer.Deserialize<Details>(json) is Details details &&
                    await game.ContinueAsync(FilePath))
                {
                    game.RestoreRooms(details.Rooms);
                    game.RestoreUpperWindow(details.UpperWindow);

                    byte[]? memory = SaveFile.ReadSection(FilePath, SaveFile.HistorySection);

                    if (SavedMap.Read(FilePath, game.StoryId) is SavedMap saved)
                    {
                        map.Restore(saved);
                    }

                    // it may not have been known yet
                    if (game.Location == null)
                    {
                        shadow ??= game.CreateShadow(canSave: true);

                        await shadow.LocateAsync(game);

                        map.Record(null, "", game.Location, "");
                    }

                    return new KeptGame(game, details.Texts, memory, DateTime.UtcNow - File.GetLastWriteTimeUtc(FilePath));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // as for a file that isn't a save of this game
            }

            await game.DisposeAsync();

            return null;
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
            if (shadow != null)
            {
                await shadow.DisposeAsync();
            }

            GC.SuppressFinalize(this);
        }
    }

    /// <summary>A game that goes on from the player's place (<see cref="KeptPlace"/>).</summary>
    /// <param name="Texts">What was printed and entered up to there.</param>
    /// <param name="Memory">What the assistant remembers. Null if the game was played without one.</param>
    /// <param name="Age">How long ago the player entered the last line.</param>
    public record KeptGame(IGame Game, IReadOnlyList<KeptText> Texts, byte[]? Memory, TimeSpan Age);

    /// <summary>A piece of text that was on the screen.</summary>
    /// <param name="Kind">What kind of text it is, for whoever shows it.</param>
    public record KeptText(string Kind, string Text, List<ZTextRun> Runs)
    {
        public static KeptText From(string kind, ZText text) => new(kind, text.Text, [.. text.Runs]);

        public ZText ToZText() => new(Text, Runs);
    }
}
