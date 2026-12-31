using UILayout;
using ZorkML.GameAssistant;
using ZorkML.LanguageModel;
using ZorkML.UI;

namespace ZorkML.Desktop
{
    internal class Program
    {
        private const int WindowWidth = 1000;
        private const int WindowHeight = 750;

        // a usual phone, upright
        private const int PhoneWidth = 411;
        private const int PhoneHeight = 860;

        // for a game to end, also when the language model is busy
        private static readonly TimeSpan MaxEndTime = TimeSpan.FromSeconds(5);

        /// <summary>
        /// Usage: ZorkML.Desktop [game] [--direct] [--cheat] [--model file] [--games folder] [--phone]. The game is a story file, or
        /// the name of one in the games folder, or the start of it; without one, it goes on with the last one, or the player chooses
        /// in the window. With --phone, it's the app as on a phone, without the models.
        /// </summary>
        [STAThread]
        static void Main(string[] args)
        {
            CommandLine commandLine = new(args, "--direct", "--cheat", "--phone");
            AppSettings settings = AppSettings.Load();
            GameLibrary library = new(commandLine.ValueOf("--games") ?? settings.GamesFolder);
            bool isPhone = commandLine.Has("--phone");

            // our image sheets (UILayout's defaults and the game fonts), loaded as the window attaches
            UpdatingLayout layout = new() { ImageAssembly = typeof(PhoneApp).Assembly };

            using LayoutWindow window = new("ZorkML", isPhone ? PhoneWidth : WindowWidth, isPhone ? PhoneHeight : WindowHeight, layout);
            window.Host.RedrawOnlyWhenDirty = true;

            if (isPhone)
            {
                Run(window, layout, new WindowPhone(layout, settings), settings, new LocalGame(settings, library), commandLine, "");

                return;
            }

            ModelStore store = new(settings);
            string? modelPath = commandLine.ValueOf("--model");
            string problem = store.TryOverride(ModelKind.LanguageModel, modelPath) ? "" : $"There's no language model at {modelPath}.";

            using VoiceControl voice = new(settings, store);
            using ModelDownloads downloads = new(store);
            using LlamaServer server = new(() => store.Find(ModelKind.LanguageModel));

            LlamaServer? usedServer = commandLine.Has("--direct") ? null : server;
            Func<GameSession, IGameAssistant>? createAssistant = usedServer == null ? null : Assistant.With(usedServer);

            DesktopPlatform platform = new(layout, settings, voice, store, downloads, usedServer)
            {
                GameChanged = game => window.Title = game != null ? $"ZorkML - {game}" : "ZorkML",
            };

            Run(window, layout, platform, settings, new LocalGame(settings, library, createAssistant, commandLine.Has("--cheat")), commandLine,
                problem);
        }

        /// <summary>Runs the app until its window is closed.</summary>
        /// <param name="problem">Something to tell the player first, or empty.</param>
        private static void Run(LayoutWindow window, UpdatingLayout layout, WindowPlatform platform, AppSettings settings, LocalGame game,
                                CommandLine commandLine, string problem)
        {
            string? storyPath = null;

            if (commandLine.Game is string name)
            {
                storyPath = game.Library.FindOne(name, out string message);

                if (storyPath == null)
                {
                    problem = message;
                }
            }

            PhoneApp app = new(platform, layout, settings, game, storyPath);

            platform.App = app;
            platform.Start();

            layout.Updating = platform.Update;

            if (problem.Length > 0)
            {
                layout.ShowContinuePopup(problem);
            }

            app.Show();

            window.Run();

            app.Close(MaxEndTime);
        }

        /// <summary>A layout that says when it's updated.</summary>
        private class UpdatingLayout : GpuLayout
        {
            public Action? Updating { get; set; }

            public override void Update(float secondsElapsed)
            {
                Updating?.Invoke();

                base.Update(secondsElapsed);
            }
        }
    }
}
