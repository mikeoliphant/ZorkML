using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using ZorkML.Voice;

namespace ZorkML.Server
{
    /// <summary>
    /// Runs a game for the phone app: waits for a phone to connect, and plays with it. One phone at a time; a new one takes
    /// over from the old, whose connection may have been lost without a sign. Besides it, any number of devices can show the
    /// game (<see cref="Displays"/>).
    /// </summary>
    internal class Program
    {
        static async Task<int> Main(string[] args)
        {
            CommandLine commandLine = new(args);
            AppSettings settings = AppSettings.Load();
            GameLibrary library = new(commandLine.ValueOf("--games") ?? settings.GamesFolder);

            if (library.FindOne(commandLine.Game, out string message) is not string storyPath ||
                !int.TryParse(commandLine.ValueOf("--port") ?? $"{VoiceProtocol.DefaultPort}", out int port))
            {
                Console.WriteLine($"{message}{Environment.NewLine}");
                Console.WriteLine("Usage: ZorkML.Server <game> [--games <folder>] [--model <file>] [--whisper <file>] [--vosk <folder>] [--voice <file>] [--kokoro <file>] [--port <number>]");
                Console.WriteLine("  <game>            a story file, or the name of one in the games folder (the start is enough)");
                Console.WriteLine("  --games <folder>  the games folder to use this time");
                Console.WriteLine("  --model <file>    the language model to use, a .gguf file (default: the one in ZorkML's settings)");
                Console.WriteLine("  --whisper <file>  the Whisper model to listen with (default: the one in ZorkML's settings)");
                Console.WriteLine("  --vosk <folder>   the Vosk model to listen for \"stop\" with (default: the one in ZorkML's settings)");
                Console.WriteLine("  --voice <file>    the Pocket TTS model to read with (default: the one in ZorkML's settings)");
                Console.WriteLine("  --kokoro <file>   the Kokoro model to read with (default: the one in ZorkML's settings)");
                Console.WriteLine($"  --port <number>   the port to listen on (default {VoiceProtocol.DefaultPort})");

                return 1;
            }

            ModelStore models = new(settings);

            (string Option, ModelKind Kind)[] modelOptions =
            [
                ("--model", ModelKind.LanguageModel),
                ("--whisper", ModelKind.Whisper),
                ("--vosk", ModelKind.Vosk),
                ("--voice", ModelKind.PocketTts),
                ("--kokoro", ModelKind.Kokoro),
            ];

            foreach ((string option, ModelKind kind) in modelOptions)
            {
                if (!models.TryOverride(kind, commandLine.ValueOf(option)))
                {
                    Console.WriteLine($"There's no model for {option} at {commandLine.ValueOf(option)}.");

                    return 1;
                }
            }

            if (models.Find(ModelKind.Whisper) is not string whisperPath)
            {
                Console.WriteLine("There's no Whisper model to listen with yet. You can download it in ZorkML's settings.");

                return 1;
            }

            if (models.Find(ModelKind.LanguageModel) == null)
            {
                Console.WriteLine("There's no language model yet, so questions get no answers. You can download one in ZorkML's settings.");
            }

            string? stopModelPath = models.Find(ModelKind.Vosk);

            if (stopModelPath == null)
            {
                Console.WriteLine("There's no Vosk model, so saying \"stop\" won't work; the Stop button will.");
                Console.WriteLine("You can download one in ZorkML's settings.");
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

            vocabulary.Load(stopModelPath);

            using WhisperRecognizer recognizer = new(whisperPath);
            using SwitchableVoice voice = new(models);
            using LlamaServer server = new(() => models.Find(ModelKind.LanguageModel));
            await using VoiceGame game = await VoiceGame.StartAsync(storyPath, server, recognizer, vocabulary);

            Console.WriteLine($"Waiting for the phone. Address: {string.Join(" or ", LocalAddresses())}" +
                              (port == VoiceProtocol.DefaultPort ? "" : $", port {port}"));
            Console.WriteLine($"Transcript: {game.LogPath}\nCtrl+C stops.\n");

            using SearchAnswerer answerer = new(port, Path.GetFileNameWithoutExtension(storyPath));

            try
            {
                await ServeAsync(listener, game, voice, stopModelPath);
            }
            finally
            {
                await game.Displays.CloseAsync();
            }

            return 0;
        }

        private static async Task ServeAsync(TcpListener listener, VoiceGame game, SwitchableVoice voice, string? stopModelPath)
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

                if (await GreetAsync(connection) is not (ClientParts parts, VoiceSettings settings))
                {
                    connection.Dispose();

                    continue;
                }

                if (parts == ClientParts.Display)
                {
                    game.Displays.Add(connection);

                    continue;
                }

                if (current != null)
                {
                    current.Dispose();

                    await current.Finished;
                }

                Console.WriteLine($"{DateTime.Now:HH:mm:ss} The phone has connected.");

                current = new PhoneLink(connection, settings, voice, stopModelPath);
                playing = current.PlayAsync(game);
            }
        }

        /// <summary>
        /// What a client is for, and how it wants the text to be read if it's the one to do that. Null if the other end isn't a
        /// ZorkML app that this can talk to.
        /// </summary>
        private static async Task<(ClientParts Parts, VoiceSettings Settings)?> GreetAsync(VoiceConnection connection)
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
                    Console.WriteLine($"The app is version {version} and this is {VoiceProtocol.Version}: update both.");

                    return null;
                }

                if (await connection.ReceiveAsync(timeout.Token) is not (VoiceMessage.Parts, [byte partsNumber]))
                {
                    return null;
                }

                ClientParts parts = (ClientParts)partsNumber;

                if (parts == ClientParts.Display)
                {
                    return (parts, new VoiceSettings());
                }

                // a microphone here and a speaker there: maybe later
                if (parts != ClientParts.All)
                {
                    Console.WriteLine($"A client wants to be only this, which isn't possible yet: {parts}.");

                    return null;
                }

                if (await connection.ReceiveAsync(timeout.Token) is not (VoiceMessage.Voice, byte[] voice) ||
                    VoiceSettings.Parse(VoiceConnection.TextOf(voice)) is not VoiceSettings settings)
                {
                    return null;
                }

                return (parts, settings);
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
