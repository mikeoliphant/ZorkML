using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Speech.Recognition;
using ZorkML.Voice;

namespace ZorkML.Server
{
    /// <summary>
    /// Runs a game for the phone app: waits for a phone to connect, and plays with it. One phone at a time; a new one takes
    /// over from the old, whose connection may have been lost without a sign.
    /// </summary>
    internal class Program
    {
        private const string WhisperModel = "ggml-small.en.bin";

        static async Task<int> Main(string[] args)
        {
            string? modelName = OptionOf(args, "--model");
            string whisperPath = OptionOf(args, "--whisper") ?? DefaultWhisperPath;
            string? storyPath = args.Where((arg, i) => !arg.StartsWith("--") && (i == 0 || !args[i - 1].StartsWith("--")))
                                    .FirstOrDefault();

            if (storyPath == null || !int.TryParse(OptionOf(args, "--port") ?? $"{VoiceProtocol.DefaultPort}", out int port))
            {
                Console.WriteLine("Usage: ZorkML.Server <story file> [--model <name>] [--whisper <file>] [--port <number>]");
                Console.WriteLine($"  --model <name>    the Ollama model to use (default {GameSession.DefaultModelName})");
                Console.WriteLine($"  --whisper <file>  the Whisper model to use (default {DefaultWhisperPath})");
                Console.WriteLine($"  --port <number>   the port to listen on (default {VoiceProtocol.DefaultPort})");

                return 1;
            }

            if (!File.Exists(whisperPath))
            {
                Console.WriteLine($"There's no Whisper model at {whisperPath}. Download {WhisperModel} from");
                Console.WriteLine("https://huggingface.co/ggerganov/whisper.cpp, and put it there.");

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

            // Vosk's words are good for something else too: what isn't one of them is a name that the game made up
            using Vosk.Model? vosk = canStopByVoice
                ? new Vosk.Model(SpeechRecognitionEngine.InstalledRecognizers()[0].AdditionalInfo["ModelPath"])
                : null;

            bool isEnglish(string word) => vosk == null || vosk.FindWord(word) >= 0;

            using WhisperRecognizer recognizer = new(whisperPath);
            await using VoiceGame game = await VoiceGame.StartAsync(storyPath, modelName, recognizer, isEnglish);

            Console.WriteLine($"Waiting for the phone. Address: {string.Join(" or ", LocalAddresses())}" +
                              (port == VoiceProtocol.DefaultPort ? "" : $", port {port}"));
            Console.WriteLine($"Transcript: {game.LogPath}\nCtrl+C stops.\n");

            await ServeAsync(listener, game, canStopByVoice);

            return 0;
        }

        private static async Task ServeAsync(TcpListener listener, VoiceGame game, bool canStopByVoice)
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

                if (!await GreetAsync(connection))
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

                current = new PhoneLink(connection, canStopByVoice);
                playing = current.PlayAsync(game);
            }
        }

        /// <summary>Whether the other end is a ZorkML phone app that this can talk to.</summary>
        private static async Task<bool> GreetAsync(VoiceConnection connection)
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));

            try
            {
                await connection.SendAsync(VoiceMessage.Hello, VoiceProtocol.Version);

                if (await connection.ReceiveAsync(timeout.Token) is not (VoiceMessage.Hello, byte[] content))
                {
                    return false;
                }

                string version = VoiceConnection.TextOf(content);

                if (version != VoiceProtocol.Version)
                {
                    Console.WriteLine($"The phone app is version {version} and this is {VoiceProtocol.Version}: update both.");

                    return false;
                }

                return true;
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException)
            {
                return false;
            }
        }

        private static string DefaultWhisperPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "whisper", WhisperModel);

        private static string? OptionOf(string[] args, string name)
        {
            int at = Array.IndexOf(args, name);

            return (at >= 0 && at + 1 < args.Length) ? args[at + 1] : null;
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
