using ZorkML;

namespace ZorkMLConsole
{
    /// <summary>
    /// Console front end for ZorkML: reads the player's lines and prints what comes back. Everything else is in
    /// the ZorkML library.
    /// </summary>
    internal class Program
    {
        static async Task Main(string[] args)
        {
            bool direct = args.Contains("--direct");
            string? storyPath = args.FirstOrDefault(arg => !arg.StartsWith("--"));

            if (storyPath == null)
            {
                Console.WriteLine("Usage: ZorkMLConsole <story file> [--direct]");
                Console.WriteLine("  --direct  play the game yourself, with no LLM");
                return;
            }

            if (direct)
            {
                await PlayDirectAsync(storyPath);
                return;
            }

            await PlayWithLlmAsync(storyPath);
        }

        /// <summary>
        /// Plays a story file straight from the console, with no LLM involved.
        /// </summary>
        static async Task PlayDirectAsync(string storyPath)
        {
            await using ZGame game = new(storyPath);

            Console.WriteLine(await game.StartAsync());

            while (!game.IsFinished)
            {
                Console.Write(game.InputMode == ZInputMode.Key ? "[key] " : "> ");
                string? command = Console.ReadLine();

                if (command == null)
                {
                    break;
                }

                string reply = await game.SendAsync(command);

                Console.WriteLine(reply);
            }
        }

        /// <summary>
        /// Plays a story file with the LLM in between: the player talks to the model, and the model sends
        /// commands to the game. A line starting with "!" goes straight to the game.
        /// </summary>
        static async Task PlayWithLlmAsync(string storyPath)
        {
            await using GameSession session = await GameSession.StartAsync(storyPath);

            session.Agent.CommandExecuted += (command, reply) =>
            {
                WriteColored($"> {command}", ConsoleColor.DarkGray);
                Console.WriteLine(reply);
                Console.WriteLine();
            };

            Console.WriteLine(session.IntroText);
            Console.WriteLine();

            Console.WriteLine($"Playing with {session.ModelName}. Start a line with ! to send it straight to the " +
                              "game; type 'exit' to stop.");
            Console.WriteLine($"Transcript: {session.LogPath}\n");

            while (!session.Game.IsFinished)
            {
                if (session.Game.Status is ZStatusLine status)
                {
                    WriteColored($"[{status}]", ConsoleColor.DarkCyan);
                }

                Console.Write("You: ");
                string? input = Console.ReadLine()?.Trim();

                if (input == null || input.Equals("exit", StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                if (input.Length == 0)
                {
                    continue;
                }

                Console.WriteLine();

                string reply = await session.RespondAsync(input);

                if (!string.IsNullOrWhiteSpace(reply))
                {
                    WriteColored($"Assistant: {reply}\n", ConsoleColor.Yellow);
                }
            }
        }

        static void WriteColored(string text, ConsoleColor color)
        {
            Console.ForegroundColor = color;
            Console.WriteLine(text);
            Console.ResetColor();
        }
    }
}
