using ZorkML;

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
            await using ZGame game = new(storyPath);

            ZText intro = await game.StartAsync();

            WriteGameText(intro);

            // it isn't shown here, but "goto" needs it
            GameMap map = new();

            await using DirectLines lines = new(game, map, storyPath);

            await lines.LocateAsync();

            map.Record(null, "look", game.Location, intro.Text);

            while (!game.IsFinished)
            {
                Console.Write(game.InputMode == ZInputMode.Key ? "[key] " : "> ");
                string? line = Console.ReadLine();

                if (line == null)
                {
                    break;
                }

                if (await lines.FindPlaceAsync(line) is string place)
                {
                    string problem = await lines.WalkAsync(place, WalkStepAsync);

                    if (problem.Length > 0)
                    {
                        WriteColored($"({problem})", ConsoleColor.DarkGray);
                    }

                    continue;
                }

                Shortcuts.Result fitted = await lines.FitAsync(line);

                if (fitted.Command is not string command)
                {
                    WriteColored($"({fitted.Message})", ConsoleColor.DarkGray);

                    continue;
                }

                if (fitted.IsOther)
                {
                    WriteColored($"> {command}", ConsoleColor.DarkGray);
                }

                await SendAsync(command);
            }

            async Task WalkStepAsync(string command)
            {
                WriteColored($"> {command}", ConsoleColor.DarkGray);

                await SendAsync(command);
            }

            async Task SendAsync(string command)
            {
                bool isKey = game.InputMode == ZInputMode.Key;
                ZLocation? before = game.Location;

                ZText reply = await game.SendAsync(command);

                await lines.LocateAsync();

                if (isKey)
                {
                    map.RecordKey(game, before, reply.Text);
                }
                else
                {
                    map.RecordTurn(game, before, command, reply.Text);
                }

                WriteGameText(reply);
            }
        }

        /// <summary>
        /// Plays a story file with the LLM's help: it answers questions, and suggests a command when the game doesn't
        /// understand the player's. A line starting with "!" goes straight to the game.
        /// </summary>
        static async Task PlayWithLlmAsync(string storyPath, LlamaServer server)
        {
            await using GameSession session = await GameSession.StartAsync(storyPath, server);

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

            string model = session.ModelName is string name
                ? $"Playing with {name}. Start a line with ! to send it straight to the game."
                : "There's no language model to answer questions, so everything goes straight to the game. You can download one " +
                  "in the settings of ZorkML's window.";

            Console.WriteLine($"{model} Type 'exit' to stop.");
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
                    string hint = session.Agent.IsOfferOpen ? GameAgent.OfferHint : "";

                    WriteColored($"Assistant: {reply}{hint}\n", ConsoleColor.Yellow);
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
