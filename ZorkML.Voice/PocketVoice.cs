using System.Runtime.InteropServices;
using AudioDecode;
using SherpaOnnx;

namespace ZorkML.Voice
{
    /// <summary>
    /// Kyutai's Pocket TTS, run by sherpa-onnx on the CPU. It speaks with the voice of a recording, and reads a sentence a
    /// little differently each time. The first word often comes out wrong, for some narrators more than others.
    /// </summary>
    public class PocketVoice : IVoice
    {
        // more of them are no faster
        private const int DefaultThreads = 2;

        // of those tried, the one whose sentences start best
        private const string DefaultNarrator = "Stuart Bell";

        // Said before a sentence when warming up, and cut off at the pause after it. The pause has to be where one is likely:
        // anything else may be in the middle of the sentence.
        private const string WarmUp = "Okay. ";
        private const float MinWarmUpSeconds = 0.2f;
        private const float MaxWarmUpSeconds = 1.4f;
        private const float MinPauseSeconds = 0.12f;

        // of the pause, what's kept before the sentence
        private const float KeptPauseSeconds = 0.05f;

        // quiet is less than this, of the loudest
        private const float PauseLevel = 0.06f;

        // Sometimes the model doesn't notice that a sentence is over, and goes on for up to 40 seconds. This is more than the
        // slowest narrator needs.
        private const float SpareSeconds = 2;
        private const float MinLettersPerSecond = 10;
        private const float FramesPerSecond = 12.5f;

        private static readonly string[] ModelFiles =
        [
            "lm_flow.int8.onnx", "lm_main.int8.onnx", "encoder.onnx", "decoder.int8.onnx", "text_conditioner.onnx", "vocab.json",
            "token_scores.json",
        ];

        private readonly OfflineTts speech;
        private readonly Lock speechLock = new();
        private readonly SortedDictionary<string, OfflineTtsGenerationConfig> narrators = new(StringComparer.OrdinalIgnoreCase);

        /// <param name="modelPath">The folder with the model, as sherpa-onnx packs it. In it, a folder "narrators" with a
        /// recording for each voice to speak with, named after it. The first 10 seconds are used.</param>
        public PocketVoice(string modelPath, int threads = DefaultThreads)
        {
            // sherpa-onnx itself doesn't report what's missing, and crashes later
            string? missing = ModelFiles.Select(file => Path.Combine(modelPath, file))
                                        .FirstOrDefault(path => !File.Exists(path));

            if (missing != null)
            {
                throw new FileNotFoundException($"There's no {missing}.", missing);
            }

            LoadNarrators(NarratorsFolder(modelPath));

            OfflineTtsConfig config = new();

            config.Model.Pocket.LmFlow = Path.Combine(modelPath, "lm_flow.int8.onnx");
            config.Model.Pocket.LmMain = Path.Combine(modelPath, "lm_main.int8.onnx");
            config.Model.Pocket.Encoder = Path.Combine(modelPath, "encoder.onnx");
            config.Model.Pocket.Decoder = Path.Combine(modelPath, "decoder.int8.onnx");
            config.Model.Pocket.TextConditioner = Path.Combine(modelPath, "text_conditioner.onnx");
            config.Model.Pocket.VocabJson = Path.Combine(modelPath, "vocab.json");
            config.Model.Pocket.TokenScoresJson = Path.Combine(modelPath, "token_scores.json");
            config.Model.NumThreads = threads;

            speech = new OfflineTts(config);

            // the recording is only analyzed the first time, which the player shouldn't have to wait for
            Speak("Ready.", DefaultNarrator, false, _ => true);
        }

        /// <summary>The narrators there are recordings of, without loading the model.</summary>
        public static IReadOnlyList<string> FindNarrators(string modelPath)
        {
            string folder = NarratorsFolder(modelPath);

            return Directory.Exists(folder)
                ? [.. Directory.GetFiles(folder).Select(path => Path.GetFileNameWithoutExtension(path)).Order(StringComparer.OrdinalIgnoreCase)]
                : [];
        }

        private static string NarratorsFolder(string modelPath) => Path.Combine(modelPath, "narrators");

        public int SampleRate => speech.SampleRate;

        public IReadOnlyList<string> Narrators => [.. narrators.Keys];

        public void Speak(string sentence, string narrator, bool isWarmedUp, Func<ReadOnlySpan<float>, bool> onAudio)
        {
            OfflineTtsGenerationConfig settings = narrators.GetValueOrDefault(narrator)
                ?? narrators.GetValueOrDefault(DefaultNarrator)
                ?? narrators.Values.First();

            lock (speechLock)
            {
                if (!isWarmedUp || !SpeakWarmedUp(sentence, settings, onAudio))
                {
                    Generate(sentence, settings, onAudio);
                }
            }
        }

