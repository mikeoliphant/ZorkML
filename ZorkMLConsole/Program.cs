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
            CommandLine commandLine = new(args, "--direct");
            bool direct = commandLine.Has("--direct");
            string? modelName = commandLine.ValueOf("--model");
            GameLibrary library = new(commandLine.ValueOf("--games") ?? AppSettings.Load().GamesFolder);

            if (library.FindOne(commandLine.Game, out string message) is not string storyPath)
            {
                Console.WriteLine($"{message}{Environment.NewLine}");
                Console.WriteLine("Usage: ZorkMLConsole <game> [--direct] [--model <name>] [--games <folder>]");
                Console.WriteLine("  <game>            a story file, or the name of one in the games folder (the start is enough)");
                Console.WriteLine("  --direct          play the game yourself, with no LLM");
                Console.WriteLine($"  --model <name>    the Ollama model to use (default {GameSession.DefaultModelName})");
                Console.WriteLine("  --games <folder>  the games folder to use this time");
                return;
            }

            if (direct)
            {
                await PlayDirectAsync(storyPath);
                return;
            }

            await PlayWithLlmAsync(storyPath, modelName);
        }

        /// <summary>
        /// Plays a story file straight from the console, with no LLM involved.
        /// </summary>
        static async Task PlayDirectAsync(string storyPath)
        {
            await using ZGame game = new(storyPath);

            WriteGameText(await game.StartAsync());

            while (!game.IsFinished)
            {
                Console.Write(game.InputMode == ZInputMode.Key ? "[key] " : "> ");
                string? command = Console.ReadLine();

                if (command == null)
                {
                    break;
                }

                ZText reply = await game.SendAsync(command);

                WriteGameText(reply);
            }
        }

        /// <summary>
        /// Plays a story file with the LLM's help: it answers questions, and suggests a command when the game doesn't
        /// understand the player's. A line starting with "!" goes straight to the game.
        /// </summary>
        static async Task PlayWithLlmAsync(string storyPath, string? modelName)
        {
            await using GameSession session = await GameSession.StartAsync(storyPath, modelName);

            // the player's own line is already on screen; only a suggestion they accepted is shown
            session.Agent.CommandExecuted += (command, reply, asTyped) =>
            {
                if (!asTyped)
                {
                    WriteColored($"> {command}", ConsoleColor.DarkGray);
                }

                WriteGameText(reply);
                Console.WriteLine();
            };

            session.Agent.Notice += message => WriteColored($"({message})\n", ConsoleColor.DarkGray);

            WriteGameText(session.IntroText);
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
                else if (session.Game.Location is ZLocation room)
                {
                    WriteColored($"[{room.Name}]", ConsoleColor.DarkCyan);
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

        /// <summary>
        /// Writes the game's text and a line break, with bold (such as room headings) in a brighter colour.
        /// </summary>
        static void WriteGameText(ZText text)
        {
            foreach (ZTextRun run in text.Runs)
            {
                if ((run.Style & ZTextStyle.Bold) != 0)
                {
                    Console.ForegroundColor = ConsoleColor.White;
                }

                Console.Out.Write(text.Text.AsSpan(run.Start, run.Length));
                Console.ResetColor();
            }

            Console.WriteLine();
        }

        static void WriteColored(string text, ConsoleColor color)
        {
            Console.ForegroundColor = color;
            Console.WriteLine(text);
            Console.ResetColor();
        }
    }
}
