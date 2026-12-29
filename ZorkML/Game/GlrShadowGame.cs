using GLR;

namespace ZorkML
{
    /// <summary>
    /// Keeps the player's place in a Glulx game, and finds rooms and ways for the map, with moves in a copy of the game. It doesn't
    /// try out other commands yet, and says that there's no telling.
    /// </summary>
    public class GlrShadowGame : IShadowGame
    {
        private GlrGame? copy;

        // how often the player's room was looked for in vain
        private int searches;

        public Task<string?> AskAsync(IGame game, string command) => Task.FromResult<string?>(null);

        public Task<ParserCheck?> CheckAsync(IGame game, string command) => Task.FromResult<ParserCheck?>(null);

        /// <remarks>There's no telling for sure yet, so a question is taken for one that the game wants an answer to.</remarks>
        public Task<bool> IsAtCommandPromptAsync(IGame game) =>
            Task.FromResult(game.InputMode == ZInputMode.Line && !((GlrGame)game).HasAsked);

        /// <summary>Keeps the place wherever the game waits for input, also in a menu.</summary>
        /// <exception cref="IOException">The file can't be written.</exception>
        /// <exception cref="UnauthorizedAccessException">The file can't be written.</exception>
        public async Task<bool> SaveAsync(IGame game, string path)
        {
            if (game.IsFinished)
            {
                return false;
            }

            await Task.Run(() => SaveFile.Create(path, SaveFile.StateSection, ((GlrGame)game).KeepState()));

            return true;
        }

        public async Task LocateAsync(IGame game)
        {
            if (game.Location != null || searches == ShadowGame.MaxSearches || !await IsAtCommandPromptAsync(game))
            {
                return;
            }

            try
            {
                if (!await ShadowGame.FindRoomAsync(game, MovesFrom((GlrGame)game)))
                {
                    searches++;
                }
            }
            catch (Exception)
            {
                // then the player's own first move shows it
                copy = null;
            }
        }

        public async Task LinkBackAsync(IGame game, GameMap map)
        {
            if (map.NewWay is not GameMap.OpenWay way || game.Location?.Id != way.Room || !await IsAtCommandPromptAsync(game))
            {
                return;
            }

            try
            {
                await ShadowGame.LinkBackAsync(game, map, way, MovesFrom((GlrGame)game));
            }
            catch (Exception)
            {
                // the map still has its guess
                copy = null;
            }
        }

        public async Task FindExitsAsync(IGame game, GameMap map)
        {
            if (game.Location is not ZLocation room || !map.NeedsExits(room) || !await IsAtCommandPromptAsync(game))
            {
                return;
            }

            try
            {
                GlrGame player = (GlrGame)game;
                GlrGame shadow = copy ??= player.Copy();

                shadow.SetTo(player.Capture(), player.KeepRooms());

                ZText description = await shadow.SendAsync("look");

                await ShadowGame.FindExitsAsync(game, map, room, description.Text, MovesFrom(player));
            }
            catch (Exception)
            {
                // then the map doesn't show any
                copy = null;
            }
        }

        /// <summary>Tries out lines, each from where the game is now. It returns the copy, after the line.</summary>
        private Func<string, KeptRooms, Task<IGame?>> MovesFrom(GlrGame game)
        {
            GlrGame shadow = copy ??= game.Copy();
            MachineState state = game.Capture();

            return async (line, known) =>
            {
                shadow.SetTo(state, known);

                await shadow.SendAsync(line);

                return shadow;
            };
        }

        public ValueTask DisposeAsync()
        {
            GC.SuppressFinalize(this);

            return ValueTask.CompletedTask;
        }
    }
}
