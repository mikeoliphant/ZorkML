using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;

// Shared with the phone app, which compiles this file too.
namespace ZorkML.Voice
{
    /// <summary>What the phone and the PC tell each other.</summary>
    public enum VoiceMessage : byte
    {
        /// <summary>Both ways, first: the protocol's version, as text.</summary>
        Hello = 1,

        /// <summary>From the phone: what the microphone hears, all the time. 16-bit mono samples at
        /// <see cref="VoiceProtocol.SampleRate"/>.</summary>
        Audio = 2,

        /// <summary>From the phone: it has finished saying something, or was stopped. The number it had.</summary>
        SpeechEnded = 3,

        /// <summary>From a <see cref="ClientParts.Speaker"/>, right after its <see cref="Parts"/> and when the player changes
        /// something: how to read, as <see cref="VoiceSettings"/>.</summary>
        Voice = 4,

        /// <summary>From the phone, always after <see cref="DropSpeech"/>: the place it dropped the speech from, or -1 if it didn't
        /// drop any.</summary>
        SpeechDropped = 5,

        /// <summary>From the phone, or another client, right after its <see cref="Hello"/>: what it's for, as
        /// <see cref="ClientParts"/>.</summary>
        Parts = 6,

        /// <summary>From the phone: a line the player typed, as text.</summary>
        Line = 7,

        /// <summary>From the phone: a key the player pressed when the game wanted one (see <see cref="WantsKey"/>), as text. Empty
        /// for Enter.</summary>
        Key = 8,

        /// <summary>From the phone, right after its <see cref="Voice"/> if so, and when it changes: 1 while the player types, and 0
        /// when they talk. Nothing is read aloud while they type.</summary>
        Typing = 9,

        /// <summary>From the PC: say this, with the phone's own voice. A number, then the text. A heading has an empty line after
        /// it.</summary>
        Say = 10,

        /// <summary>From the PC: stop talking.</summary>
        StopSpeaking = 11,

        /// <summary>From the PC, to a phone and to displays: what it's doing, as a <see cref="VoiceState"/>.</summary>
        State = 12,

        /// <summary>From the PC: text to show (see <see cref="TextMessage"/>).</summary>
        Text = 13,

        /// <summary>From the PC: some of what its own voice says, to play after what came before. A number, the sample rate, then
        /// 16-bit mono samples.</summary>
        Speech = 14,

        /// <summary>From the PC: that was all of the <see cref="Speech"/> with this number. The phone always answers with
        /// <see cref="SpeechEnded"/>, unless it has already.</summary>
        SpeechComplete = 15,

        /// <summary>From the PC, once at the start: who its voice can speak as, a line for each. That's the
        /// <see cref="VoiceModel"/>, a tab, and the narrator's name. A model that isn't on the PC has none.</summary>
        Narrators = 16,

        /// <summary>From the PC, between the parts of its <see cref="Speech"/>: a place where that can be dropped from. The
        /// speech's number, then the place's, as text.</summary>
        Place = 17,

        /// <summary>From the PC: drop the speech with this number that hasn't been played, from the next <see cref="Place"/> on. Other
        /// speech follows instead.</summary>
        DropSpeech = 18,

        /// <summary>From the PC, to a <see cref="ClientParts.Display"/>: the map as it is now (see <see cref="MapMessage"/>).</summary>
        Map = 19,

        /// <summary>From the PC, to a client that's only a <see cref="ClientParts.Display"/>, when it has connected: forget the
        /// text shown so far, as the latest follows.</summary>
        ClearText = 20,

        /// <summary>From the PC, to a phone, before anything to show: an id of the game being played, as text. With another one than
        /// the last time, what the phone still shows is from another game. Apps from before this ignore it.</summary>
        Game = 21,

        /// <summary>From the PC: the lines at the top of the game's screen, such as its status line, as text. Apps from before this
        /// ignore it.</summary>
        UpperWindow = 22,

        /// <summary>From the PC, to a phone, at the start and after each line: 1 if the game waits for a single key, and 0 if it
        /// waits for a line. It also shows that the PC takes typed lines. Apps from before this ignore it.</summary>
        WantsKey = 23,
    }

    /// <summary>What a client is for the game. The PC takes those with all of these, one at a time, and any number of those
    /// that are only a display.</summary>
    [Flags]
    public enum ClientParts : byte
    {
        None = 0,

        /// <summary>It sends what the player says.</summary>
        Microphone = 1,

        /// <summary>It reads the text aloud.</summary>
        Speaker = 2,

        /// <summary>It shows the game.</summary>
        Display = 4,

        All = Microphone | Speaker | Display,
    }

    public enum VoiceSource : byte
    {
        /// <summary>The phone's own.</summary>
        Phone,

        /// <summary>The PC's, if it has one.</summary>
        PC,
    }

    /// <summary>The speech models the PC's voice can use.</summary>
    public enum VoiceModel : byte
    {
        PocketTts,
        Kokoro,
    }

