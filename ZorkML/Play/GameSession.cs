using ZorkML.LanguageModel;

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

        // sooner than this, the player still knows what happened, and the text is on the screen
        private static readonly TimeSpan MinRecapAge = TimeSpan.FromHours(3);

        // for a model that has nothing else to go on
        private const int MaxLastTexts = 10;

        private readonly LlamaChatClient chatClient;
        private readonly ShadowGame shadow;
        private readonly StreamWriter log;

        private GameSession(string storyPath, ZGame game, GameMap map, LlamaServer server, string logFolder)
        {
            Game = game;
            ModelName = server.ModelName;

            Directory.CreateDirectory(logFolder);
            LogPath = Path.Combine(logFolder,
                $"{Path.GetFileNameWithoutExtension(storyPath)}-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            log = new StreamWriter(LogPath) { AutoFlush = true };

            chatClient = new LlamaChatClient(server);
            shadow = new ShadowGame(storyPath);
            Agent = new GameAgent(chatClient, game, LlamaServer.ContextSize, log, shadow, SummarizeAtTokens,
                                  () => server.MustLoad, () => server.HasModel)
            {
                Map = map,
                IsHistorySavedWithGame = true,
            };
        }

        public ZGame Game { get; }

        /// <summary>Raises <see cref="GameAgent.CommandExecuted"/> for every command sent to the game.</summary>
        public GameAgent Agent { get; }

        /// <summary>The game's opening text. Empty if the game goes on from an earlier time.</summary>
        public ZText IntroText { get; private init; } = ZText.Plain("");

        /// <summary>What was printed and entered before, if the game goes on from an earlier time. Otherwise null.</summary>
        public IReadOnlyList<KeptText>? EarlierTexts { get; private init; }

        /// <summary>The model at the start of the game; null if there was none. The game can be played without.</summary>
        public string? ModelName { get; }

        /// <summary>The transcript of everything exchanged with the model and the game.</summary>
        public string LogPath { get; }

        /// <summary>
        /// Loads the story and runs it up to its first input request, or goes on where the player left it. The model is loaded in the meantime, and after that.
        /// </summary>
        /// <param name="server">Runs the model. It's left running when the game is over.</param>
        /// <param name="logFolder">Where to write the transcript; by default <see cref="AppSettings.LogFolder"/>.</param>
        /// <param name="place">The player's place in the game, to go on from if there's one. Null to start at the beginning.</param>
        public static async Task<GameSession> StartAsync(string storyPath, LlamaServer server, string? logFolder = null,
            KeptPlace? place = null)
        {
            logFolder ??= AppSettings.LogFolder;

            _ = Task.Run(server.PreloadAsync);

            GameMap map = new() { IsSavedWithGame = true };

            KeptGame? kept = place == null ? null : await place.ContinueAsync(map);

            ZGame game = kept?.Game ?? new ZGame(storyPath);

            try
            {
                if (kept != null)
                {
                    GameSession continued = new(storyPath, game, map, server, logFolder) { EarlierTexts = kept.Texts };

                    IEnumerable<string> printed = kept.Texts.Where(text => text.Kind == nameof(OutputKind.Game)).Select(text => text.Text);

                    continued.Agent.Continue(kept.History, string.Join('\n', printed.TakeLast(MaxLastTexts)), kept.Age >= MinRecapAge);

                    return continued;
                }

                ZText introText = await game.StartAsync();

                GameSession session = new(storyPath, game, map, server, logFolder) { IntroText = introText };

                await session.shadow.LocateAsync(game);

                session.Agent.Begin(introText.Text);

                return session;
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
