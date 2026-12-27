using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using ZorkML.Voice;

namespace ZorkML.Android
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

        private readonly Speaker speaker;
        private readonly ConcurrentQueue<(VoiceText Kind, string Text)> texts = new();
        private readonly Channel<byte[]> audio =
            Channel.CreateBounded<byte[]>(new BoundedChannelOptions(MaxWaitingAudio) { FullMode = BoundedChannelFullMode.DropOldest });

        private CancellationTokenSource? connecting;
        private volatile VoiceConnection? connection;
        private volatile VoiceState state;
        private volatile string problem = "";
        private volatile bool isMuted;

        public VoiceClient(Speaker speaker)
        {
            this.speaker = speaker;

            speaker.Ended += number => _ = SendAsync(VoiceMessage.SpeechEnded, number);
        }

        public bool IsConnected => connection != null;

        /// <summary>What the PC is doing.</summary>
        public VoiceState State => state;

        /// <summary>Why there's no connection, if there isn't one.</summary>
        public string Problem => problem;

        /// <summary>While muted, the PC gets silence.</summary>
        public bool IsMuted
        {
            get => isMuted;
            set => isMuted = value;
        }

        public bool TryTakeText(out (VoiceText Kind, string Text) text) => texts.TryDequeue(out text);

        /// <summary>Shows a text of the app's own.</summary>
        public void Show(string text) => texts.Enqueue((VoiceText.Info, text));

        /// <summary>Connects to a PC, and again whenever the connection is lost, until <see cref="Disconnect"/>.</summary>
        /// <param name="address">Its name or address, with ":" and the port if it isn't the usual one.</param>
        public void Connect(string address)
        {
            Disconnect();

            string[] parts = address.Split(':');
            int port = parts.Length > 1 && int.TryParse(parts[1], out int number) ? number : VoiceProtocol.DefaultPort;

            problem = "";
            connecting = new CancellationTokenSource();

            CancellationToken cancellationToken = connecting.Token;

            _ = Task.Run(() => KeepConnectedAsync(parts[0].Trim(), port, cancellationToken));
        }

        public void Disconnect()
        {
            connecting?.Cancel();
            connecting = null;

            connection?.Dispose();

            speaker.StopSpeaking();
        }

        /// <summary>Stops the voice, as saying "stop" does.</summary>
        public void Stop() => speaker.StopSpeaking();

        /// <summary>Passes on what the microphone hears.</summary>
        public void Write(short[] samples)
        {
            if (connection == null)
            {
                return;
            }

            audio.Writer.TryWrite(isMuted ? new byte[samples.Length * sizeof(short)] : MemoryMarshal.AsBytes(samples.AsSpan()).ToArray());
        }

        private async Task KeepConnectedAsync(string host, int port, CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await TalkAsync(host, port, cancellationToken);
                }
                catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException or ObjectDisposedException)
                {
                    problem = ex is OperationCanceledException ? "The PC doesn't answer" : "Can't reach the PC";
                }

                connection = null;

                speaker.StopSpeaking();

                try
                {
                    await Task.Delay(RetryTime, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                }
            }
        }

        /// <summary>Connects, and stays until the connection is lost.</summary>
        private async Task TalkAsync(string host, int port, CancellationToken cancellationToken)
        {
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

            // from before there was anyone to hear it
            while (audio.Reader.TryRead(out _))
            {
            }

            state = VoiceState.Listening;
            problem = "Lost the connection";
            connection = talking;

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
                    (int kind, string shown) = VoiceConnection.NumberedTextOf(content);

                    texts.Enqueue(((VoiceText)kind, shown));
                    break;

                case VoiceMessage.Say:
                    (int number, string said) = VoiceConnection.NumberedTextOf(content);

                    speaker.Say(number, said);
                    break;

                case VoiceMessage.StopSpeaking:
                    speaker.StopSpeaking();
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

        private async Task SendAsync(VoiceMessage type, int number)
        {
            if (connection is not VoiceConnection talking)
            {
                return;
            }

            try
            {
                await talking.SendAsync(type, number);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
            }
        }
    }
}
