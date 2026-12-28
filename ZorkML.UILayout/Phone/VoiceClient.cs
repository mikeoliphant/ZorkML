using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using ZorkML.Voice;

namespace ZorkML.UILayout
{
    /// <summary>
    /// The connection to the PC, which it keeps trying to get back when it's lost. Everything here is on threads of its own:
    /// the UI takes what there is to show, once a frame.
    /// </summary>
    public class VoiceClient
    {
        private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan RetryTime = TimeSpan.FromSeconds(2);

        // blocks of audio kept while the network is slow: 2 seconds. Older ones are dropped.
        private const int MaxWaitingAudio = 50;

        private readonly ClientParts parts;
        private readonly IPhoneVoice? speaker;
        private readonly IStreamedVoice? pcSpeaker;
        private readonly ConcurrentQueue<(VoiceText Kind, ZText? Text)> texts = new();
        private readonly Channel<byte[]> audio =
            Channel.CreateBounded<byte[]>(new BoundedChannelOptions(MaxWaitingAudio) { FullMode = BoundedChannelFullMode.DropOldest });

        private CancellationTokenSource? connecting;
        private Task keepingConnected = Task.CompletedTask;
        private volatile VoiceConnection? connection;
        private volatile VoiceState state;
        private volatile string problem = "";
        private volatile VoiceSettings settings = new();
        private volatile (VoiceModel Model, string Name)[] narrators = [];
        private volatile bool isMuted;
        private volatile bool isTyping;
        private volatile bool canType;
        private volatile bool wantsKey;
        private volatile MapSnapshot map = MapSnapshot.Empty;
        private volatile string[] upperWindow = [];

        // the game that was connected to last
        private string? gameId;

        /// <summary>A client that only shows the game.</summary>
        public VoiceClient()
        {
            parts = ClientParts.Display;
        }

        /// <summary>A client to play with.</summary>
        /// <param name="speaker">The phone's own voice, or null to never hear it.</param>
        /// <param name="pcSpeaker">Plays the PC's, or null to never hear that. Without either, <see cref="IsTyping"/> has to be
        /// set: the PC would wait for something to be read.</param>
        public VoiceClient(IPhoneVoice? speaker, IStreamedVoice? pcSpeaker)
        {
            parts = ClientParts.All;

            this.speaker = speaker;
            this.pcSpeaker = pcSpeaker;

            if (speaker != null)
            {
                speaker.Ended += SendEnded;
            }

            if (pcSpeaker != null)
            {
                pcSpeaker.Ended += SendEnded;
            }

            void SendEnded(int number) => _ = SendAsync(talking => talking.SendAsync(VoiceMessage.SpeechEnded, number));
        }

        /// <summary>Raised when there's a connection, with the address. On any thread.</summary>
        public event Action<string>? Connected;

        /// <summary>Raised when a search finds several servers, and it's for the player to choose one, with
        /// <see cref="Connect"/>. It's raised again for each search until then. On any thread.</summary>
        public event Action<IReadOnlyList<FoundServer>>? SeveralFound;

        public bool IsConnected => connection != null;

        /// <summary>What the PC is doing.</summary>
        public VoiceState State => state;

        /// <summary>Whether the player can say something now, here or to the phone. Also while something is being read, as they can
        /// talk over that.</summary>
        public bool IsWaitingForSpeech => IsConnected && !IsMuted && !IsTyping && State is VoiceState.Listening or VoiceState.Hearing;

        /// <summary>Why there's no connection, if there isn't one.</summary>
        public string Problem => problem;

        /// <summary>Whether something is being read, with either voice.</summary>
        public bool IsSpeaking => speaker?.IsSpeaking == true || pcSpeaker?.IsSpeaking == true;

        /// <summary>The map. It stays when the connection is lost.</summary>
        public MapSnapshot Map => map;

        /// <summary>The lines at the top of the game's screen, such as its status line. They stay when the connection is
        /// lost.</summary>
        public string[] UpperWindow => upperWindow;

        /// <summary>How to read. A change is heard from the next sentence on, or the next text if it's another voice.</summary>
        public VoiceSettings Settings
        {
            get => settings;
            set
            {
                settings = value;

                _ = SendAsync(SendSettingsAsync);
            }
        }

        /// <summary>Who the PC's voice can speak as with a speech model. None if the PC doesn't have it, or there's no
        /// connection yet.</summary>
        public IReadOnlyList<string> NarratorsOf(VoiceModel model) =>
            [.. narrators.Where(narrator => narrator.Model == model).Select(narrator => narrator.Name)];

        /// <summary>While muted, the PC gets silence.</summary>
        public bool IsMuted
        {
            get => isMuted;
            set => isMuted = value;
        }

        /// <summary>Whether the player types, and doesn't talk. Nothing is read aloud then.</summary>
        public bool IsTyping
        {
            get => isTyping;
            set
            {
                isTyping = value;

                _ = SendAsync(SendTypingAsync);

                if (value)
                {
                    Stop();

                    // the microphone may have been turned off in the middle of a word, which would never end
                    Write(new short[VoiceProtocol.SampleRate]);
                }
            }
        }

