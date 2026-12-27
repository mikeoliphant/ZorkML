namespace ZorkML.Voice
{
    /// <summary>
    /// Speaks with whichever speech model the player has chosen, and changes to another one while it's in use. Only one is
    /// loaded at a time.
    /// </summary>
    /// <param name="pocketPath">The Pocket TTS model's folder (see <see cref="PocketVoice"/>).</param>
    /// <param name="kokoroPath">The Kokoro model's folder.</param>
    public class SwitchableVoice(string pocketPath, string kokoroPath) : IVoice
    {
        private const string Help = "See \"Playing by voice\" in https://github.com/mikeoliphant/ZorkML.";

        private readonly Lock loadLock = new();

        // held while speaking, so that a voice isn't gone in the middle of a sentence
        private readonly Lock voiceLock = new();

        private volatile IVoice? voice;
        private (VoiceModel Model, bool IsOnGraphicsCard)? loaded;

        /// <summary>Whether there's a voice to speak with.</summary>
        public bool IsLoaded => voice != null;

        public int SampleRate => voice?.SampleRate ?? 24000;

        public IReadOnlyList<string> Narrators => voice?.Narrators ?? [];

        /// <summary>Who a model can speak as, whether it's loaded or not. None if it isn't on this PC.</summary>
        public IReadOnlyList<string> NarratorsOf(VoiceModel model) => model switch
        {
            VoiceModel.Kokoro => SpeechModel.Find(kokoroPath) != null ? KokoroVoice.AllNarrators : [],
            _ => SpeechModel.Find(pocketPath) != null ? PocketVoice.FindNarrators(pocketPath) : [],
        };

        /// <summary>Whether the voice loaded is the one these settings ask for.</summary>
        public bool IsFor(VoiceSettings settings)
        {
            lock (loadLock)
            {
                return loaded == KeyOf(settings);
            }
        }

        /// <summary>
        /// Changes to the model that the settings ask for, if it's another one, from the next sentence on. If that fails, the
        /// one before stays.
        /// </summary>
        /// <param name="onChanged">Called when the next sentence is the new one's. The old one may still be speaking.</param>
        public void Load(VoiceSettings settings, Action? onChanged = null)
        {
            lock (loadLock)
            {
                (VoiceModel Model, bool IsOnGraphicsCard) wanted = KeyOf(settings);

                if (loaded == wanted)
                {
                    return;
                }

                IVoice next = Load(wanted.Model, wanted.IsOnGraphicsCard);

                IVoice? last = voice;

                voice = next;
                loaded = wanted;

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

        private static (VoiceModel Model, bool IsOnGraphicsCard) KeyOf(VoiceSettings settings) =>
            (settings.Model, settings.IsOnGraphicsCard);

        private IVoice Load(VoiceModel model, bool isOnGraphicsCard)
        {
            string path = model == VoiceModel.Kokoro ? kokoroPath : pocketPath;

            if (SpeechModel.Find(path) == null)
            {
                string name = VoiceProtocol.Models.First(item => item.Model == model).Name;

                throw new FileNotFoundException($"There's no {name} model (.gguf) in {path}. {Help}");
            }

            return model == VoiceModel.Kokoro ? new KokoroVoice(path, isOnGraphicsCard) : new PocketVoice(path, isOnGraphicsCard);
        }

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
