namespace ZorkML
{
    /// <summary>
    /// Keeps the player's place in a Glulx game. It doesn't try anything out yet, and says that there's no telling.
    /// </summary>
    public class GlrShadowGame : IShadowGame
    {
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

        public Task LocateAsync(IGame game) => Task.CompletedTask;

        public Task LinkBackAsync(IGame game, GameMap map) => Task.CompletedTask;

        public ValueTask DisposeAsync()
        {
            GC.SuppressFinalize(this);

            return ValueTask.CompletedTask;
        }
    }
}
