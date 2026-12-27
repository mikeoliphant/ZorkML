namespace ZorkML.Voice
{
    /// <summary>Where the speech models are, unless the player says otherwise.</summary>
    public static class VoiceModels
    {
        private const string WhisperModel = "ggml-small.en.bin";

        public static string DefaultWhisperPath => Path.Combine(LocalFolder, "whisper", WhisperModel);

        /// <summary>The Pocket TTS model's folder (see <see cref="PocketVoice"/>).</summary>
        public static string DefaultPocketPath => Path.Combine(LocalFolder, "pocket-tts");

        /// <summary>The Kokoro model's folder (see <see cref="KokoroVoice"/>).</summary>
        public static string DefaultKokoroPath => Path.Combine(LocalFolder, "kokoro");

        /// <summary>What to do about a Whisper model that isn't there.</summary>
        public static string WhisperHelp(string path) =>
            $"There's no Whisper model at {path}. Download {WhisperModel} from https://huggingface.co/ggerganov/whisper.cpp, " +
            "and put it there.";

        private static string LocalFolder => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    }
}
