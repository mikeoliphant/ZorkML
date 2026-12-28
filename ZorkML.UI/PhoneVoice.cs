using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

using ZorkML.Remote;
using ZorkML.Narration;
using ZorkML.Recognition;

namespace ZorkML.UI
{
    /// <summary>
    /// Reads the text of a game that's played on the phone aloud, and listens to the player, with what the phone has for both. The
    /// microphone is the app's: it passes on what that hears (<see cref="Listen"/>).
    /// </summary>
    public class PhoneVoice : IGameVoice
    {
        private readonly IVoice voice;
        private readonly AloudReader reader;
        private readonly Listener listener = new();

        private readonly ConcurrentQueue<string> messages = new();

        private Task warmingUp = Task.CompletedTask;
        private bool isWarm;

        private volatile VoiceSettings settings;

        /// <param name="speaker">What it's played on, and nothing else is.</param>
        /// <param name="models">The speech models that the player can choose from.</param>
        /// <param name="settings">How to read. The model is one of those.</param>
        /// <param name="recognizer">What to listen with. Null if the phone has nothing for that.</param>
        public PhoneVoice(IVoice voice, IPhoneSpeaker speaker, IReadOnlyList<(string Name, VoiceModel Model)> models, VoiceSettings settings,
            IRecognizer? recognizer = null)
        {
            this.voice = voice;
            this.settings = settings;

            Models = models;

            reader = new AloudReader(speaker, settings.Reading) { Voice = voice };

            listener.IsAppSpeaking = () => reader.IsSpeaking;
            listener.SpokenTexts = () => reader.SpokenTexts;

            if (recognizer != null)
            {
                listener.SetRecognizer(recognizer);
            }

            speaker.Failed += messages.Enqueue;
            reader.Failed += messages.Enqueue;
            listener.Failed += messages.Enqueue;
        }

        public IReadOnlyList<(string Name, VoiceModel Model)> Models { get; }

        /// <summary>How to read. Another narrator is heard from the next sentence on.</summary>
        public VoiceSettings Settings
        {
            get => settings;
            set
            {
                settings = value;
                reader.Settings = value.Reading;
            }
        }

        /// <summary>Who the voice can speak as, as far as that's known by now.</summary>
        public IReadOnlyList<string> Narrators => voice.Narrators;

        public bool IsReading => reader.IsOn;

        public bool IsListening => listener.IsOn;

        public bool CanListen => listener.HasRecognizer;

        public bool IsHearing => listener.IsHearing;

        public bool IsRecognizing => listener.IsRecognizing;

        public Func<string, bool>? IsUsualWord => listener.IsUsualWord;

        public bool UsesCurrentWords => listener.UsesCurrentWords;

        public Func<RecognizerHints> Hints
        {
            get => listener.Hints;
            set => listener.Hints = value;
        }

        public void SetReading(bool isOn)
        {
            reader.IsOn = isOn;

            if (isOn && !isWarm && warmingUp.IsCompleted)
            {
                warmingUp = Task.Run(WarmUp);
            }
        }

        public void SetListening(bool isOn) => listener.IsOn = isOn && CanListen;

        /// <summary>Takes in what the microphone hears: mono, at <see cref="SpeechAudio.SampleRate"/>. Always called on the same
        /// thread, or at least never on two at a time.</summary>
        public void Listen(ReadOnlySpan<short> samples)
        {
            if (listener.IsOn)
            {
                listener.Listen(SpeechAudio.ToFloats(MemoryMarshal.AsBytes(samples)));
            }
        }

        public void Read(string text) => reader.Read(text);

        public void StopReading() => reader.StopReading();

        /// <summary>Does nothing: a keyboard on the screen makes no noise.</summary>
        public void NoteTyping()
        {
        }

        public bool TryTakeHeard([NotNullWhen(true)] out HeardText? heard) => listener.TryTakeHeard(out heard);

        public bool TryTakeUnheard([NotNullWhen(true)] out UnheardSound? sound) => listener.TryTakeUnheard(out sound);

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

                reader.IsOn = false;
            }
        }
    }
}
