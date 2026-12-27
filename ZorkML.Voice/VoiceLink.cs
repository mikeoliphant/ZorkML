using System.Collections.Concurrent;

namespace ZorkML.Voice
{
    /// <summary>
    /// Talks with the player: says one text at a time, and cuts what a microphone hears into utterances, knowing which of it
    /// was heard while the app itself was speaking.
    /// </summary>
    public class VoiceLink
    {
        // what the microphone still gives of the voice after it has ended
        private static readonly TimeSpan EchoTail = TimeSpan.FromMilliseconds(300);

        // A heading, such as a room's name, stands out by these: the voice can't be told to emphasize something
        private const float HeadingGain = 1.4f;
        private const float PauseBeforeHeading = 0.4f;
        private const float PauseAfterHeading = 0.8f;

        private readonly ISpeaker speaker;
        private readonly Segmenter segmenter = new();
        private readonly ConcurrentDictionary<int, TaskCompletionSource> beingSaid = new();

        // one thing is said at a time
        private readonly SemaphoreSlim speaking = new(1);

        private volatile StopListener? stopListener;
        private volatile VoiceSettings settings;
        private volatile CancellationTokenSource? stopping;
        private volatile bool isClosed;
        private long spokeUntil;
        private int lastNumber;

        /// <param name="settings">How the player wants the text to be read.</param>
        public VoiceLink(ISpeaker speaker, VoiceSettings settings)
        {
            this.speaker = speaker;
            this.settings = settings;

            speaker.Ended += number =>
            {
                if (beingSaid.TryGetValue(number, out TaskCompletionSource? said))
                {
                    said.TrySetResult();
                }
            };

            segmenter.IsAppSpeaking = () => IsSpeaking || Environment.TickCount64 < Interlocked.Read(ref spokeUntil);
            segmenter.Heard += utterance => Heard?.Invoke(utterance);
        }

        /// <summary>Raised for each utterance, when it has ended, on the thread that calls <see cref="Listen"/>.</summary>
        public event Action<Utterance>? Heard;

        /// <summary>Raised when the player said "stop" while something was being said, which has ended it.</summary>
        public event Action? StoppedByVoice;

        /// <summary>What to read with. Without one, it's the speaker's own voice.</summary>
        public IVoice? Voice { get; set; }

        /// <summary>Whether to listen for "stop" while something is being said.</summary>
        public bool CanStopByVoice { get; set; }

        /// <summary>How to read. A change counts from the next sentence.</summary>
        public VoiceSettings Settings
        {
            get => settings;
            set => settings = value;
        }

        public bool IsSpeaking => !beingSaid.IsEmpty;

        /// <summary>True while the player is saying something.</summary>
        public bool IsHearing => segmenter.IsHearing;

        /// <summary>Takes in what the microphone hears: mono, at <see cref="VoiceProtocol.SampleRate"/>.</summary>
        public void Listen(ReadOnlySpan<float> samples)
        {
            stopListener?.Write(samples);

            segmenter.Write(samples);
        }

        /// <summary>Says that an utterance was the player's (see <see cref="Segmenter.LearnVoice"/>).</summary>
        public void LearnVoice(Utterance utterance) => segmenter.LearnVoice(utterance);

        /// <summary>Says something, after what's being said already. Returns when it has been said, or was stopped.</summary>
        /// <param name="isWanted">Asked when it's this one's turn, for a text that may be out of date by then.</param>
        public async Task SayAsync(string text, Func<bool>? isWanted = null)
        {
            await speaking.WaitAsync();

            try
            {
                if (isClosed || text.Length == 0)
                {
                    return;
                }

                int number = ++lastNumber;
                TaskCompletionSource said = new(TaskCreationOptions.RunContinuationsAsynchronously);
                CancellationTokenSource stop = new();

                using StopListener? listener = CanStopByVoice ? new StopListener(text) : null;

                if (listener != null)
                {
                    listener.Heard += () =>
                    {
                        // it hears the same word several times
                        if (stop.IsCancellationRequested)
                        {
                            return;
                        }

                        StopSpeaking();

                        StoppedByVoice?.Invoke();
                    };
                }

                beingSaid[number] = said;
                stopping = stop;
                stopListener = listener;

                // Only now, so that nothing falls in between: it may have been closed, or stopped, before it could be told
                if (isClosed || isWanted?.Invoke() == false)
                {
                    stop.Cancel();
                    said.TrySetResult();
                }

                Task speech = Task.CompletedTask;

                if (!stop.IsCancellationRequested)
                {
                    if (Voice is IVoice voice && settings.Source == VoiceSource.PC)
                    {
                        speech = Task.Run(() => Speak(voice, number, text,
                            () => stop.IsCancellationRequested || said.Task.IsCompleted));
                    }
                    else
                    {
                        speaker.Say(number, text);
                    }
                }

                // if the voice fails, nothing ends
                if (await Task.WhenAny(said.Task, speech) == speech && speech.IsFaulted)
                {
                    said.TrySetResult();
                }

                await said.Task;

                stopListener = null;
                stopping = null;
                Interlocked.Exchange(ref spokeUntil, Environment.TickCount64 + (long)EchoTail.TotalMilliseconds);
                beingSaid.TryRemove(number, out _);

                // When stopped, it still finishes some of the sentence. The player can already talk meanwhile.
                await speech;
            }
            finally
            {
                speaking.Release();
            }
        }

        /// <summary>Ends what's being said.</summary>
        public void StopSpeaking()
        {
            stopping?.Cancel();

            speaker.StopSpeaking();
        }

        /// <summary>Ends what's being said, and says nothing any more, when the speaker is gone.</summary>
        public void Close()
        {
            isClosed = true;

            foreach (TaskCompletionSource said in beingSaid.Values)
            {
                said.TrySetResult();
            }
        }

        /// <summary>Speaks, playing it while it's being made.</summary>
        private void Speak(IVoice voice, int number, string text, Func<bool> isOver)
        {
            try
            {
                bool isFirst = true;

                foreach (SpokenPart part in SentenceSplitter.Split(text, settings.IsJoined))
                {
                    if (part.IsHeading && !isFirst)
                    {
                        Play(new float[(int)(PauseBeforeHeading * voice.SampleRate)], 1);
                    }

                    if (isOver())
                    {
                        break;
                    }

                    // for each part, so that a change is heard at once
                    VoiceSettings current = settings;

                    voice.Speak(part.Text, current.Narrator, current.IsWarmedUp,
                        samples => Play(samples, part.IsHeading ? HeadingGain : 1));

                    if (part.IsHeading)
                    {
                        Play(new float[(int)(PauseAfterHeading * voice.SampleRate)], 1);
                    }

                    isFirst = false;
                }
            }
            finally
            {
                speaker.Complete(number);
            }

            bool Play(ReadOnlySpan<float> samples, float gain)
            {
                if (isOver())
                {
                    return false;
                }

                if (gain == 1)
                {
                    speaker.Play(number, voice.SampleRate, samples);

                    return true;
                }

                float[] louder = new float[samples.Length];

                for (int i = 0; i < louder.Length; i++)
                {
                    louder[i] = Math.Clamp(samples[i] * gain, -1f, 1f);
                }

                speaker.Play(number, voice.SampleRate, louder);

                return true;
            }
        }
    }
}
