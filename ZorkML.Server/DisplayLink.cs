using System.Text;
using System.Threading.Channels;
using ZorkML.Remote;

namespace ZorkML.Server
{
    /// <summary>
    /// A connected client that only shows the game, such as a TV. Nothing here waits for it: what it's to show is kept until
    /// it can be sent, and a client that falls too far behind is disconnected. It gets everything again when it comes back.
    /// </summary>
    public class DisplayLink
    {
        // far more than a new client gets at once (Displays.MaxRecentTexts)
        private const int MaxWaitingTexts = 1000;

        private readonly VoiceConnection connection;
        private readonly Lock waitingLock = new();
        private readonly Queue<(VoiceMessage Type, byte[] Content)> waiting = new();

        // only the latest map is of use
        private byte[]? waitingMap;

        // that there's something to send
        private readonly Channel<bool> signal =
            Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

        public DisplayLink(VoiceConnection connection)
        {
            this.connection = connection;

            Finished = Task.WhenAll(SendWaitingAsync(), ReceiveAsync());
        }

        /// <summary>Completes when the client is gone.</summary>
        public Task Finished { get; }

        /// <summary>Has the client forget the text it shows.</summary>
        public void Clear() => Add(VoiceMessage.ClearText, []);

        public void Show(VoiceText kind, ZText text) => Add(VoiceMessage.Text, TextMessage.Write(kind, text));

        public void ShowUpperWindow(string lines) => Add(VoiceMessage.UpperWindow, Encoding.UTF8.GetBytes(lines));

        public void ShowState(VoiceState state) => Add(VoiceMessage.State, [(byte)state]);

        /// <param name="map">The content of a <see cref="VoiceMessage.Map"/>.</param>
        public void ShowMap(byte[] map)
        {
            lock (waitingLock)
            {
                waitingMap = map;
            }

            signal.Writer.TryWrite(true);
        }

        /// <summary>Disconnects the client, once it has been sent everything.</summary>
        public void Complete() => signal.Writer.TryComplete();

        /// <summary>Disconnects the client now.</summary>
        public void Close()
        {
            signal.Writer.TryComplete();

            connection.Dispose();
        }

        private void Add(VoiceMessage type, byte[] content)
        {
            bool isBehind;

            lock (waitingLock)
            {
                waiting.Enqueue((type, content));

                isBehind = waiting.Count > MaxWaitingTexts;
            }

            if (isBehind)
            {
                Close();

                return;
            }

            signal.Writer.TryWrite(true);
        }

        private async Task SendWaitingAsync()
        {
            try
            {
                await foreach (bool _ in signal.Reader.ReadAllAsync())
                {
                    while (TryTake(out VoiceMessage type, out byte[] content))
                    {
                        await connection.SendAsync(type, content);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // it's gone
            }

            Close();
        }

        private bool TryTake(out VoiceMessage type, out byte[] content)
        {
            lock (waitingLock)
            {
                if (waiting.TryDequeue(out (VoiceMessage Type, byte[] Content) next))
                {
                    (type, content) = next;

                    return true;
                }

                type = VoiceMessage.Map;
                content = waitingMap ?? [];

                bool hasMap = waitingMap != null;

                waitingMap = null;

                return hasMap;
            }
        }

        /// <summary>A display has nothing to say: this only notices when it's gone.</summary>
        private async Task ReceiveAsync()
        {
            while (await connection.ReceiveAsync() != null)
            {
            }

            Close();
        }
    }
}
