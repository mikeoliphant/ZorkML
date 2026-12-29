using Whisper.net;
using ZorkML.Recognition;

namespace ZorkML.Whisper
{
    /// <summary>Turns speech into text, on the CPU: the graphics card is busy with the model.</summary>
    public class WhisperRecognizer : IRecognizer
    {
        // Whisper counts audio in fiftieths of a second, and is made for 30 seconds of it, whatever is said in them
        private const int ContextPerSecond = 50;
        private const int FullContext = 30 * ContextPerSecond;

        // How much more than the audio there is to look at. Less than 30 seconds is faster, but with too little to spare it
        // says short things twice ("North. North.").
        private const int SpareContext = 512;

        // it returns nothing for less than a second
        private const float MinSeconds = 1.5f;

        // The prompt isn't an instruction: Whisper goes on as if it had written it, and takes over the style, short sentences,
        // and the words
        private const string Examples =
            "Playing a text adventure. North. Take the lamp. Examine it. Go southwest. Open the door. Inventory. Save. Restore. Where am I?";

        // more than this doesn't fit in the prompt, where a made-up name takes more room than other words
        private const int MaxNames = 30;
        private const int MaxWords = 50;

        private readonly WhisperFactory factory;
        private readonly WhisperVocabulary vocabulary;

        public WhisperRecognizer(string modelPath)
        {
            factory = WhisperFactory.FromPath(modelPath);
            vocabulary = new WhisperVocabulary(modelPath);
        }

        public bool IsUsualWord(string word) => vocabulary.Contains(word);

        /// <summary>The text that it goes on from: examples, and the words that came up last, with the names among them at the end.</summary>
        public string PromptFor(RecognizerHints hints)
        {
            if (hints.Recent.Count == 0)
            {
                return "";
            }

            string[] names = [.. hints.Recent.Where(word => !IsUsualWord(word)).TakeLast(MaxNames)];

            // if it's too long after all, Whisper drops the start
            IEnumerable<string> words = hints.Recent.Where(IsUsualWord).TakeLast(MaxWords - names.Length).Concat(names);

            return $"{Examples} Words in the game: {string.Join(", ", words)}.";
        }

        public async Task<string> RecognizeAsync(float[] speech, RecognizerHints hints)
        {
            float[] samples = new float[Math.Max(speech.Length, (int)(MinSeconds * SpeechAudio.SampleRate))];
            speech.CopyTo(samples, 0);

            int context = samples.Length * ContextPerSecond / SpeechAudio.SampleRate + SpareContext;

            await using WhisperProcessor processor = factory.CreateBuilder()
                .WithLanguage("en")
                .WithThreads(Math.Max(1, Environment.ProcessorCount / 2))
                .WithPrompt(PromptFor(hints))
                .WithNoContext()
                .WithSingleSegment()
                .WithAudioContextSize(Math.Min(FullContext, context))
                .Build();

            string text = "";

            await foreach (SegmentData segment in processor.ProcessAsync(samples))
            {
                text += segment.Text;
            }

            return text.Trim();
        }

        public void Dispose() => factory.Dispose();
    }
}
