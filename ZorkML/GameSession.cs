namespace ZorkML
{
    /// <summary>
    /// A game played through the LLM: the story, the agent and the transcript, set up and torn down together. A front end only
    /// has to show text and pass on the player's input, and keep the <see cref="LlamaServer"/>, for the next game too.
    /// </summary>
    public class GameSession : IAsyncDisposable
    {
        /// <summary>
        /// How big a prompt can get, in tokens, before the oldest half of what the model remembers is summarized. A trade
        /// between speed and detail, which suits a graphics card with 10 GB of memory; a faster one could do with more.
        /// </summary>
        public const int SummarizeAtTokens = 15000;

        private readonly LlamaChatClient chatClient;
        private readonly ShadowGame shadow;
        private readonly StreamWriter log;

        private GameSession(string storyPath, ZGame game, LlamaServer server, ZText introText, string logFolder)
        {
            Game = game;
            IntroText = introText;
            ModelName = server.ModelName;

            Directory.CreateDirectory(logFolder);
            LogPath = Path.Combine(logFolder,
                $"{Path.GetFileNameWithoutExtension(storyPath)}-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            log = new StreamWriter(LogPath) { AutoFlush = true };

            chatClient = new LlamaChatClient(server);
            shadow = new ShadowGame(storyPath);
            Agent = new GameAgent(chatClient, game, LlamaServer.ContextSize, log, shadow, SummarizeAtTokens,
                                  () => server.MustLoad, () => server.HasModel);
            Agent.Map.FilePath = GameMap.FilePathFor(game);
            Agent.HistoryPath = SavedHistory.FilePathFor(game);

            Agent.Begin(introText.Text);
        }

        public ZGame Game { get; }

        /// <summary>Raises <see cref="GameAgent.CommandExecuted"/> for every command sent to the game.</summary>
        public GameAgent Agent { get; }

        /// <summary>The game's opening text.</summary>
        public ZText IntroText { get; }

        /// <summary>The model at the start of the game; null if there was none. The game can be played without.</summary>
        public string? ModelName { get; }

        /// <summary>The transcript of everything exchanged with the model and the game.</summary>
        public string LogPath { get; }

        /// <summary>
        /// Loads the story and runs it up to its first input request. The model is loaded in the meantime, and after that.
        /// </summary>
        /// <param name="server">Runs the model. It's left running when the game is over.</param>
        /// <param name="logFolder">Where to write the transcript; by default a "logs" folder beside the app.</param>
        public static async Task<GameSession> StartAsync(string storyPath, LlamaServer server, string? logFolder = null)
        {
            logFolder ??= Path.Combine(AppContext.BaseDirectory, "logs");

            _ = Task.Run(server.PreloadAsync);

            ZGame game = new(storyPath);

            try
            {
                ZText introText = await game.StartAsync();

                return new GameSession(storyPath, game, server, introText, logFolder);
            }
            catch
            {
                await game.DisposeAsync();

                throw;
            }
        }

        /// <summary>
        /// Handles a line from the player. A line starting with "!" goes straight to the game; anything else goes
        /// through the agent, which sends it there too if there's no model. Returns the model's reply to the player,
        /// which may be empty. The game's own text arrives through <see cref="GameAgent.CommandExecuted"/>.
        /// </summary>
        public async Task<string> RespondAsync(string input)
        {
            input = input.Trim();

            if (input.Length == 0)
            {
                return "";
            }

            if (input.StartsWith('!'))
            {
                await Agent.SendDirectAsync(input[1..].Trim());

                return Agent.OfferRecap();
            }

            return await Agent.RespondAsync(input);
        }

        /// <summary>
        /// Drops what the model is working on, for a game that's being left: a call that waits for it fails. The model
        /// can't be used after this; <see cref="DisposeAsync"/> is still needed.
        /// </summary>
        public void Abandon() => chatClient.Dispose();

        public async ValueTask DisposeAsync()
        {
            await Game.DisposeAsync();
            await shadow.DisposeAsync();

            chatClient.Dispose();

            await log.DisposeAsync();
        }
    }
}
