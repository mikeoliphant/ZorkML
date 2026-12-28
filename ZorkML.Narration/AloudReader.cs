using System.Collections.Concurrent;
using System.Threading.Channels;

namespace ZorkML.Narration
{
    /// <summary>
    /// Reads texts aloud on a speaker, one at a time, and knows what's being read, for whoever has to tell that from other speech.
    /// Texts can be left to it (<see cref="Read"/>), or waited for (<see cref="SayAsync"/>).
    /// </summary>
    public class AloudReader
    {
        private readonly ISpeaker speaker;
        private readonly SpeechMaker maker;
        private readonly ConcurrentDictionary<int, TaskCompletionSource> beingSaid = new();

        // one thing is said at a time
        private readonly SemaphoreSlim speaking = new(1);

        private readonly Channel<(string Text, int Turn)> toRead = Channel.CreateUnbounded<(string, int)>();

        private volatile bool isOn;

        // counts up when what's waiting to be read isn't wanted any more
        private volatile int turn;

        private volatile CancellationTokenSource? stopping;
        private volatile bool isClosed;
        private volatile IReadOnlyList<string> spokenTexts = [];
        private int lastNumber;

        /// <param name="settings">How the text is to be read.</param>
        public AloudReader(ISpeaker speaker, ReadingSettings settings)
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

            _ = Task.Run(ReadAsync);
        }

        /// <summary>Raised when a text that was left to <see cref="Read"/> couldn't be read, with what's wrong. On any thread.</summary>
        public event Action<string>? Failed;

        /// <summary>While it's off, <see cref="Read"/> does nothing. Going off ends what's being read.</summary>
        public bool IsOn
        {
            get => isOn;
            set
            {
                bool wasOn = isOn;

                isOn = value;

                if (wasOn && !value)
                {
                    StopReading();
                }
            }
        }

        /// <summary>Waited for before each text that was left to <see cref="Read"/>, such as until the voice has been loaded.</summary>
        public Func<Task> GetReadyAsync { get; set; } = () => Task.CompletedTask;

        /// <summary>What to read with. Without one, an <see cref="IRemoteSpeaker"/> reads with its own, and others say nothing.</summary>
        public IVoice? Voice { get; set; }

        /// <summary>How to read. Another narrator is heard from the next sentence on.</summary>
        public ReadingSettings Settings
        {
            get => maker.Settings;
            set => maker.Settings = value;
        }

        /// <summary>Says that <see cref="Voice"/> speaks with another model now, to have it heard from the next sentence on.</summary>
        /// <param name="settings">How to read with that one.</param>
        public void ChangeVoice(ReadingSettings settings) => maker.ChangeVoice(settings);

        public bool IsSpeaking => !beingSaid.IsEmpty;

        /// <summary>The text that's being said, or was last, and before it the one before.</summary>
        public IReadOnlyList<string> SpokenTexts => spokenTexts;

        /// <summary>Reads something, after what's being read already.</summary>
        public void Read(string text)
        {
            if (isOn)
            {
                toRead.Writer.TryWrite((text, turn));
            }
        }

        /// <summary>Ends what's being read, and drops what's waiting to be.</summary>
        public void StopReading()
        {
            Interlocked.Increment(ref turn);

            StopSpeaking();
        }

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

                // the one before may still be in what a microphone is hearing
                spokenTexts = [.. spokenTexts.TakeLast(1), text];

                beingSaid[number] = said;
                stopping = stop;

                // Only now, so that nothing falls in between: it may have been closed, or stopped, before it could be told
                if (isClosed || isWanted?.Invoke() == false)
                {
                    stop.Cancel();
                    said.TrySetResult();
                }

                Task speech = Task.CompletedTask;

                if (!stop.IsCancellationRequested)
                {
                    if (Voice is IVoice voice)
                    {
                        speech = Task.Run(() => maker.Speak(voice, number, text,
                            () => stop.IsCancellationRequested || said.Task.IsCompleted));
                    }
                    else if (speaker is IRemoteSpeaker remote)
                    {
                        remote.Say(number, text);
                    }
                    else
                    {
                        said.TrySetResult();
                    }
                }

                // if the voice fails, nothing ends
                if (await Task.WhenAny(said.Task, speech) == speech && speech.IsFaulted)
                {
                    said.TrySetResult();
                }

                await said.Task;

                stopping = null;

                beingSaid.TryRemove(number, out _);

                // When stopped, it still finishes some of the sentence. It already counts as over meanwhile.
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

        private async Task ReadAsync()
        {
            await foreach ((string text, int textTurn) in toRead.Reader.ReadAllAsync())
            {
                bool isWanted() => isOn && textTurn == turn;

                try
                {
                    await GetReadyAsync();

                    if (isWanted())
                    {
                        await SayAsync(text, isWanted);
                    }
                }
                catch (Exception ex)
                {
                    Failed?.Invoke($"The voice failed: {ex.Message}");
                }
            }
        }
    }
}
