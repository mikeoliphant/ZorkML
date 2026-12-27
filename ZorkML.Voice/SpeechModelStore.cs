using System.Text;

namespace ZorkML.Voice
{
    /// <summary>
    /// Finds the speech models: where the player said they are, or else in the folder that downloads go to.
    /// </summary>
    public class SpeechModelStore(AppSettings settings)
    {
        // Pocket TTS speaks as whoever there's a recording of, in this folder beside the model
        private const string NarratorsName = "narrators";

        // what a model for audio.cpp says it is, near the start of the file: the name, then a type, a length and the value
        private const string FamilyKey = "audiocpp.model_spec.family";
        private const int HeaderLength = 4096;

        // what a Whisper model starts with, and the fewest words that one has
        private const uint WhisperMagic = 0x67676d6c;
        private const int MinWhisperWords = 51864;

        /// <summary>Where downloaded models go: a folder in the user's documents.</summary>
        public static string DefaultFolder => Path.Combine(AppSettings.DocumentsFolder, "SpeechModels");

        /// <summary>The folder that a model is downloaded to.</summary>
        public static string FolderFor(SpeechModelKind kind) => Path.Combine(DefaultFolder, $"{kind}");

        /// <summary>What audio.cpp calls a kind of model.</summary>
        public static string FamilyOf(VoiceModel model) => model == VoiceModel.Kokoro ? "kokoro_tts" : "pocket_tts";

        public static SpeechModelKind KindOf(VoiceModel model) =>
            model == VoiceModel.Kokoro ? SpeechModelKind.Kokoro : SpeechModelKind.PocketTts;

        public static string NameOf(SpeechModelKind kind) => kind == SpeechModelKind.PocketTts ? "Pocket TTS" : $"{kind}";

        /// <summary>Whether a model is there, with what it needs.</summary>
        public bool IsReady(SpeechModelKind kind) =>
            Find(kind) != null && (kind != SpeechModelKind.PocketTts || PocketVoice.FindNarrators(FindNarratorsFolder()).Count > 0);

        /// <summary>A model's file, or folder for Vosk; null if there's none.</summary>
        public string? Find(SpeechModelKind kind) => FindIn(kind, PathSetFor(kind)) ?? FindIn(kind, FolderFor(kind));

        /// <summary>The folder with the recordings for Pocket TTS: beside the model, or else where they're downloaded to.</summary>
        public string FindNarratorsFolder()
        {
            string beside = Path.Combine(Path.GetDirectoryName(Find(SpeechModelKind.PocketTts)) ?? "", NarratorsName);

            return Directory.Exists(beside) ? beside : DefaultNarratorsFolder;
        }

        public static string DefaultNarratorsFolder => Path.Combine(FolderFor(SpeechModelKind.PocketTts), NarratorsName);

        /// <summary>Where the player said a model is, or null.</summary>
        public string? PathSetFor(SpeechModelKind kind) => kind switch
        {
            SpeechModelKind.Kokoro => settings.KokoroPath,
            SpeechModelKind.Whisper => settings.WhisperPath,
            SpeechModelKind.Vosk => settings.VoskPath,
            _ => settings.PocketTtsPath,
        };

        /// <summary>Changes where a model is: its file, or the folder with it. Null for where downloads go.</summary>
        public void SetPath(SpeechModelKind kind, string? path)
        {
            switch (kind)
            {
                case SpeechModelKind.Kokoro:
                    settings.KokoroPath = path;
                    break;

                case SpeechModelKind.Whisper:
                    settings.WhisperPath = path;
                    break;

                case SpeechModelKind.Vosk:
                    settings.VoskPath = path;
                    break;

                default:
                    settings.PocketTtsPath = path;
                    break;
            }
        }

        /// <summary>What's wrong with a file as a model (a folder for Vosk), in a sentence, or null if it's one.</summary>
        public static string? FindProblem(SpeechModelKind kind, string path)
        {
            if (kind == SpeechModelKind.Vosk)
            {
                return !Directory.Exists(path) ? "There's no such folder."
                     : FindIn(kind, path) == null ? "There's no Vosk model in this folder."
                     : null;
            }

            if (!File.Exists(path))
            {
                return "There's no such file.";
            }

            try
            {
                if (kind == SpeechModelKind.Whisper)
                {
                    return IsWhisper(path) ? null : "This isn't a Whisper model for whisper.cpp.";
                }

                VoiceModel model = kind == SpeechModelKind.Kokoro ? VoiceModel.Kokoro : VoiceModel.PocketTts;

                return ReadFamily(path) == FamilyOf(model) ? null : $"This isn't a {NameOf(kind)} model for audio.cpp.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return $"The file can't be read: {ex.Message}";
            }
        }

        private static bool IsWhisper(string path)
        {
            byte[] header = new byte[sizeof(uint) + sizeof(int)];

            using FileStream file = File.OpenRead(path);

            int count = file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);

            return count == header.Length && BitConverter.ToUInt32(header, 0) == WhisperMagic &&
                   BitConverter.ToInt32(header, sizeof(uint)) >= MinWhisperWords;
        }

        private static string? ReadFamily(string path)
        {
            byte[] header = new byte[HeaderLength];

            using FileStream file = File.OpenRead(path);

            int count = file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);

            // one character for each byte
            string text = Encoding.Latin1.GetString(header, 0, count);
            int key = text.StartsWith("GGUF") ? text.IndexOf(FamilyKey) : -1;
            int lengthAt = key + FamilyKey.Length + sizeof(int);

            if (key < 0 || lengthAt + sizeof(long) > count)
            {
                return null;
            }

            long length = BitConverter.ToInt64(header, lengthAt);
            int valueAt = lengthAt + sizeof(long);

            return length >= 0 && length <= count - valueAt ? text.Substring(valueAt, (int)length) : null;
        }

        private static string? FindIn(SpeechModelKind kind, string? path)
        {
            if (kind == SpeechModelKind.Vosk)
            {
                return FindVosk(path);
            }

            if (File.Exists(path))
            {
                return path;
            }

            string pattern = kind == SpeechModelKind.Whisper ? "ggml-*.bin" : "*.gguf";

            return Directory.Exists(path) ? Directory.GetFiles(path, pattern).Order().FirstOrDefault() : null;
        }

        /// <summary>A folder that is a Vosk model, or has one in it.</summary>
        private static string? FindVosk(string? path)
        {
            if (!Directory.Exists(path))
            {
                return null;
            }

            // one that's still being unpacked has another extension
            return Directory.GetDirectories(path).Order().Where(folder => !folder.EndsWith(ModelDownload.PartExtension))
                .Prepend(path)
                .FirstOrDefault(folder => File.Exists(Path.Combine(folder, "am", "final.mdl")));
        }
    }
}