    /// <summary>How the player wants the text to be read.</summary>
    /// <param name="Narrator">For the PC's voice: who it speaks as. Empty for its default.</param>
    /// <param name="IsJoined">For the PC's voice: whether it reads several sentences in one go, but for the first.</param>
    /// <param name="Model">For the PC's voice: the speech model.</param>
    /// <param name="IsOnGraphicsCard">For the PC's voice: whether it runs on the graphics card, and not on the CPU.</param>
    public record VoiceSettings(VoiceSource Source = VoiceSource.PC, string Narrator = "", bool IsJoined = false,
                                VoiceModel Model = VoiceModel.PocketTts, bool IsOnGraphicsCard = false)
    {
        public override string ToString() => $"{Source}\n{Narrator}\n{IsJoined}\n{Model}\n{IsOnGraphicsCard}";

        /// <summary>From <see cref="ToString"/>, or null if it's something else.</summary>
        public static VoiceSettings? Parse(string text)
        {
            if (text.Split('\n') is not [string source, string narrator, string isJoined, string model, string isOnGraphicsCard] ||
                !Enum.TryParse(source, out VoiceSource whose) || !bool.TryParse(isJoined, out bool joined) ||
                !Enum.TryParse(model, out VoiceModel which) || !bool.TryParse(isOnGraphicsCard, out bool onGraphicsCard))
            {
                return null;
            }

            return new VoiceSettings(whose, narrator, joined, which, onGraphicsCard);
        }
    }

    public enum VoiceState : byte
    {
        Listening,

        /// <summary>The player is saying something.</summary>
        Hearing,

        /// <summary>Working out what was said, or what to answer.</summary>
        Thinking,

        /// <summary>Only for displays: there's no phone to talk to.</summary>
        NoPhone,
    }

    public enum VoiceText : byte
    {
        Player,
        Game,
        Reply,
        Info,
    }

    public static class VoiceProtocol
    {
        public const string Version = "7";

        public const int DefaultPort = 27480;

        public const int SampleRate = 16000;

        /// <summary>The speech models, as the player sees them.</summary>
        public static IReadOnlyList<(string Name, VoiceModel Model)> Models { get; } =
            [("Pocket TTS", VoiceModel.PocketTts), ("Kokoro", VoiceModel.Kokoro)];
    }

    /// <summary>One end of the connection between the phone and the PC.</summary>
    public class VoiceConnection : IDisposable
    {
        // a type and a length
        private const int HeaderSize = 5;

        // far more than anything sent: a longer one is from something that isn't ours
        private const int MaxLength = 1 << 20;

        private readonly TcpClient client;
        private readonly NetworkStream stream;
        private readonly SemaphoreSlim sending = new(1);

        // How long the other end can be gone without a sign, such as a PC gone to sleep. Seconds: until it's asked, and between
        // the times it's asked again.
        private const int KeepAliveTime = 10;
        private const int KeepAliveInterval = 5;
        private const int KeepAliveRetries = 3;

        public VoiceConnection(TcpClient client)
        {
            this.client = client;

            // small messages, wanted at once
            client.NoDelay = true;

            // a client that only shows the game would never notice otherwise, as it sends nothing
            client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            client.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, KeepAliveTime);
            client.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, KeepAliveInterval);
            client.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, KeepAliveRetries);

            stream = client.GetStream();
        }

        /// <summary>Sends a message. Messages from several threads go one after the other.</summary>
        public async Task SendAsync(VoiceMessage type, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default)
        {
            byte[] message = new byte[HeaderSize + content.Length];

            message[0] = (byte)type;
            BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(1), content.Length);
            content.CopyTo(message.AsMemory(HeaderSize));

            await sending.WaitAsync(cancellationToken);

            try
            {
                await stream.WriteAsync(message, cancellationToken);
            }
            finally
            {
                sending.Release();
            }
        }

        public Task SendAsync(VoiceMessage type, string text) => SendAsync(type, Encoding.UTF8.GetBytes(text));

        public Task SendAsync(VoiceMessage type, int number, string text = "") => SendAsync(type, NumberedContent(number, text));

        /// <summary>The next message, or null when the other end is gone.</summary>
        public async Task<(VoiceMessage Type, byte[] Content)?> ReceiveAsync(CancellationToken cancellationToken = default)
        {
            byte[] header = new byte[HeaderSize];

            try
            {
                await stream.ReadExactlyAsync(header, cancellationToken);

                int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(1));

                if (length < 0 || length > MaxLength)
                {
                    return null;
                }

                byte[] content = new byte[length];

                await stream.ReadExactlyAsync(content, cancellationToken);

                return ((VoiceMessage)header[0], content);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                return null;
            }
        }

        public static string TextOf(byte[] content) => Encoding.UTF8.GetString(content);

        /// <summary>The content of a message with a number and a text, for <see cref="NumberedTextOf"/>.</summary>
        public static byte[] NumberedContent(int number, string text)
        {
            byte[] content = new byte[4 + Encoding.UTF8.GetByteCount(text)];

            BinaryPrimitives.WriteInt32LittleEndian(content, number);
            Encoding.UTF8.GetBytes(text, content.AsSpan(4));

            return content;
        }

        public static (int Number, string Text) NumberedTextOf(byte[] content) =>
            (BinaryPrimitives.ReadInt32LittleEndian(content), Encoding.UTF8.GetString(content.AsSpan(4)));

        public void Dispose() => client.Dispose();
    }
}
