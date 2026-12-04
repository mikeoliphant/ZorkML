using UILayout;

namespace ZorkML.UILayout
{
    internal class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            bool direct = args.Contains("--direct");
            string? storyPath = args.FirstOrDefault(arg => !arg.StartsWith("--"));

            MonoGameLayout layout = new();

            using LayoutWindow window = new("ZorkML", 1000, 750, layout);

            GameRunner runner = new();

            layout.RootUIElement = new GameScreen(runner);

            if (storyPath == null)
            {
                runner.Fail("Usage: ZorkML.UILayout <story file> [--direct]\n" +
                            "  --direct  play the game yourself, with no LLM");
            }
            else
            {
                window.Title = $"ZorkML - {Path.GetFileNameWithoutExtension(storyPath)}";

                runner.Start(storyPath, direct);
            }

            window.Run();

            runner.Stop(TimeSpan.FromSeconds(5));
        }
    }
}
