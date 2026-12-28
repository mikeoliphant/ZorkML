using UILayout;
using ZorkML.UI;

namespace ZorkML.Desktop
{
    internal class Program
    {
        // a usual phone, upright
        private const int PhoneWidth = 411;
        private const int PhoneHeight = 860;

        /// <summary>
        /// Usage: ZorkML.Desktop [game] [--direct] [--cheat] [--model file] [--games folder] [--phone]. The game is a story file, or
        /// the name of one in the games folder, or the start of it; without one, it goes on with the last one, or the player chooses in the window. With --phone, it's the app as on a phone, without the model.
        /// </summary>
        [STAThread]
        static void Main(string[] args)
        {
            CommandLine commandLine = new(args, "--direct", "--cheat", "--phone");
            AppSettings settings = AppSettings.Load();
            GameLibrary library = new(commandLine.ValueOf("--games") ?? settings.GamesFolder);

            if (commandLine.Has("--phone"))
            {
                RunPhone(commandLine, settings, library);

                return;
            }

            PlayOptions options = new(commandLine.Has("--direct"), commandLine.Has("--cheat"));
            ModelStore store = new(settings);
            string? modelPath = commandLine.ValueOf("--model");
            bool isModelThere = store.TryOverride(ModelKind.LanguageModel, modelPath);

            // our image sheets (UILayout's defaults and the game fonts), loaded as the window attaches
            GpuLayout layout = new() { ImageAssembly = typeof(PhoneApp).Assembly };

            using LayoutWindow window = new("ZorkML", 1000, 750, layout);
            window.Host.RedrawOnlyWhenDirty = true;

            using VoiceControl voice = new(settings, store);
            using ModelDownloads downloads = new(store);
            using LlamaServer server = new(() => store.Find(ModelKind.LanguageModel));

            GameScreen screen = new(settings, library, options, voice, store, downloads, server)
            {
                GameStarted = game => window.Title = $"ZorkML - {game}",
            };

            layout.RootUIElement = screen;

            if (!isModelThere)
            {
                screen.ShowError($"There's no language model at {modelPath}.");
            }
            else if (commandLine.Game is string name)
            {
                if (library.FindOne(name, out string message) is string storyPath)
                {
                    screen.StartGame(storyPath);
                }
                else
                {
                    screen.ShowError(message);
                }
            }
            else if (settings.LastGame is string lastGame && File.Exists(lastGame))
            {
                screen.StartGame(lastGame);
            }

            window.Run();

            screen.Stop(TimeSpan.FromSeconds(5));
        }

        /// <summary>Runs the app as it is on a phone, in a window of that size.</summary>
        private static void RunPhone(CommandLine commandLine, AppSettings settings, GameLibrary library)
        {
            PhoneLayout layout = new() { ImageAssembly = typeof(PhoneApp).Assembly };

            using LayoutWindow window = new("ZorkML", PhoneWidth, PhoneHeight, layout);
            window.Host.RedrawOnlyWhenDirty = true;

            string message = "";
            string? storyPath = commandLine.Game is string name ? library.FindOne(name, out message) : null;

            WindowPhone phone = new(layout);
            PhoneApp app = new(phone, layout, settings, library, storyPath);

            phone.App = app;
            layout.Updating = phone.Update;

            if (message.Length > 0 && storyPath == null)
            {
                layout.ShowContinuePopup(message);
            }

            app.Show();

            window.Run();

            app.Close();
        }

        /// <summary>A layout that says when it's updated.</summary>
        private class PhoneLayout : GpuLayout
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
