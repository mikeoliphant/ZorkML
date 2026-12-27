using System.Collections.Concurrent;
using System.Diagnostics;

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

        // besides what the voice itself leaves after a sentence
        private const float PauseAfterParagraph = 0.4f;

        // How long before the sound runs out the next has to be there
        private const double SpareSeconds = 0.3;

        // the voice's speed is measured with texts of at least this length: short ones take longer for each letter
        private const int MinMeasuredLength = 40;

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

        // how long the voice takes before the first sound, for each letter of a text; 0 until it's known
        private double secondsPerLetter;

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
                        speaker.Say(number, text.Replace($"{SpeechText.ParagraphEnd}", ""));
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
            // when what's been made so far will have been played
            Stopwatch clock = Stopwatch.StartNew();
            double soundEnd = 0;

            try
            {
                bool isFirst = true;
                bool isNewParagraph = false;

                foreach (SpokenPart part in SentenceSplitter.Split(text, settings.IsJoined))
                {
                    if (part.IsHeading && !isFirst)
                    {
                        Play(new float[(int)(PauseBeforeHeading * voice.SampleRate)], 1);
                    }
                    else if (isNewParagraph)
                    {
                        Play(new float[(int)(PauseAfterParagraph * voice.SampleRate)], 1);
                    }

                    if (isOver())
                    {
                        break;
                    }

                    string rest = part.Text;

                    while (rest.Length > 0 && !isOver())
                    {
                        string next = rest;
                        double untilSilence = soundEnd - clock.Elapsed.TotalSeconds - SpareSeconds;

                        rest = "";

                        // It would be silent in the middle of the text: better a part of the sentence in time
                        if (!isFirst && !part.IsHeading && secondsPerLetter > 0 && next.Length * secondsPerLetter > untilSilence)
                        {
                            (next, rest) = SentenceSplitter.Cut(next, (int)(Math.Max(0, untilSilence) / secondsPerLetter));
                        }

                        SpeakPart(next, part.IsHeading ? HeadingGain : 1);
                    }

                    if (part.IsHeading)
                    {
                        Play(new float[(int)(PauseAfterHeading * voice.SampleRate)], 1);
                    }

                    isFirst = false;
                    isNewParagraph = part.EndsParagraph;
                }
            }
            finally
            {
                speaker.Complete(number);
            }

            void SpeakPart(string spoken, float gain)
            {
                // for each part, so that a change is heard at once
                VoiceSettings current = settings;
                Stopwatch making = Stopwatch.StartNew();
                bool hasSound = false;

                voice.Speak(spoken, current.Narrator, current.IsWarmedUp, samples =>
                {
                    if (!hasSound && spoken.Length >= MinMeasuredLength)
                    {
                        secondsPerLetter = making.Elapsed.TotalSeconds / spoken.Length;
                    }

                    hasSound = true;

                    return Play(samples, gain);
                });
            }

            bool Play(ReadOnlySpan<float> samples, float gain)
            {
                if (isOver())
                {
                    return false;
                }

                soundEnd = Math.Max(soundEnd, clock.Elapsed.TotalSeconds) + (double)samples.Length / voice.SampleRate;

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
