using System.Text.RegularExpressions;
using AudioCpp;

namespace ZorkML.Voice
{
    /// <summary>
    /// Kokoro, run by audio.cpp on the CPU or the graphics card. It speaks with voices of its own. It makes a sentence whole
    /// before handing over any of it, or the part up to a dash.
    /// </summary>
    public partial class KokoroVoice : IVoice
    {
        private const string DefaultNarrator = "Heart";

        private const string British = " (British)";

        // The most text it makes at once, in characters. The model takes 510 phonemes, which this stays under; its own default
        // of 240 would cut some sentences.
        private const string MaxTextLength = "480";

        // There's up to a second of silence around what it makes. This much is kept, for the pauses.
        private const float SilenceBefore = 0.05f;
        private const float SilenceAfterSentence = 0.35f;
        private const float SilenceAfterDash = 0.25f;
        private const float SilenceAfterClause = 0.15f;

        // silence is less than this, of the loudest
        private const float SilenceLevel = 0.02f;

        // The model's English voices: "a" is American and "b" British, "f" is female and "m" male
        private static readonly string[] VoiceIds =
        [
            "af_alloy", "af_aoede", "af_bella", "af_heart", "af_jessica", "af_kore", "af_nicole", "af_nova", "af_river",
            "af_sarah", "af_sky", "am_adam", "am_echo", "am_eric", "am_fenrir", "am_liam", "am_michael", "am_onyx", "am_puck",
            "am_santa", "bf_alice", "bf_emma", "bf_isabella", "bf_lily", "bm_daniel", "bm_fable", "bm_george", "bm_lewis",
        ];

        private static readonly SortedDictionary<string, string> IdsByNarrator =
            new(VoiceIds.ToDictionary(NarratorOf), StringComparer.OrdinalIgnoreCase);

        private readonly AudioCppRegistry registry;
        private readonly AudioCppModel model;
        private readonly AudioCppSession session;
        private readonly Lock speechLock = new();

        /// <param name="modelPath">The folder with the model, a .gguf file.</param>
        /// <param name="isOnGraphicsCard">Whether it runs on the graphics card, through Vulkan, and not on the CPU.</param>
        /// <exception cref="IOException">The model or audio.cpp isn't there.</exception>
        /// <exception cref="AudioCppException">It can't be run, such as when there's no graphics card that can.</exception>
        public KokoroVoice(string modelPath, bool isOnGraphicsCard)
        {
            string file = FindModel(modelPath) ?? throw new FileNotFoundException($"There's no Kokoro model in {modelPath}.");

            try
            {
                registry = AudioCppRegistry.Create();
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                // Without audiocpp.dll, Windows finds the C# library AudioCpp.dll instead, which has none of its functions
                throw new FileNotFoundException("Kokoro needs audio.cpp, which this ZorkML was built without.", ex);
            }

            // with half of the processor's threads, which is one for each core: more are no faster
            BackendConfig backend = new(isOnGraphicsCard ? "vulkan" : "cpu", 0, Math.Max(1, Environment.ProcessorCount / 2));

            model = registry.Load(file, "kokoro_tts");
            session = model.CreateSession("tts", "offline", backend);

            // the first time takes longer, which the player shouldn't have to wait for
            Speak("Ready.", DefaultNarrator, false, _ => true);
        }

        public static IReadOnlyList<string> AllNarrators { get; } = [.. IdsByNarrator.Keys];

        public int SampleRate => 24000;

        public IReadOnlyList<string> Narrators => AllNarrators;

        /// <summary>The model in a folder, or null if there's none.</summary>
        public static string? FindModel(string modelPath) =>
            Directory.Exists(modelPath) ? Directory.GetFiles(modelPath, "*.gguf").Order().FirstOrDefault() : null;

        /// <param name="isWarmedUp">Does nothing: its sentences start well.</param>
        public void Speak(string sentence, string narrator, bool isWarmedUp, Func<ReadOnlySpan<float>, bool> onAudio)
        {
            string voiceId = IdsByNarrator.GetValueOrDefault(narrator) ?? IdsByNarrator[DefaultNarrator];

            // It doesn't know "--", and hardly pauses at a real dash. So the parts are spoken by themselves.
            string[] parts = [.. Dash().Split(sentence).Where(part => part.Any(char.IsLetterOrDigit))];

            // it can be a part of a sentence too
            float silenceAtEnd = sentence.TrimEnd().EndsWith(',') ? SilenceAfterClause : SilenceAfterSentence;

            for (int i = 0; i < parts.Length; i++)
            {
                bool isLast = i == parts.Length - 1;

                // with the dash, it doesn't sound like the end of a sentence
                float[] samples = Generate(isLast ? parts[i] : $"{parts[i]} —", voiceId);

                if (!onAudio(Trim(samples, isLast ? silenceAtEnd : SilenceAfterDash)))
                {
                    return;
                }
            }
        }

        private float[] Generate(string text, string voiceId)
        {
            using AudioCppRequest request = new();

            request.SetText(text);
            request.SetVoiceId(voiceId);
            request.SetOption("text_chunk_size", MaxTextLength);

            lock (speechLock)
            {
                using AudioCppResult result = session.Run(request);

                return result.Audio?.Samples ?? [];
            }
        }

        /// <summary>Cuts the silence at both ends to what's wanted there, or adds to it at the end.</summary>
        private float[] Trim(float[] samples, float silenceAfter)
        {
            float silent = samples.Length > 0 ? SilenceLevel * samples.Max(Math.Abs) : 0;
            int first = Array.FindIndex(samples, sample => Math.Abs(sample) > silent);

            if (first < 0)
            {
                return [];
            }

            int last = Array.FindLastIndex(samples, sample => Math.Abs(sample) > silent);
            int start = Math.Max(0, first - (int)(SilenceBefore * SampleRate));

            float[] trimmed = new float[last + 1 - start + (int)(silenceAfter * SampleRate)];

            samples.AsSpan(start, Math.Min(samples.Length - start, trimmed.Length)).CopyTo(trimmed);

            return trimmed;
        }

        [GeneratedRegex(@"\s*(?:--+|—)\s*")]
        private static partial Regex Dash();

        // "bm_george" is "George (British)"
        private static string NarratorOf(string id) =>
            $"{char.ToUpperInvariant(id[3])}{id[4..]}{(id[0] == 'b' ? British : "")}";

        public void Dispose()
        {
            lock (speechLock)
            {
                session.Dispose();
                model.Dispose();
                registry.Dispose();
            }
        }
    }
}
