using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using ZorkML.Remote;
using ZorkML.Speech;

namespace ZorkML.UI
{
    /// <summary>
    /// Reads the text of a game that's played on the phone aloud, and listens to the player, with what the phone has for both. The
    /// microphone is the app's: it passes on what that hears (<see cref="Listen"/>).
    /// </summary>
    public class PhoneVoice : IGameVoice
    {
        private readonly IVoice voice;
        private readonly IRecognizer? recognizer;
        private readonly VoiceLink talk;

        private readonly ConcurrentQueue<string> messages = new();
        private readonly ConcurrentQueue<HeardText> heardTexts = new();
        private readonly ConcurrentQueue<UnheardSound> unheardSounds = new();
        private readonly Channel<(string Text, int Turn)> toRead = Channel.CreateUnbounded<(string, int)>();
        private readonly Channel<(Utterance Utterance, string SpokenText)> toRecognize = Channel.CreateUnbounded<(Utterance, string)>();

        private Task warmingUp = Task.CompletedTask;
        private bool isWarm;

        private volatile Vocabulary? vocabulary;
        private volatile bool isReading;
        private volatile bool isListening;
        private volatile bool isRecognizing;

        // counts up when what's waiting to be read isn't wanted any more
        private volatile int turn;

        /// <param name="speaker">What it's played on, and nothing else is.</param>
        /// <param name="models">The speech models that the player can choose from.</param>
        /// <param name="settings">How to read. The model is one of those.</param>
        /// <param name="recognizer">What to listen with. Null if the phone has nothing for that.</param>
        public PhoneVoice(IVoice voice, IPhoneSpeaker speaker, IReadOnlyList<(string Name, VoiceModel Model)> models, VoiceSettings settings,
            IRecognizer? recognizer = null)
        {
            this.voice = voice;
            this.recognizer = recognizer;

            Models = models;

            talk = new VoiceLink(speaker, settings) { Voice = voice };

            talk.Heard += utterance => toRecognize.Writer.TryWrite((utterance, talk.SpokenText));

            talk.TooShort += seconds => AddUnheard($"a sound of {seconds:0.00} s → dropped (too short)", isMissed: false);

            speaker.Failed += messages.Enqueue;

            _ = Task.Run(ReadAsync);
            _ = Task.Run(RecognizeAsync);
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

        public bool IsListening => isListening;

        public bool CanListen => recognizer != null;

        public bool IsHearing => isListening && (talk.IsHearing || isRecognizing);

        public bool IsRecognizing => isListening && isRecognizing;

        /// <summary>Knows every word as a usual one: what the recognizer has trouble with isn't known.</summary>
        public Vocabulary? Vocabulary => vocabulary;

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
            isListening = isOn && CanListen;

            if (isListening)
            {
                vocabulary ??= new Vocabulary();
            }
        }

        /// <summary>Takes in what the microphone hears: mono, at <see cref="SpeechAudio.SampleRate"/>. Always called on the same
        /// thread, or at least never on two at a time.</summary>
        public void Listen(ReadOnlySpan<short> samples)
        {
            if (isListening)
            {
                talk.Listen(SpeechAudio.ToFloats(MemoryMarshal.AsBytes(samples)));
            }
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

        /// <summary>Does nothing: a keyboard on the screen makes no noise.</summary>
        public void NoteTyping()
        {
        }

        public bool TryTakeHeard([NotNullWhen(true)] out HeardText? heard) => heardTexts.TryDequeue(out heard);

        public bool TryTakeUnheard([NotNullWhen(true)] out UnheardSound? sound) => unheardSounds.TryDequeue(out sound);

        private void AddUnheard(FormattableString description, bool isMissed) =>
            unheardSounds.Enqueue(new UnheardSound(FormattableString.Invariant(description), isMissed));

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

        private async Task RecognizeAsync()
        {
            await foreach ((Utterance utterance, string spokenText) in toRecognize.Reader.ReadAllAsync())
            {
                if (!isListening)
                {
                    continue;
                }

                isRecognizing = true;

                try
                {
                    Stopwatch clock = Stopwatch.StartNew();

                    string text = await recognizer!.RecognizeAsync(utterance.Samples, Prompt());

                    float seconds = (float)clock.Elapsed.TotalSeconds;

                    // it may have been turned off meanwhile
                    if (!isListening)
                    {
                        continue;
                    }

                    if (text.Length == 0)
                    {
                        float length = (float)utterance.Samples.Length / SpeechAudio.SampleRate;

                        AddUnheard($"heard nothing in {length:0.0} s of sound, in {seconds:0.0} s → dropped", isMissed: true);
                    }
                    else if (utterance.WhileSpeaking && OwnVoice.IsHeardIn(text, spokenText))
                    {
                        AddUnheard($"heard \"{text}\" in {seconds:0.0} s → dropped (the app's own voice)", isMissed: true);
                    }
                    else
                    {
                        heardTexts.Enqueue(new HeardText(text, utterance.WhileSpeaking, () => talk.LearnVoice(utterance), seconds));
                    }
                }
                catch (Exception ex)
                {
                    messages.Enqueue($"The speech recognizer failed: {ex.Message}");
                }
                finally
                {
                    isRecognizing = false;
                }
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
