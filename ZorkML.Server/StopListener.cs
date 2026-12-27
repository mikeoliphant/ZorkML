using System.Speech.AudioFormat;
using System.Speech.Recognition;
using ZorkML.Voice;

namespace ZorkML.Server
{
    /// <summary>Listens for "stop" while the app is speaking, over its own voice.</summary>
    public class StopListener : IDisposable
    {
        private const int MaxPhrase = 40;

        private static readonly string[] StopWords = ["stop", "quiet"];

        private readonly SpeechAudioSource source = new(VoiceProtocol.SampleRate);
        private readonly SpeechRecognitionEngine engine = new();

        public event Action? Heard;

        /// <param name="spoken">What the app is about to say. The recognizer has to know those words too: otherwise the
        /// nearest thing to "stone" is "stop".</param>
        public StopListener(string spoken)
        {
            string[] words = [.. StopWords.Concat(GameWords.SplitWords(spoken)).Distinct()];

            engine.LoadGrammar(new Grammar(new GrammarBuilder(new Choices(words), 1, MaxPhrase)));
            engine.SetInputToAudioSource(source);

            // not only at the end of a phrase, which may not come while the app goes on talking
            engine.SpeechHypothesized += (_, e) => Check(e.Result.Text);
            engine.SpeechRecognized += (_, e) => Check(e.Result.Text);

            engine.RecognizeAsync(RecognizeMode.Multiple);
        }

        /// <summary>Whether there's a Vosk model to listen with.</summary>
        public static bool IsAvailable => SpeechRecognitionEngine.InstalledRecognizers().Count > 0;

        public void Write(ReadOnlySpan<float> samples) => source.Write(samples);

        private void Check(string text)
        {
            if (text.Split(' ').Any(StopWords.Contains))
            {
                Heard?.Invoke();
            }
        }

        public void Dispose()
        {
            engine.RecognizeAsyncCancel();
            engine.Dispose();
            source.Dispose();
        }
    }
}
