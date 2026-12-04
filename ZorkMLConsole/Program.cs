using System.Diagnostics;
using OllamaSharp;

namespace ZorkML
{
    internal class Program
    {
        const string ModelName = "qwen2.5:7b-instruct-q6_K";
        const int ContextSize = 8192;

        static readonly Uri OllamaUri = new("http://localhost:11434");

        static async Task Main(string[] args)
        {
            bool direct = args.Contains("--direct");
            string? storyPath = args.FirstOrDefault(arg => !arg.StartsWith("--"));

            if (storyPath == null)
            {
                Console.WriteLine("Usage: ZorkML <story file> [--direct]");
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
            using Process? ollamaProcess = await EnsureOllamaRunningAsync(OllamaUri);

            try
            {
                await using ZGame game = new(storyPath);
                string logPath = NewLogPath(storyPath);
                using StreamWriter log = new(logPath) { AutoFlush = true };

                using OllamaApiClient ollama = new(OllamaUri, ModelName);
                GameAgent agent = new(ollama, game, ContextSize, log);

                agent.CommandExecuted += (command, reply) =>
                {
                    WriteColored($"> {command}", ConsoleColor.DarkGray);
                    Console.WriteLine(reply);
                    Console.WriteLine();
                };

                string intro = await game.StartAsync();

                Console.WriteLine(intro);
                Console.WriteLine();

                agent.Begin(intro);

                Console.WriteLine($"Playing with {ModelName}. Start a line with ! to send it straight to the game; " +
                                  "type 'exit' to stop.");
                Console.WriteLine($"Transcript: {logPath}\n");

                while (!game.IsFinished)
                {
                    if (game.Status is ZStatusLine status)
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

                    if (input.StartsWith('!'))
                    {
                        await agent.SendDirectAsync(input[1..].Trim());
                        continue;
                    }

                    string reply = await agent.RespondAsync(input);

                    if (!string.IsNullOrWhiteSpace(reply))
                    {
                        WriteColored($"Assistant: {reply}\n", ConsoleColor.Yellow);
                    }
                }
            }
            finally
            {
                // free VRAM if this app started Ollama
                if (ollamaProcess is { HasExited: false })
                {
                    ollamaProcess.Kill(entireProcessTree: true);
                }
            }
        }

        static string NewLogPath(string storyPath)
        {
            string folder = Path.Combine(AppContext.BaseDirectory, "logs");
            Directory.CreateDirectory(folder);

            string name = $"{Path.GetFileNameWithoutExtension(storyPath)}-{DateTime.Now:yyyyMMdd-HHmmss}.log";

            return Path.Combine(folder, name);
        }

        static void WriteColored(string text, ConsoleColor color)
        {
            Console.ForegroundColor = color;
            Console.WriteLine(text);
            Console.ResetColor();
        }

        static async Task<Process?> EnsureOllamaRunningAsync(Uri endpoint)
        {
            using HttpClient httpClient = new() { BaseAddress = endpoint, Timeout = TimeSpan.FromSeconds(3) };

            if (await IsReadyAsync(httpClient))
            {
                return null; // already running externally
            }

            ProcessStartInfo startInfo = new()
            {
                FileName = "ollama",
                Arguments = "serve",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            startInfo.Environment["OLLAMA_FLASH_ATTENTION"] = "1";
            startInfo.Environment["OLLAMA_KV_CACHE_TYPE"] = "q8_0";

            Process process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Could not start 'ollama serve'.");

            for (int i = 0; i < 40; i++)
            {
                if (process.HasExited)
                {
                    // usually because another Ollama (such as the tray app) already has the port
                    if (await IsReadyAsync(httpClient))
                    {
                        return null;
                    }

                    throw new InvalidOperationException($"'ollama serve' exited with code {process.ExitCode}.");
                }

                if (await IsReadyAsync(httpClient))
                {
                    return process;
                }

                await Task.Delay(250);
            }

            throw new TimeoutException("Ollama did not start in time.");
        }

        static async Task<bool> IsReadyAsync(HttpClient client)
        {
            try
            {
                using HttpResponseMessage res = await client.GetAsync("/");

                return res.IsSuccessStatusCode;
            }
            catch
            {
                return false;
            }
        }
    }
}
