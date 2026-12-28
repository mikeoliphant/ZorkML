using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Threading.Channels;

namespace ZorkML.Recognition
{
    /// <summary>
    /// Turns what a microphone hears into texts, one after the other, on another thread. What the app itself says, as the microphone
    /// hears it, is left out. Nothing here waits: what was heard is there to be taken.
    /// </summary>
    public class Listener
    {
        private readonly Segmenter segmenter = new();
        private readonly Channel<(Utterance Utterance, IReadOnlyList<string> SpokenTexts)> toRecognize =
            Channel.CreateUnbounded<(Utterance, IReadOnlyList<string>)>();
        private readonly ConcurrentQueue<HeardText> heardTexts = new();
        private readonly ConcurrentQueue<UnheardSound> unheardSounds = new();

        // held while recognizing, so that the recognizer isn't gone in the middle of it
        private readonly SemaphoreSlim recognizing = new(1);

        private volatile IRecognizer? recognizer;
        private volatile bool isOn;
        private volatile bool hasBeenOn;
        private volatile bool isRecognizing;

        public Listener()
        {
            segmenter.Heard += OnHeard;
            segmenter.TooShort += seconds => AddUnheard($"a sound of {seconds:0.00} s → dropped (too short)", isMissed: false);

            _ = Task.Run(RecognizeAsync);
        }

        /// <summary>Raised when the recognizer failed, with what's wrong. On any thread.</summary>
        public event Action<string>? Failed;

        /// <summary>While it's off, nothing is heard, and what's being recognized is dropped.</summary>
        public bool IsOn
        {
            get => isOn;
            set
            {
                isOn = value;
                hasBeenOn |= value;
            }
        }

        public bool HasRecognizer => recognizer != null;

        /// <summary>True while someone is saying something, and until it's known what.</summary>
        public bool IsHearing => isOn && (segmenter.IsHearing || isRecognizing);

        /// <summary>True while what was said is being recognized. Part of <see cref="IsHearing"/>.</summary>
        public bool IsRecognizing => isOn && isRecognizing;

        /// <summary>
        /// Whether the recognizer knows a word well (see <see cref="IRecognizer.IsUsualWord"/>). It asks the one there is then. Null until
        /// it has been on, with a recognizer.
        /// </summary>
        public Func<string, bool>? IsUsualWord =>
            hasBeenOn && HasRecognizer ? word => recognizer?.IsUsualWord(word) != false : null;

        /// <summary>Whether the recognizer uses <see cref="RecognizerHints.Current"/>.</summary>
        public bool UsesCurrentWords => recognizer?.UsesCurrentWords == true;

        /// <summary>What the recognizer should know, asked for each utterance. Called on any thread.</summary>
        public Func<RecognizerHints> Hints { get; set; } = () => RecognizerHints.None;

        /// <summary>Tells whether the app is speaking, which the microphone hears too.</summary>
        public Func<bool> IsAppSpeaking
        {
            get => segmenter.IsAppSpeaking;
            set => segmenter.IsAppSpeaking = value;
        }

        /// <summary>What the app is saying, or was last: one text or more, in that order.</summary>
        public Func<IReadOnlyList<string>> SpokenTexts { get; set; } = () => [];

        /// <summary>Tells why an utterance isn't to be recognized, for a developer, or null if it is.</summary>
        public Func<Utterance, string?> WhyIgnored { get; set; } = _ => null;

        /// <summary>Uses another recognizer from now on, and disposes the one before. Waits until that's not busy.</summary>
        public void SetRecognizer(IRecognizer next)
        {
            recognizing.Wait();

            try
            {
                recognizer?.Dispose();

                recognizer = next;
            }
            finally
            {
                recognizing.Release();
            }
        }

        /// <summary>Takes in what the microphone hears: mono, at <see cref="SpeechAudio.SampleRate"/>. Never on two threads at a
        /// time.</summary>
        public void Listen(ReadOnlySpan<float> samples)
        {
            if (isOn)
            {
                segmenter.Write(samples);
            }
        }

        public bool TryTakeHeard([NotNullWhen(true)] out HeardText? heard) => heardTexts.TryDequeue(out heard);

        /// <summary>A sound that nothing comes of.</summary>
        public bool TryTakeUnheard([NotNullWhen(true)] out UnheardSound? sound) => unheardSounds.TryDequeue(out sound);

        private static float LengthOf(Utterance utterance) => (float)utterance.Samples.Length / SpeechAudio.SampleRate;

        private void AddUnheard(FormattableString description, bool isMissed) =>
            unheardSounds.Enqueue(new UnheardSound(FormattableString.Invariant(description), isMissed));

        private void OnHeard(Utterance utterance)
        {
            if (WhyIgnored(utterance) is string reason)
            {
                AddUnheard($"{LengthOf(utterance):0.0} s of sound → dropped ({reason})", isMissed: false);

                return;
            }

            toRecognize.Writer.TryWrite((utterance, SpokenTexts()));
        }

        private async Task RecognizeAsync()
        {
            await foreach ((Utterance utterance, IReadOnlyList<string> spokenTexts) in toRecognize.Reader.ReadAllAsync())
            {
                await recognizing.WaitAsync();

                try
                {
                    if (isOn && recognizer is IRecognizer current)
                    {
                        isRecognizing = true;

                        await RecognizeAsync(current, utterance, spokenTexts);
                    }
                }
                catch (Exception ex)
                {
                    Failed?.Invoke($"The speech recognizer failed: {ex.Message}");
                }
                finally
                {
                    isRecognizing = false;

                    recognizing.Release();
                }
            }
        }

        private async Task RecognizeAsync(IRecognizer current, Utterance utterance, IReadOnlyList<string> spokenTexts)
        {
            Stopwatch clock = Stopwatch.StartNew();

            string text = await current.RecognizeAsync(utterance.Samples, Hints());

            string details = FormattableString.Invariant($"in {clock.Elapsed.TotalSeconds:0.0} s");

            // it may have been turned off meanwhile
            if (!isOn)
            {
                return;
            }

            if (text.Length == 0)
            {
                AddUnheard($"heard nothing in {LengthOf(utterance):0.0} s of sound, {details} → dropped", isMissed: true);

                return;
            }

            if (utterance.WhileSpeaking && OwnVoice.IsHeardIn(text, spokenTexts))
            {
                AddUnheard($"heard \"{text}\" {details} → dropped (the app's own voice)", isMissed: true);

                return;
            }

            heardTexts.Enqueue(new HeardText(text, utterance.WhileSpeaking, () => segmenter.LearnVoice(utterance), details));
        }
    }
}
