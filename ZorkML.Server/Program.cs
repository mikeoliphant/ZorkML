using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using ZorkML.Voice;

namespace ZorkML.Server
{
    /// <summary>
    /// Runs a game for the phone app: waits for a phone to connect, and plays with it. One phone at a time; a new one takes
    /// over from the old, whose connection may have been lost without a sign.
    /// </summary>
    internal class Program
    {
        static async Task<int> Main(string[] args)
        {
            CommandLine commandLine = new(args);
            string? modelName = commandLine.ValueOf("--model");
            string whisperPath = commandLine.ValueOf("--whisper") ?? VoiceModels.DefaultWhisperPath;
            string voicePath = commandLine.ValueOf("--voice") ?? VoiceModels.DefaultVoicePath;
            GameLibrary library = new(commandLine.ValueOf("--games") ?? AppSettings.Load().GamesFolder);

            if (library.FindOne(commandLine.Game, out string message) is not string storyPath ||
                !int.TryParse(commandLine.ValueOf("--port") ?? $"{VoiceProtocol.DefaultPort}", out int port))
            {
                Console.WriteLine($"{message}{Environment.NewLine}");
                Console.WriteLine("Usage: ZorkML.Server <game> [--games <folder>] [--model <name>] [--whisper <file>] [--voice <folder>] [--port <number>]");
                Console.WriteLine("  <game>            a story file, or the name of one in the games folder (the start is enough)");
                Console.WriteLine("  --games <folder>  the games folder to use this time");
                Console.WriteLine($"  --model <name>    the Ollama model to use (default {GameSession.DefaultModelName})");
                Console.WriteLine($"  --whisper <file>  the Whisper model to use (default {VoiceModels.DefaultWhisperPath})");
                Console.WriteLine($"  --voice <folder>  the Pocket TTS model to read with (default {VoiceModels.DefaultVoicePath})");
                Console.WriteLine($"  --port <number>   the port to listen on (default {VoiceProtocol.DefaultPort})");

                return 1;
            }

            if (!File.Exists(whisperPath))
            {
                Console.WriteLine(VoiceModels.WhisperHelp(whisperPath));

                return 1;
            }

            bool canStopByVoice = StopListener.IsAvailable;

            if (!canStopByVoice)
            {
                Console.WriteLine("There's no Vosk model, so saying \"stop\" won't work; the Stop button will. For a model, see");
                Console.WriteLine("https://github.com/mikeoliphant/SpeechRecognition#models.");
            }

            // first, as nothing else is of use without it
            using TcpListener listener = new(IPAddress.Any, port);

            try
            {
                listener.Start();
            }
            catch (SocketException ex)
            {
                Console.WriteLine($"Port {port} can't be used: {ex.Message} Try another one with --port.");

                return 1;
            }

            using Vocabulary vocabulary = new();
            using WhisperRecognizer recognizer = new(whisperPath);
            using IVoice? voice = LoadVoice(voicePath);
            await using VoiceGame game = await VoiceGame.StartAsync(storyPath, modelName, recognizer, vocabulary);

            Console.WriteLine($"Waiting for the phone. Address: {string.Join(" or ", LocalAddresses())}" +
                              (port == VoiceProtocol.DefaultPort ? "" : $", port {port}"));
            Console.WriteLine($"Transcript: {game.LogPath}\nCtrl+C stops.\n");

            await ServeAsync(listener, game, voice, canStopByVoice);

            return 0;
        }

        private static async Task ServeAsync(TcpListener listener, VoiceGame game, IVoice? voice, bool canStopByVoice)
        {
            PhoneLink? current = null;

            // never completes by itself
            Task playing = new TaskCompletionSource().Task;

            while (!game.IsFinished)
            {
                Task<TcpClient> accepting = listener.AcceptTcpClientAsync();

                // the game can end while no other phone comes
                while (await Task.WhenAny(accepting, playing) != accepting)
                {
                    // for its errors
                    await playing;

                    Console.WriteLine($"{DateTime.Now:HH:mm:ss} The phone is gone.");

                    if (game.IsFinished)
                    {
                        return;
                    }

                    playing = new TaskCompletionSource().Task;
                }

                VoiceConnection connection = new(await accepting);

                if (await GreetAsync(connection) is not VoiceSettings settings)
                {
                    connection.Dispose();

                    continue;
                }

                if (current != null)
                {
                    current.Dispose();

                    await current.Finished;
                }

                Console.WriteLine($"{DateTime.Now:HH:mm:ss} The phone has connected.");

                current = new PhoneLink(connection, settings, voice, canStopByVoice);
                playing = current.PlayAsync(game);
            }
        }

        /// <summary>The voice for reading, or null if there's none: the phone then uses its own.</summary>
        private static IVoice? LoadVoice(string voicePath)
        {
            try
            {
                return new PocketVoice(voicePath);
            }
            catch (IOException ex)
            {
                Console.WriteLine($"{ex.Message} The phone will read with its own voice.");
                Console.WriteLine("For a better one, see \"Playing by voice\" in https://github.com/mikeoliphant/ZorkML.");

                return null;
            }
        }

        /// <summary>
        /// How the phone wants the text to be read, or null if the other end isn't a ZorkML phone app that this can talk to.
        /// </summary>
        private static async Task<VoiceSettings?> GreetAsync(VoiceConnection connection)
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));

            try
            {
                await connection.SendAsync(VoiceMessage.Hello, VoiceProtocol.Version);

                if (await connection.ReceiveAsync(timeout.Token) is not (VoiceMessage.Hello, byte[] content))
                {
                    return null;
                }

                string version = VoiceConnection.TextOf(content);

                if (version != VoiceProtocol.Version)
                {
                    Console.WriteLine($"The phone app is version {version} and this is {VoiceProtocol.Version}: update both.");

                    return null;
                }

                if (await connection.ReceiveAsync(timeout.Token) is not (VoiceMessage.Voice, byte[] settings))
                {
                    return null;
                }

                return VoiceSettings.Parse(VoiceConnection.TextOf(settings));
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException)
            {
                return null;
            }
        }

        /// <summary>This PC's addresses on networks that lead somewhere, which leaves out virtual machines' own.</summary>
        private static IEnumerable<string> LocalAddresses() =>
            NetworkInterface.GetAllNetworkInterfaces()
                .Where(network => network.OperationalStatus == OperationalStatus.Up)
                .Select(network => network.GetIPProperties())
                .Where(properties => properties.GatewayAddresses.Count > 0)
                .SelectMany(properties => properties.UnicastAddresses)
                .Where(address => address.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(address => address.Address.ToString());
    }
}
