using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Threading.Channels;
using ZorkML.Remote;
using ZorkML.Speech;

namespace ZorkML.UI
{
    /// <summary>
    /// Reads the text of a game that's played on the phone aloud, with a speech model that runs there. It doesn't listen.
    /// </summary>
    public class ReadingVoice : IGameVoice
    {
        private readonly IVoice voice;
        private readonly VoiceLink talk;

        private readonly ConcurrentQueue<string> messages = new();
        private readonly Channel<(string Text, int Turn)> toRead = Channel.CreateUnbounded<(string, int)>();

        private Task warmingUp = Task.CompletedTask;
        private bool isWarm;

        private volatile bool isReading;

        // counts up when what's waiting to be read isn't wanted any more
        private volatile int turn;

        /// <param name="speaker">What it's played on, and nothing else is.</param>
        /// <param name="models">The speech models that the player can choose from.</param>
        /// <param name="settings">How to read. The model is one of those.</param>
        public ReadingVoice(IVoice voice, IPhoneSpeaker speaker, IReadOnlyList<(string Name, VoiceModel Model)> models, VoiceSettings settings)
        {
            this.voice = voice;

            Models = models;

            talk = new VoiceLink(speaker, settings) { Voice = voice };

            speaker.Failed += messages.Enqueue;

            _ = Task.Run(ReadAsync);
        }

        public IReadOnlyList<(string Name, VoiceModel Model)> Models { get; }

        /// <summary>How to read. Another narrator is heard from the next sentence on.</summary>
        public VoiceSettings Settings
        {
            get => talk.Settings;
            set => talk.Settings = value;
        }

        /// <summary>Who the voice can speak as, as far as that's known by now.</summary>
        public IReadOnlyList<string> Narrators => voice.Narrators;

        public bool IsReading => isReading;

        public bool IsListening => false;

        public bool CanListen => false;

        public bool IsHearing => false;

        public Vocabulary? Vocabulary => null;

        public Func<string> Prompt { get; set; } = () => "";

        public void SetReading(bool isOn)
        {
            isReading = isOn;

            if (!isOn)
            {
                StopReading();

                return;
            }

            if (!isWarm && warmingUp.IsCompleted)
            {
                warmingUp = Task.Run(WarmUp);
            }
        }

        public void SetListening(bool isOn)
        {
        }

        public void Read(string text)
        {
            if (isReading)
            {
                toRead.Writer.TryWrite((text, turn));
            }
        }

        public void StopReading()
        {
            Interlocked.Increment(ref turn);

            talk.StopSpeaking();
        }

        public void NoteTyping()
        {
        }

        public bool TryTakeHeard([NotNullWhen(true)] out HeardText? heard)
        {
            heard = null;

            return false;
        }

        public bool TryTakeMessage([NotNullWhen(true)] out string? message) => messages.TryDequeue(out message);

        /// <summary>Has the voice start, as its first sentence takes much longer than the others. What it makes isn't played. If it
        /// can't, reading goes off.</summary>
        private void WarmUp()
        {
            try
            {
                voice.Speak("Ready.", Settings.Narrator, _ => false);

                isWarm = true;
            }
            catch (Exception ex)
            {
                messages.Enqueue(ex.Message);

                isReading = false;
            }
        }

        private async Task ReadAsync()
        {
            await foreach ((string text, int textTurn) in toRead.Reader.ReadAllAsync())
            {
                bool isWanted() => isReading && textTurn == turn;

                if (!isWanted())
                {
                    continue;
                }

                try
                {
                    await talk.SayAsync(text, isWanted);
                }
                catch (Exception ex)
                {
                    messages.Enqueue($"The voice failed: {ex.Message}");
                }
            }
        }
    }
}