        /// <summary>Whether the PC takes typed lines. An older one doesn't.</summary>
        public bool CanType => canType;

        /// <summary>Whether the game waits for a single key, and not for a line.</summary>
        public bool WantsKey => wantsKey;

        /// <summary>Sends a line that the player typed.</summary>
        /// <returns>Whether there was a PC to send it to.</returns>
        public bool SendLine(string line)
        {
            if (!IsConnected || !canType)
            {
                return false;
            }

            _ = SendAsync(talking => talking.SendAsync(VoiceMessage.Line, line));

            return true;
        }

        /// <summary>Sends the key that the game waits for.</summary>
        /// <param name="key">A character, or empty for Enter.</param>
        public void SendKey(string key)
        {
            // only one: the PC says if it wants another
            wantsKey = false;

            _ = SendAsync(talking => talking.SendAsync(VoiceMessage.Key, key));
        }

        /// <param name="text">What to show next. Without a text, it's to forget what was shown before.</param>
        public bool TryTakeText(out (VoiceText Kind, ZText? Text) text) => texts.TryDequeue(out text);

        /// <summary>Shows a text of the app's own.</summary>
        public void Show(string text) => texts.Enqueue((VoiceText.Info, ZText.Plain(text)));

        /// <summary>
        /// Connects to a PC, and again whenever the connection is lost, until <see cref="Disconnect"/>. If the PC isn't there, it
        /// looks for a server on the network.
        /// </summary>
        /// <param name="address">Its name or address, with ":" and the port if it isn't the usual one. Empty to look for
        /// one.</param>
        public void Connect(string address)
        {
            Disconnect();

            problem = "";
            connecting = new CancellationTokenSource();

            CancellationToken cancellationToken = connecting.Token;
            Task previous = keepingConnected;

            keepingConnected = Task.Run(async () =>
            {
                // or its end would be taken for this one's
                await Task.WhenAny(previous);

                await KeepConnectedAsync(address, cancellationToken);
            });
        }

        public void Disconnect()
        {
            connecting?.Cancel();
            connecting = null;

            connection?.Dispose();

            Stop();
        }

        /// <summary>Stops the voice, as saying "stop" does.</summary>
        public void Stop()
        {
            speaker?.StopSpeaking();
            pcSpeaker?.StopSpeaking();
        }

        /// <summary>Passes on what the microphone hears.</summary>
        public void Write(short[] samples)
        {
            if (connection == null)
            {
                return;
            }

            audio.Writer.TryWrite(isMuted ? new byte[samples.Length * sizeof(short)] : MemoryMarshal.AsBytes(samples.AsSpan()).ToArray());
        }

        private async Task KeepConnectedAsync(string address, CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                bool wasConnected = address.Length > 0 && await TryTalkAsync(address, cancellationToken);

                try
                {
                    // one that was there just now is probably coming back
                    if (!wasConnected && await SearchAsync(address, cancellationToken) is string found && found != address)
                    {
                        address = found;

                        continue;
                    }

                    await Task.Delay(RetryTime, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                }
            }
        }

        /// <summary>Looks for a server on the network.</summary>
        /// <param name="address">The one that was tried, if any.</param>
        /// <returns>The address of the one to connect to, or null if there's none, or the player has to choose.</returns>
        private async Task<string?> SearchAsync(string address, CancellationToken cancellationToken)
        {
            IReadOnlyList<FoundServer> servers;

            try
            {
                servers = await ServerSearch.FindAsync(cancellationToken);
            }
            catch (SocketException)
            {
                servers = [];
            }

            List<FoundServer> usable = [.. servers.Where(server => server.Version == VoiceProtocol.Version)];

            // it's only busy, as when it starts
            if (usable.Any(server => server.Address == address))
            {
                return address;
            }

            if (usable.Count > 1)
            {
                problem = "Found several games";

                SeveralFound?.Invoke(usable);

                return null;
            }

            // one with another version is of use too, to tell the player
            FoundServer? found = usable.FirstOrDefault() ?? servers.FirstOrDefault();

            if (found == null && address.Length == 0)
            {
                problem = "Can't find ZorkML.Server on the network";
            }

            return found?.Address;
        }

        /// <summary>Connects, and stays until the connection is lost.</summary>
        /// <returns>Whether there was a connection.</returns>
        private async Task<bool> TryTalkAsync(string address, CancellationToken cancellationToken)
        {
            try
            {
                await TalkAsync(address, cancellationToken);
            }
            catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException or ObjectDisposedException)
            {
                problem = ex is OperationCanceledException ? "The PC doesn't answer" : "Can't reach the PC";
            }

            bool wasConnected = connection != null;

            connection = null;

            Stop();

            return wasConnected;
        }

        private async Task TalkAsync(string address, CancellationToken cancellationToken)
        {
            string[] addressParts = address.Split(':');
            string host = addressParts[0].Trim();
            int port = addressParts.Length > 1 && int.TryParse(addressParts[1], out int number) ? number : VoiceProtocol.DefaultPort;

            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ConnectTimeout);

            using TcpClient client = new();

            await client.ConnectAsync(host, port, timeout.Token);

