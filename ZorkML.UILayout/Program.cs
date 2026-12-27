using UILayout;

namespace ZorkML.UILayout
{
    internal class Program
    {
        /// <summary>
        /// Usage: ZorkML.UILayout [game] [--direct] [--cheat] [--model file] [--games folder]. The game is a story file, or
        /// the name of one in the games folder, or the start of it; without one, the player chooses in the window.
        /// </summary>
        [STAThread]
        static void Main(string[] args)
        {
            CommandLine commandLine = new(args, "--direct", "--cheat");
            AppSettings settings = AppSettings.Load();
            GameLibrary library = new(commandLine.ValueOf("--games") ?? settings.GamesFolder);

            PlayOptions options = new(commandLine.Has("--direct"), commandLine.Has("--cheat"));
            ModelStore store = new(settings);
            string? modelPath = commandLine.ValueOf("--model");
            bool isModelThere = store.TryOverride(ModelKind.LanguageModel, modelPath);

            // our image sheets (UILayout's defaults and the game fonts), loaded as the window attaches
            GpuLayout layout = new() { ImageAssembly = typeof(Program).Assembly };

            using LayoutWindow window = new("ZorkML", 1000, 750, layout);

            using VoiceControl voice = new(settings, store);
            using ModelDownloads downloads = new(store);
            using LlamaServer server = new(() => store.Find(ModelKind.LanguageModel));

            GameScreen screen = new(settings, library, options, voice, store, downloads, server)
            {
                GameStarted = storyPath => window.Title = $"ZorkML - {Path.GetFileNameWithoutExtension(storyPath)}",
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

            window.Run();

            screen.Stop(TimeSpan.FromSeconds(5));
        }
    }
}
