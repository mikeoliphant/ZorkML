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

        private readonly ISpeaker speaker;
        private readonly SpeechMaker maker;
        private readonly Segmenter segmenter = new();
        private readonly ConcurrentDictionary<int, TaskCompletionSource> beingSaid = new();

        // one thing is said at a time
        private readonly SemaphoreSlim speaking = new(1);

        private volatile StopListener? stopListener;
        private volatile CancellationTokenSource? stopping;
        private volatile bool isClosed;
        private volatile string spokenText = "";
        private long spokeUntil;
        private int lastNumber;

        /// <param name="settings">How the player wants the text to be read.</param>
        public VoiceLink(ISpeaker speaker, VoiceSettings settings)
        {
            this.speaker = speaker;

            maker = new SpeechMaker(speaker) { Settings = settings };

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

        /// <summary>The Vosk model to listen for "stop" with while something is being said; null to not listen for it.</summary>
        public string? StopModelPath { get; set; }

        /// <summary>How to read. Another narrator is heard from the next sentence on.</summary>
        public VoiceSettings Settings
        {
            get => maker.Settings;
            set => maker.Settings = value;
        }

        /// <summary>Says that <see cref="Voice"/> speaks with another model now, to have it heard from the next sentence on.</summary>
        public void ChangeVoice() => maker.ChangeVoice();

        public bool IsSpeaking => !beingSaid.IsEmpty;

        /// <summary>The text that's being said, or was last, and the one before it.</summary>
        public string SpokenText => spokenText;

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

                using StopListener? listener = StopModelPath is string path ? new StopListener(text, path) : null;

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

                // the one before may still be in what the microphone is hearing
                spokenText = $"{spokenText.Split('\0')[^1]}\0{text}";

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
                    if (Voice is IVoice voice && Settings.Source == VoiceSource.PC)
                    {
                        speech = Task.Run(() => maker.Speak(voice, number, text,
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
    }
}
