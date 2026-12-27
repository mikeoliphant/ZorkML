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

        /// <summary>From the phone, right after its <see cref="Hello"/> and when the player changes something: how to read, as
        /// <see cref="VoiceSettings"/>.</summary>
        Voice = 4,

        /// <summary>From the PC: say this, with the phone's own voice. A number, then the text. A heading has an empty line after
        /// it.</summary>
        Say = 10,

        /// <summary>From the PC: stop talking.</summary>
        StopSpeaking = 11,

        /// <summary>From the PC: what it's doing, as a <see cref="VoiceState"/>.</summary>
        State = 12,

        /// <summary>From the PC: text to show. A <see cref="VoiceText"/>, then the text.</summary>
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
    /// <param name="IsWarmedUp">For the PC's voice: whether it says something before each sentence that isn't heard, as the
    /// first word often comes out wrong.</param>
    /// <param name="IsJoined">For the PC's voice: whether it reads several sentences in one go, but for the first.</param>
    /// <param name="Model">For the PC's voice: the speech model.</param>
    /// <param name="IsOnGraphicsCard">For the PC's voice, with Kokoro: whether it runs on the graphics card, and not on the
    /// CPU.</param>
    public record VoiceSettings(VoiceSource Source = VoiceSource.PC, string Narrator = "", bool IsWarmedUp = false, bool IsJoined = false,
                                VoiceModel Model = VoiceModel.PocketTts, bool IsOnGraphicsCard = false)
    {
        public override string ToString() => $"{Source}\n{Narrator}\n{IsWarmedUp}\n{IsJoined}\n{Model}\n{IsOnGraphicsCard}";

        /// <summary>From <see cref="ToString"/>, or null if it's something else. What the phone saved before there was a choice
        /// of models doesn't have the last two.</summary>
        public static VoiceSettings? Parse(string text)
        {
            if (text.Split('\n') is not [string source, string narrator, string isWarmedUp, string isJoined, .. string[] rest] ||
                !Enum.TryParse(source, out VoiceSource whose) || !bool.TryParse(isWarmedUp, out bool warmedUp) ||
                !bool.TryParse(isJoined, out bool joined))
            {
                return null;
            }

            VoiceSettings settings = new(whose, narrator, warmedUp, joined);

            return rest is [string model, string isOnGraphicsCard] && Enum.TryParse(model, out VoiceModel which) &&
                bool.TryParse(isOnGraphicsCard, out bool onGraphicsCard)
                ? settings with { Model = which, IsOnGraphicsCard = onGraphicsCard }
                : settings;
        }
    }

    public enum VoiceState : byte
    {
        Listening,

        /// <summary>The player is saying something.</summary>
        Hearing,

        /// <summary>Working out what was said, or what to answer.</summary>
        Thinking,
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
        public const string Version = "4";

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

        public VoiceConnection(TcpClient client)
        {
            this.client = client;

            // small messages, wanted at once
            client.NoDelay = true;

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

        public Task SendAsync(VoiceMessage type, int number, string text = "")
        {
            byte[] content = new byte[4 + Encoding.UTF8.GetByteCount(text)];

            BinaryPrimitives.WriteInt32LittleEndian(content, number);
            Encoding.UTF8.GetBytes(text, content.AsSpan(4));

            return SendAsync(type, content);
        }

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

        public static (int Number, string Text) NumberedTextOf(byte[] content) =>
            (BinaryPrimitives.ReadInt32LittleEndian(content), Encoding.UTF8.GetString(content.AsSpan(4)));

        public void Dispose() => client.Dispose();
    }
}
