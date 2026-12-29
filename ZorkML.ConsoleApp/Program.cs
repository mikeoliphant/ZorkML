using ZorkML;
using ZorkML.GameAssistant;
using ZorkML.LanguageModel;

namespace ZorkML.ConsoleApp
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
            string? modelPath = commandLine.ValueOf("--model");
            AppSettings settings = AppSettings.Load();
            ModelStore store = new(settings);
            GameLibrary library = new(commandLine.ValueOf("--games") ?? settings.GamesFolder);

            if (library.FindOne(commandLine.Game, out string message) is not string storyPath)
            {
                Console.WriteLine($"{message}{Environment.NewLine}");
                Console.WriteLine("Usage: ZorkML.ConsoleApp <game> [--direct] [--model <file>] [--games <folder>]");
                Console.WriteLine("  <game>            a story file, or the name of one in the games folder (the start is enough)");
                Console.WriteLine("  --direct          play the game yourself, with no LLM");
                Console.WriteLine("  --model <file>    the language model to use this time, a .gguf file (default: the one in ZorkML's settings)");
                Console.WriteLine("  --games <folder>  the games folder to use this time");
                return;
            }

            if (direct)
            {
                await PlayDirectAsync(storyPath);
                return;
            }

            if (!store.TryOverride(ModelKind.LanguageModel, modelPath))
            {
                Console.WriteLine($"There's no language model at {modelPath}.");
                return;
            }

            using LlamaServer server = new(() => store.Find(ModelKind.LanguageModel));

            await PlayWithLlmAsync(storyPath, server);
        }

        /// <summary>
        /// Plays a story file straight from the console, with no LLM involved.
        /// </summary>
        static async Task PlayDirectAsync(string storyPath)
        {
            await using GameSession session = await GameSession.StartAsync(storyPath);

            session.Notice += message => WriteColored($"({message})", ConsoleColor.DarkGray);

            session.CommandExecuted += (command, reply, isTyped) =>
            {
                if (!isTyped)
                {
                    WriteColored($"> {command}", ConsoleColor.DarkGray);
                }

                WriteGameText(reply);
            };

            WriteGameText(session.IntroText);

            while (!session.Game.IsFinished)
            {
                bool wantsKey = session.Game.InputMode == ZInputMode.Key;

                Console.Write(wantsKey ? "[key] " : "> ");
                string? line = Console.ReadLine();

                if (line == null)
                {
                    break;
                }

                if (wantsKey)
                {
                    WriteGameText(await session.SendKeyAsync(line));
                }
                else
                {
                    await session.RespondAsync(line);
                }
            }
        }

        /// <summary>
        /// Plays a story file with the LLM's help: it answers questions, and suggests a command when the game doesn't
        /// understand the player's. A line starting with "!" goes straight to the game.
        /// </summary>
        static async Task PlayWithLlmAsync(string storyPath, LlamaServer server)
        {
            await using GameSession session = await GameSession.StartAsync(storyPath, Assistant.With(server));

            // the player's own line is already on screen; only a suggestion they accepted is shown
            session.CommandExecuted += (command, reply, asTyped) =>
            {
                if (!asTyped)
                {
                    WriteColored($"> {command}", ConsoleColor.DarkGray);
                }

                WriteGameText(reply);
                Console.WriteLine();
            };

            session.Notice += message => WriteColored($"({message})\n", ConsoleColor.DarkGray);
            session.Assistant!.Notice += message => WriteColored($"({message})\n", ConsoleColor.DarkGray);

            WriteGameText(session.IntroText);
            Console.WriteLine();

            string model = session.Assistant.Name is string name
                ? $"Playing with {name}. Start a line with ! to send it straight to the game."
                : "There's no language model to answer questions, so everything goes straight to the game. You can download one " +
                  "in the settings of ZorkML's window.";

            Console.WriteLine($"{model} Type 'exit' to stop.");
            Console.WriteLine($"Transcript: {session.LogPath}\n");

            void writeReply(string reply) =>
                WriteColored($"Assistant: {reply}{(session.Assistant.IsOfferOpen ? GameSession.OfferHint : "")}\n", ConsoleColor.Yellow);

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

                if (await HelpAsync(session) is { Length: > 0 } help)
                {
                    Console.WriteLine("\n");

                    writeReply(help);

                    Console.Write("You: ");
                }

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
                    writeReply(reply);
                }
            }
        }

        /// <summary>Has the model help with the last line, if it needs any, until the player types something.</summary>
        static async Task<string> HelpAsync(GameSession session)
        {
            using CancellationTokenSource stop = new();

            string help = await session.HelpAsync(WaitForKeyAsync(stop.Token));

            stop.Cancel();

            return help;
        }

        /// <summary>Waits until there's a key to read, or for ever if the input comes from a file.</summary>
        static async Task WaitForKeyAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested && (Console.IsInputRedirected || !Console.KeyAvailable))
            {
                await Task.Delay(50, CancellationToken.None);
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
