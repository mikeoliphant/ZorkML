using Whisper.net;
using ZorkML.Voice;

namespace ZorkML.Server
{
    /// <summary>Turns speech into text, on the CPU: the graphics card is busy with the model.</summary>
    public class WhisperRecognizer : IDisposable
    {
        // Whisper counts audio in fiftieths of a second, and is made for 30 seconds of it, whatever is said in them
        private const int ContextPerSecond = 50;
        private const int FullContext = 30 * ContextPerSecond;

        // How much more than the audio there is to look at. Less than 30 seconds is faster, but with too little to spare it
        // says short things twice ("North. North.").
        private const int SpareContext = 512;

        // it returns nothing for less than a second
        private const float MinSeconds = 1.5f;

        private readonly WhisperFactory factory;

        public WhisperRecognizer(string modelPath)
        {
            factory = WhisperFactory.FromPath(modelPath);
        }

        /// <param name="prompt">Text to go on from, for its style and its words.</param>
        public async Task<string> RecognizeAsync(float[] speech, string prompt)
        {
            float[] samples = new float[Math.Max(speech.Length, (int)(MinSeconds * VoiceProtocol.SampleRate))];
            speech.CopyTo(samples, 0);

            int context = samples.Length * ContextPerSecond / VoiceProtocol.SampleRate + SpareContext;

            await using WhisperProcessor processor = factory.CreateBuilder()
                .WithLanguage("en")
                .WithThreads(Math.Max(1, Environment.ProcessorCount / 2))
                .WithPrompt(prompt)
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