        /// <summary>Speaks with something before the sentence, which isn't handed over.</summary>
        /// <returns>False if it's not clear where the sentence starts. Nothing was handed over then.</returns>
        private bool SpeakWarmedUp(string sentence, OfflineTtsGenerationConfig settings, Func<ReadOnlySpan<float>, bool> onAudio)
        {
            List<float> held = [];
            bool hasStarted = false;

            Generate(WarmUp + sentence, settings, samples =>
            {
                if (hasStarted)
                {
                    return onAudio(samples);
                }

                held.AddRange(samples);

                int start = FindSentence(CollectionsMarshal.AsSpan(held));

                if (start >= 0)
                {
                    hasStarted = true;

                    return onAudio(CollectionsMarshal.AsSpan(held)[start..]);
                }

                // it would have been found by now
                return held.Count < MaxWarmUpSeconds * SampleRate;
            });

            return hasStarted;
        }

        /// <summary>Where the sentence starts after the warm-up, or -1.</summary>
        private int FindSentence(ReadOnlySpan<float> samples)
        {
            int blockSize = SampleRate / 100;
            float quiet = PauseLevel * PeakOf(samples);
            int pauseStart = 0;
            int spoken = 0;

            for (int at = 0; at + blockSize <= samples.Length && at < MaxWarmUpSeconds * SampleRate; at += blockSize)
            {
                if (PeakOf(samples.Slice(at, blockSize)) < quiet)
                {
                    continue;
                }

                // there can be silence before the warm-up too
                if (spoken >= MinWarmUpSeconds * SampleRate && at - pauseStart >= MinPauseSeconds * SampleRate)
                {
                    return at - (int)(KeptPauseSeconds * SampleRate);
                }

                pauseStart = at + blockSize;
                spoken += blockSize;
            }

            return -1;
        }

        private static float PeakOf(ReadOnlySpan<float> samples)
        {
            float peak = 0;

            foreach (float sample in samples)
            {
                peak = Math.Max(peak, Math.Abs(sample));
            }

            return peak;
        }

        private void Generate(string text, OfflineTtsGenerationConfig settings, Func<ReadOnlySpan<float>, bool> onAudio)
        {
            Exception? error = null;

            settings.Extra["max_frames"] = (int)((SpareSeconds + text.Length / MinLettersPerSecond) * FramesPerSecond);

            int OnSamples(IntPtr samples, int count, float progress, IntPtr arg)
            {
                float[] audio = new float[count];
                Marshal.Copy(samples, audio, 0, count);

                try
                {
                    return onAudio(audio) ? 1 : 0;
                }
                catch (Exception ex)
                {
                    // it can't pass through native code
                    error = ex;

                    return 0;
                }
            }

            OfflineTtsGeneratedAudio all = speech.GenerateWithConfig(text, settings, OnSamples);
            all.Dispose();

            if (error != null)
            {
                throw new InvalidOperationException("The audio couldn't be handed over.", error);
            }
        }

        private void LoadNarrators(string folder)
        {
            foreach (string path in Directory.Exists(folder) ? Directory.GetFiles(folder) : [])
            {
                DecodedAudio recording;

                try
                {
                    recording = AudioDecoder.DecodeFile(path);
                }
                catch (IOException ex)
                {
                    Console.WriteLine($"Not a narrator: {ex.Message}");

                    continue;
                }

                OfflineTtsGenerationConfig settings = new()
                {
                    ReferenceAudio = ToMono(recording),
                    ReferenceSampleRate = recording.SampleRate,

                    // what the model is made for; sherpa-onnx's default of 5 is for others
                    NumSteps = 1,
                };

                // It would cut at every "!" and "?", also in the middle of a sentence with a quote. SentenceSplitter does that
                // better.
                settings.Extra["min_char_in_sentence"] = 10000;
                settings.Extra["max_char_in_sentence"] = 10000;

                narrators[Path.GetFileNameWithoutExtension(path)] = settings;
            }

            if (narrators.Count == 0)
            {
                throw new FileNotFoundException($"There are no recordings of narrators in {folder}.");
            }
        }

        private static float[] ToMono(DecodedAudio audio)
        {
            float[] mono = new float[audio.Samples.Length / audio.Channels];

            for (int i = 0; i < mono.Length; i++)
            {
                for (int channel = 0; channel < audio.Channels; channel++)
                {
                    mono[i] += audio.Samples[i * audio.Channels + channel] / audio.Channels;
                }
            }

            return mono;
        }

        public void Dispose() => speech.Dispose();
    }
}