            using VoiceConnection talking = new(client);

            await talking.SendAsync(VoiceMessage.Hello, VoiceProtocol.Version);

            if (await talking.ReceiveAsync(timeout.Token) is not (VoiceMessage.Hello, byte[] content))
            {
                problem = "That isn't ZorkML";

                return;
            }

            if (VoiceConnection.TextOf(content) != VoiceProtocol.Version)
            {
                problem = "The PC has another version of ZorkML";

                return;
            }

            await talking.SendAsync(VoiceMessage.Parts, new[] { (byte)parts });

            if (parts.HasFlag(ClientParts.Speaker))
            {
                await SendSettingsAsync(talking);

                if (isTyping)
                {
                    await SendTypingAsync(talking);
                }
            }

            pcSpeaker?.Reset();

            // from before there was anyone to hear it
            while (audio.Reader.TryRead(out _))
            {
            }

            // a display is told
            state = parts.HasFlag(ClientParts.Microphone) ? VoiceState.Listening : VoiceState.NoPhone;
            canType = false;
            wantsKey = false;
            problem = "Lost the connection";
            connection = talking;

            Connected?.Invoke(address);

            using CancellationTokenSource ended = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            Task sending = SendAudioAsync(talking, ended.Token);

            while (await talking.ReceiveAsync(cancellationToken) is (VoiceMessage type, byte[] message))
            {
                Handle(type, message);
            }

            ended.Cancel();

            await sending;
        }

        private void Handle(VoiceMessage type, byte[] content)
        {
            switch (type)
            {
                case VoiceMessage.State:
                    state = (VoiceState)content[0];
                    break;

                case VoiceMessage.Text:
                    texts.Enqueue(TextMessage.Read(content));
                    break;

                case VoiceMessage.Say:
                    (int number, string said) = VoiceConnection.NumberedTextOf(content);

                    speaker?.Say(number, said);
                    break;

                case VoiceMessage.Map:
                    map = MapMessage.Read(content);
                    break;

                case VoiceMessage.UpperWindow:
                    string lines = VoiceConnection.TextOf(content);

                    upperWindow = lines.Length > 0 ? lines.Split('\n') : [];
                    break;

                case VoiceMessage.WantsKey:
                    wantsKey = content is [1];
                    canType = true;
                    break;

                case VoiceMessage.ClearText:
                    texts.Enqueue((VoiceText.Info, null));
                    break;

                case VoiceMessage.Game:
                    string id = VoiceConnection.TextOf(content);

                    if (gameId != null && gameId != id)
                    {
                        texts.Enqueue((VoiceText.Info, null));

                        map = MapSnapshot.Empty;
                        upperWindow = [];
                    }

                    gameId = id;
                    break;

                case VoiceMessage.Narrators:
                    narrators = [.. VoiceConnection.TextOf(content).Split('\n')
                        .Select(line => line.Split('\t'))
                        .Where(parts => parts.Length == 2 && Enum.TryParse(parts[0], out VoiceModel _))
                        .Select(parts => (Enum.Parse<VoiceModel>(parts[0]), parts[1]))];
                    break;

                case VoiceMessage.Speech:
                    const int HeaderSize = 2 * sizeof(int);

                    pcSpeaker?.Add(BinaryPrimitives.ReadInt32LittleEndian(content),
                        BinaryPrimitives.ReadInt32LittleEndian(content.AsSpan(sizeof(int))), content[HeaderSize..]);
                    break;

                case VoiceMessage.Place:
                    (int markedNumber, string place) = VoiceConnection.NumberedTextOf(content);

                    pcSpeaker?.MarkPlace(markedNumber, int.Parse(place));
                    break;

                case VoiceMessage.DropSpeech:
                    int dropped = pcSpeaker?.DropFromNextPlace(VoiceConnection.NumberedTextOf(content).Number) ?? -1;

                    _ = SendAsync(talking => talking.SendAsync(VoiceMessage.SpeechDropped, dropped));
                    break;

                case VoiceMessage.SpeechComplete:
                    pcSpeaker?.Complete(VoiceConnection.NumberedTextOf(content).Number);
                    break;

                case VoiceMessage.StopSpeaking:
                    Stop();
                    break;
            }
        }

        private async Task SendAudioAsync(VoiceConnection talking, CancellationToken cancellationToken)
        {
            try
            {
                await foreach (byte[] block in audio.Reader.ReadAllAsync(cancellationToken))
                {
                    await talking.SendAsync(VoiceMessage.Audio, block, cancellationToken);
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
            {
                // receiving notices it too
            }
        }

        private Task SendSettingsAsync(VoiceConnection talking) => talking.SendAsync(VoiceMessage.Voice, settings.ToString());

        private Task SendTypingAsync(VoiceConnection talking) =>
            talking.SendAsync(VoiceMessage.Typing, new[] { (byte)(isTyping ? 1 : 0) });

        /// <summary>Sends something if there's a connection.</summary>
        private async Task SendAsync(Func<VoiceConnection, Task> send)
        {
            if (connection is not VoiceConnection talking)
            {
                return;
            }

            try
            {
                await send(talking);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
            }
        }
    }
}
