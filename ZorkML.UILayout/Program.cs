using UILayout;

namespace ZorkML.UILayout
{
    internal class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            bool direct = args.Contains("--direct");
            bool cheat = args.Contains("--cheat");
            int modelArg = Array.IndexOf(args, "--model");
            string? modelName = (modelArg >= 0 && modelArg + 1 < args.Length) ? args[modelArg + 1] : null;
            string? storyPath = args.Where((arg, i) => !arg.StartsWith("--") && (modelArg < 0 || i != modelArg + 1))
                                    .FirstOrDefault();

            // our image sheets (UILayout's defaults and the game fonts), loaded as the window attaches
            GpuLayout layout = new() { ImageAssembly = typeof(Program).Assembly };

            using LayoutWindow window = new("ZorkML", 1000, 750, layout);

            GameRunner runner = new();

            layout.RootUIElement = new GameScreen(runner);

            if (storyPath == null)
            {
                runner.Fail("Usage: ZorkML.UILayout <story file> [--direct] [--cheat] [--model <name>]\n" +
                            "  --direct        play the game yourself, with no LLM\n" +
                            "  --cheat         start with the whole map filled in (Infocom's version 3 games only)\n" +
                            $"  --model <name>  the Ollama model to use (default {GameSession.DefaultModelName})");
            }
            else
            {
                window.Title = $"ZorkML - {Path.GetFileNameWithoutExtension(storyPath)}";

                runner.Start(storyPath, direct, modelName, cheat);
            }

            window.Run();

            runner.Stop(TimeSpan.FromSeconds(5));
        }
    }
}
