using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using ZorkML.Voice;

namespace ZorkML.Server
{
    /// <summary>
    /// A connected phone: cuts what its microphone hears into utterances, and has it say and show things. When the
    /// connection is gone, everything here is over at once, without errors.
    /// </summary>
    public class PhoneLink : IDisposable
    {
        // what the microphone still gives of the voice after it has ended
        private static readonly TimeSpan EchoTail = TimeSpan.FromMilliseconds(300);

        private readonly VoiceConnection connection;
        private readonly bool canStopByVoice;
        private readonly Segmenter segmenter = new();
        private readonly Channel<Utterance> heard = Channel.CreateUnbounded<Utterance>();
        private readonly ConcurrentDictionary<int, TaskCompletionSource> beingSaid = new();

        // one thing is said at a time
        private readonly SemaphoreSlim speaking = new(1);

        private readonly TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private volatile StopListener? stopListener;
        private volatile bool isGone;
        private volatile bool isThinking;
        private long spokeUntil;
        private int lastNumber;
        private VoiceState? shownState;

        /// <param name="canStopByVoice">Whether to listen for "stop" while something is being said.</param>
        public PhoneLink(VoiceConnection connection, bool canStopByVoice)
        {
            this.connection = connection;
            this.canStopByVoice = canStopByVoice;

            segmenter.IsAppSpeaking = () => IsSpeaking || Environment.TickCount64 < Interlocked.Read(ref spokeUntil);
            segmenter.Heard += utterance => heard.Writer.TryWrite(utterance);
        }

        /// <summary>Completes when nothing is being done for this phone any more.</summary>
        public Task Finished => finished.Task;

        private bool IsSpeaking => !beingSaid.IsEmpty;

        /// <summary>
        /// Plays with this phone until it's gone or the game has ended.
        /// </summary>
        public async Task PlayAsync(VoiceGame game)
        {
            try
            {
                await PlayUntilGoneAsync(game);
            }
            finally
            {
                finished.TrySetResult();
            }
        }

        private async Task PlayUntilGoneAsync(VoiceGame game)
        {
            Task receiving = ReceiveAsync();

            await game.WelcomeAsync(this);

            await foreach (Utterance utterance in heard.Reader.ReadAllAsync())
            {
                // the app's own voice, or "stop"
                if (utterance.WhileSpeaking)
                {
                    continue;
                }

                isThinking = true;
                await ShowStateAsync();

                SpokenLine line = await game.HandleAsync(utterance);

                if (line.Kind != SpokenKind.Rejected)
                {
                    segmenter.LearnVoice(utterance);
                }

                isThinking = false;
                await ShowStateAsync();

                if (game.IsFinished)
                {
                    await ShowAsync(VoiceText.Info, "The game has ended.");

                    break;
                }
            }

            connection.Dispose();

            await receiving;
        }

        /// <summary>Has the phone say something, after what it's saying already. Returns when it has, or was stopped.</summary>
        public async Task SayAsync(string text)
        {
            await speaking.WaitAsync();

            try
            {
                if (isGone || text.Length == 0)
                {
                    return;
                }

                using StopListener? listener = canStopByVoice ? new StopListener(text) : null;

                if (listener != null)
                {
                    listener.Heard += () => _ = SendAsync(connection.SendAsync(VoiceMessage.StopSpeaking, ""));
                }

                int number = ++lastNumber;
                TaskCompletionSource said = new(TaskCreationOptions.RunContinuationsAsynchronously);

                beingSaid[number] = said;
                stopListener = listener;

                // it may have gone before it could be told that this ended
                if (isGone)
                {
                    said.TrySetResult();
                }

                await SendAsync(connection.SendAsync(VoiceMessage.Say, number, text));

                await said.Task;

                stopListener = null;
                Interlocked.Exchange(ref spokeUntil, Environment.TickCount64 + (long)EchoTail.TotalMilliseconds);
                beingSaid.TryRemove(number, out _);
            }
            finally
            {
                speaking.Release();
            }
        }

        public Task ShowAsync(VoiceText kind, string text) =>
            SendAsync(connection.SendAsync(VoiceMessage.Text, (int)kind, text));

        private async Task ReceiveAsync()
        {
            while (await connection.ReceiveAsync() is (VoiceMessage type, byte[] content))
            {
                switch (type)
                {
                    case VoiceMessage.Audio:
                        Listen(content);

                        await ShowStateAsync();
                        break;

                    case VoiceMessage.SpeechEnded:
                        if (beingSaid.TryGetValue(VoiceConnection.NumberedTextOf(content).Number, out TaskCompletionSource? said))
                        {
                            said.TrySetResult();
                        }

                        break;
                }
            }

            isGone = true;
            heard.Writer.TryComplete();

            foreach (TaskCompletionSource said in beingSaid.Values)
            {
                said.TrySetResult();
            }
        }

        private void Listen(byte[] content)
        {
            ReadOnlySpan<short> audio = MemoryMarshal.Cast<byte, short>(content);
            float[] samples = new float[audio.Length];

            for (int i = 0; i < samples.Length; i++)
            {
                samples[i] = audio[i] / 32768f;
            }

            stopListener?.Write(samples);

            segmenter.Write(samples);
        }

        /// <summary>Tells the phone what's going on, if that has changed.</summary>
        private async Task ShowStateAsync()
        {
            VoiceState state = isThinking ? VoiceState.Thinking
                             : segmenter.IsHearing ? VoiceState.Hearing
                             : VoiceState.Listening;

            if (state == shownState)
            {
                return;
            }

            shownState = state;

            await SendAsync(connection.SendAsync(VoiceMessage.State, new[] { (byte)state }));
        }

        /// <summary>Waits for a message to be sent. If the phone is gone, receiving notices that too.</summary>
        private static async Task SendAsync(Task sending)
        {
            try
            {
                await sending;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
            }
        }

        public void Dispose() => connection.Dispose();
    }
}
