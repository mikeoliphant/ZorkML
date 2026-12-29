namespace ZorkML
{
    /// <summary>
    /// The player's lines for a game that's played without <see cref="GameAgent"/>, which does the same: puts them in words that the
    /// game knows ("sw" for "southwest"), and handles "again" and "oops" (<see cref="Shortcuts"/>). Not to be used while the game is
    /// handling a line.
    /// </summary>
    public class DirectLines : IAsyncDisposable
    {
        // a line that starts with it is for the game exactly as it is
        private const char AsTyped = '!';

        private readonly ZGame game;
        private readonly GameMap map;
        private readonly ShadowGame shadow;
        private readonly Shortcuts shortcuts;

        // the last command sent to the game, for "again" and "oops"
        private string? lastCommand;

        /// <param name="game">The game, which must have started.</param>
        /// <param name="map">Its map, which has to be kept up to date.</param>
        public DirectLines(ZGame game, GameMap map, string storyPath)
        {
            this.game = game;
            this.map = map;

            shadow = new ShadowGame(storyPath);
            shortcuts = new Shortcuts(new GameDictionary(game));
        }

        /// <summary>The place that a line says to go to (<see cref="Walker.PlaceIn"/>); null if it isn't about that.</summary>
        public async Task<string?> FindPlaceAsync(string line) =>
            Walker.PlaceIn(line, map) is string place && await shadow.IsAtCommandPromptAsync(game) ? place : null;

        /// <summary>Goes there (<see cref="Walker.WalkAsync"/>).</summary>
        public Task<string> WalkAsync(string place, Func<string, Task> sendAsync) =>
            new Walker(game, map, shadow).WalkAsync(place, command =>
            {
                lastCommand = command;

                return sendAsync(command);
            });

        /// <summary>What to send to the game for a line, or what to tell the player instead. It's taken to be sent.</summary>
        public async Task<Shortcuts.Result> FitAsync(string line)
        {
            // so is a key, and an answer to a question of the game's own, such as whether to quit
            if (!await shadow.IsAtCommandPromptAsync(game))
            {
                return new Shortcuts.Result(line);
            }

            Shortcuts.Result fitted = line.StartsWith(AsTyped)
                ? new Shortcuts.Result(line[1..].Trim())
                : shortcuts.Find(line, lastCommand) ?? new Shortcuts.Result(shortcuts.UseKnownWords(line));

            lastCommand = fitted.Command ?? lastCommand;

            return fitted;
        }

        /// <summary>Has the game know which room the player is in (<see cref="ShadowGame.LocateAsync"/>).</summary>
        public Task LocateAsync() => shadow.LocateAsync(game);

        /// <summary>Puts what came of a line on the map.</summary>
        /// <param name="before">Where the player was before it.</param>
        /// <param name="isKey">Whether it was a key that the game waited for.</param>
        public async Task RecordAsync(ZLocation? before, string command, string gameReply, bool isKey)
        {
            await LocateAsync();

            if (isKey)
            {
                map.RecordKey(game, before, gameReply);

                return;
            }

            map.RecordTurn(game, before, command, gameReply);

            await shadow.LinkBackAsync(game, map);
        }

        public ValueTask DisposeAsync() => shadow.DisposeAsync();
    }
}
