using System.Runtime.InteropServices;
using AudioCpp;
using AudioDecode;
using AudioDsp;

namespace ZorkML.Voice
{
    /// <summary>
    /// Kyutai's Pocket TTS, run by audio.cpp on the CPU or the graphics card. It speaks with the voice of a recording, and reads a sentence a
    /// little differently each time. The first word often comes out wrong, for some narrators more than others.
    /// </summary>
    public class PocketVoice : IVoice
    {
        // twice as many are hardly faster
        private const int DefaultThreads = 4;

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

        // How much of a recording is used. More takes longer for the first sentence.
        private const int MaxRecordingSeconds = 10;

        // The most text it makes at once, in tokens. Its default of 50 would cut long sentences; SentenceSplitter does that
        // better.
        private const string MaxTextTokens = "1000";

        private readonly SpeechModel model;
        private readonly Lock speechLock = new();

        // their recordings, at the model's sample rate
        private readonly SortedDictionary<string, float[]> narrators = new(StringComparer.OrdinalIgnoreCase);

        /// <param name="modelPath">The folder with the model, a .gguf file. In it, a folder "narrators" with a recording for
        /// each voice to speak with, named after it. The first 10 seconds are used.</param>
        /// <param name="isOnGraphicsCard">Whether it runs on the graphics card, through Vulkan, and not on the CPU.</param>
        /// <exception cref="IOException">The model, the recordings or audio.cpp aren't there.</exception>
        /// <exception cref="AudioCppException">It can't be run, such as when there's no graphics card that can.</exception>
        public PocketVoice(string modelPath, bool isOnGraphicsCard, int threads = DefaultThreads)
        {
            string file = SpeechModel.Find(modelPath)
                ?? throw new FileNotFoundException($"There's no Pocket TTS model for audio.cpp (.gguf) in {modelPath}.");

            LoadNarrators(NarratorsFolder(modelPath));

            // it remembers what it found out about each recording
            Dictionary<string, string> options = new() { ["pocket_tts.voice_state_cache_slots"] = $"{narrators.Count}" };

            model = new SpeechModel(file, "pocket_tts", "streaming", isOnGraphicsCard, threads, options);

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

        public int SampleRate => 24000;

        public IReadOnlyList<string> Narrators => [.. narrators.Keys];

        public void Speak(string sentence, string narrator, bool isWarmedUp, Func<ReadOnlySpan<float>, bool> onAudio)
        {
            float[] recording = narrators.GetValueOrDefault(narrator)
                ?? narrators.GetValueOrDefault(DefaultNarrator)
                ?? narrators.Values.First();

            lock (speechLock)
            {
                if (!isWarmedUp || !SpeakWarmedUp(sentence, recording, onAudio))
                {
                    Generate(sentence, recording, onAudio);
                }
            }
        }

        /// <summary>Speaks with something before the sentence, which isn't handed over.</summary>
        /// <returns>False if it's not clear where the sentence starts. Nothing was handed over then.</returns>
        private bool SpeakWarmedUp(string sentence, float[] recording, Func<ReadOnlySpan<float>, bool> onAudio)
        {
            List<float> held = [];
            bool hasStarted = false;

            Generate(WarmUp + sentence, recording, samples =>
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

        private void Generate(string text, float[] recording, Func<ReadOnlySpan<float>, bool> onAudio)
        {
            int maxFrames = (int)((SpareSeconds + text.Length / MinLettersPerSecond) * FramesPerSecond);

            using AudioCppRequest request = new();

            request.SetText(text);
            request.SetVoiceAudio(recording, SampleRate);
            request.SetOption("max_frames", $"{maxFrames}");
            request.SetOption("text_chunk_tokens", MaxTextTokens);

            model.Session.StartStream(request);

            try
            {
                while (true)
                {
                    using AudioCppStreamEvent? made = model.Session.NextStreamEvent();

                    if (made == null)
                    {
                        break;
                    }

                    foreach (NamedAudio piece in made.Result.NamedAudio)
                    {
                        if (!onAudio(piece.Samples))
                        {
                            return;
                        }
                    }
                }
            }
            finally
            {
                model.Session.ResetStream();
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

                float[] mono = ToMono(recording);

                // audio.cpp would do this too, but not as well
                if (recording.SampleRate != SampleRate)
                {
                    mono = Resample(mono, recording.SampleRate);
                }

                narrators[Path.GetFileNameWithoutExtension(path)] = mono[..Math.Min(mono.Length, MaxRecordingSeconds * SampleRate)];
            }

            if (narrators.Count == 0)
            {
                throw new FileNotFoundException($"There are no recordings of narrators in {folder}.");
            }
        }

        /// <summary>Changes a recording to the model's sample rate. It starts a few milliseconds later, and loses as much at its
        /// end.</summary>
        private float[] Resample(float[] samples, int sampleRate)
        {
            using Resampler<float> resampler = new();

            resampler.Init(sampleRate, SampleRate, samples.Length, ResamplerOptions.Default);

            float[] converted = new float[resampler.GetMaxOutputSamples(samples.Length)];

            int count = resampler.Process(samples, converted);

            return converted[..count];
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

        public void Dispose()
        {
            lock (speechLock)
            {
                model.Dispose();
            }
        }
    }
}
