namespace ZorkML.Narration.AudioCpp
{
    /// <summary>
    /// Speaks with any of the speech models here, and changes to another one while it's in use. Only one is loaded at a time.
    /// </summary>
    public class SwitchableVoice : IVoice
    {
        private readonly Lock loadLock = new();

        // held while speaking, so that a voice isn't gone in the middle of a sentence
        private readonly Lock voiceLock = new();

        private volatile IVoice? voice;
        private VoiceSource? loaded;

        /// <summary>Whether there's a voice to speak with.</summary>
        public bool IsLoaded => voice != null;

        public int SampleRate => voice?.SampleRate ?? 24000;

        public IReadOnlyList<string> Narrators => voice?.Narrators ?? [];

        /// <summary>Who a model can speak as, without loading it.</summary>
        public static IReadOnlyList<string> NarratorsOf(VoiceSource source) => source.Model switch
        {
            KokoroVoice.Model => KokoroVoice.AllNarrators,
            PocketVoice.Model => PocketVoice.FindNarrators(source.RecordingsFolder ?? ""),
            _ => [],
        };

        /// <summary>Whether this is what the voice was loaded from.</summary>
        public bool IsFrom(VoiceSource source)
        {
            lock (loadLock)
            {
                return loaded == source;
            }
        }

        /// <summary>
        /// Changes to another voice, if it isn't loaded already, from the next sentence on. If that fails, the one before stays.
        /// </summary>
        /// <param name="onChanged">Called when the next sentence is the new one's. The old one may still be speaking.</param>
        public void Load(VoiceSource source, Action? onChanged = null)
        {
            lock (loadLock)
            {
                if (loaded == source)
                {
                    return;
                }

                IVoice next = Create(source);

                IVoice? last = voice;

                voice = next;
                loaded = source;

                onChanged?.Invoke();

                // once it has finished what it's saying
                lock (voiceLock)
                {
                    last?.Dispose();
                }
            }
        }

        public void Speak(string sentence, string narrator, Func<ReadOnlySpan<float>, bool> onAudio)
        {
            lock (voiceLock)
            {
                voice?.Speak(sentence, narrator, onAudio);
            }
        }

        private static IVoice Create(VoiceSource source) => source.Model switch
        {
            KokoroVoice.Model => new KokoroVoice(source.File, source.IsOnGraphicsCard),
            PocketVoice.Model => new PocketVoice(source.File, source.RecordingsFolder ?? "", source.IsOnGraphicsCard),
            _ => throw new ArgumentException($"There's no voice for the model \"{source.Model}\".", nameof(source)),
        };

        public void Dispose()
        {
            lock (loadLock)
            {
                lock (voiceLock)
                {
                    voice?.Dispose();
                    voice = null;
                }

                loaded = null;
            }
        }
    }
}
