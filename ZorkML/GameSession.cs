using OllamaSharp;
using OllamaSharp.Models;

namespace ZorkML
{
    /// <summary>
    /// A game played through the LLM: the story, the Ollama server and client, the agent and the transcript, set
    /// up and torn down together. A front end only has to show text and pass on the player's input.
    /// </summary>
    public class GameSession : IAsyncDisposable
    {
        public const string DefaultModelName = "qwen3.5:9b";

        /// <summary>The model's context window in tokens (Ollama's num_ctx).</summary>
        public const int ContextSize = 32768;

        /// <summary>
        /// How big a prompt can get, in tokens, before the oldest half of what the model remembers is summarized. A trade
        /// between speed and detail, which suits a graphics card with 10 GB of memory; a faster one could do with more.
        /// </summary>
        public const int SummarizeAtTokens = 15000;

        // not "localhost": on Windows, each new connection to that takes .NET 2 seconds
        public static readonly Uri DefaultOllamaUri = new("http://127.0.0.1:11434");

        private readonly OllamaServer server;
        private readonly OllamaApiClient ollama;
        private readonly ShadowGame shadow;
        private readonly StreamWriter log;

        private GameSession(string storyPath, ZGame game, OllamaServer server, ZText introText, string modelName,
                            string logFolder)
        {
            Game = game;
            IntroText = introText;
            ModelName = modelName;
            this.server = server;

            Directory.CreateDirectory(logFolder);
            LogPath = Path.Combine(logFolder,
                $"{Path.GetFileNameWithoutExtension(storyPath)}-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            log = new StreamWriter(LogPath) { AutoFlush = true };

            ollama = new OllamaApiClient(DefaultOllamaUri, ModelName);
            shadow = new ShadowGame(storyPath);
            Agent = new GameAgent(ollama, game, ContextSize, log, shadow, SummarizeAtTokens, IsModelLoadedAsync);
            Agent.Map.FilePath = GameMap.FilePathFor(game);
            Agent.HistoryPath = SavedHistory.FilePathFor(game);

            Agent.Begin(introText.Text);
        }

        public ZGame Game { get; }

        /// <summary>Raises <see cref="GameAgent.CommandExecuted"/> for every command sent to the game.</summary>
        public GameAgent Agent { get; }

        /// <summary>The game's opening text.</summary>
        public ZText IntroText { get; }

        public string ModelName { get; }

        /// <summary>The transcript of everything exchanged with the model and the game.</summary>
        public string LogPath { get; }

        /// <summary>
        /// Starts Ollama if needed, loads the story and runs it up to its first input request.
        /// </summary>
        /// <param name="modelName">The Ollama model to use; by default <see cref="DefaultModelName"/>.</param>
        /// <param name="logFolder">Where to write the transcript; by default a "logs" folder beside the app.</param>
        public static async Task<GameSession> StartAsync(string storyPath, string? modelName = null,
                                                         string? logFolder = null)
        {
            modelName ??= DefaultModelName;
            logFolder ??= Path.Combine(AppContext.BaseDirectory, "logs");

            ZGame game = new(storyPath);
            OllamaServer? server = null;

            try
            {
                server = await OllamaServer.EnsureRunningAsync(DefaultOllamaUri);

                ZText introText = await game.StartAsync();

                return new GameSession(storyPath, game, server, introText, modelName, logFolder);
            }
            catch
            {
                server?.Dispose();

                await game.DisposeAsync();

                throw;
            }
        }

        /// <summary>
        /// Handles a line from the player. A line starting with "!" goes straight to the game; anything else goes
        /// through the agent. Returns the model's reply to the player, which may be empty. The game's own text
        /// arrives through <see cref="GameAgent.CommandExecuted"/>.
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
        /// Has Ollama load the model now, so that the first question doesn't have to wait for it. If that fails, the question
        /// will show it.
        /// </summary>
        public async Task LoadModelAsync()
        {
            // the same context size as for questions, or it would be loaded again
            GenerateRequest request = new()
            {
                Model = ModelName,
                Prompt = "",
                Options = new RequestOptions { NumCtx = ContextSize },
            };

            try
            {
                await foreach (GenerateResponseStream? _ in ollama.GenerateAsync(request))
                {
                }
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// Whether Ollama has the model in memory. It unloads a model that hasn't been used for a while (5 minutes by
        /// default), and doesn't list one that is still being loaded.
        /// </summary>
        private async Task<bool> IsModelLoadedAsync()
        {
            // Ollama lists a model without a tag as "latest"
            string fullName = ModelName.Contains(':') ? ModelName : ModelName + ":latest";

            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(3));

            try
            {
                IEnumerable<RunningModel> models = await ollama.ListRunningModelsAsync(timeout.Token);

                return models.Any(model => string.Equals(model.Name, fullName, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception)
            {
                // it's only for a message: if something is wrong, the request itself will show it
                return true;
            }
        }

        /// <summary>
        /// Drops what the model is working on, for a game that's being left: a call that waits for it fails. The model
        /// can't be used after this; <see cref="DisposeAsync"/> is still needed.
        /// </summary>
        public void Abandon() => ollama.Dispose();

        public async ValueTask DisposeAsync()
        {
            await Game.DisposeAsync();
            await shadow.DisposeAsync();

            ollama.Dispose();
            await log.DisposeAsync();

            // last, so that it frees VRAM only once nothing is using the model
            server.Dispose();
        }
    }
}
