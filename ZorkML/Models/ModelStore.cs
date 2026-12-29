using System.Text;
using ZorkML.Narration;

namespace ZorkML
{
    /// <summary>The models that the player can download, or have somewhere already.</summary>
    public enum ModelKind
    {
        /// <summary>Answers questions, and suggests commands.</summary>
        LanguageModel,

        /// <summary>Reads aloud.</summary>
        PocketTts,

        /// <summary>Reads aloud.</summary>
        Kokoro,

        /// <summary>Turns what the player says into text.</summary>
        Whisper,
    }

    /// <summary>
    /// Finds the models: where the player said they are, or else in the folder that downloads go to.
    /// </summary>
    public class ModelStore(AppSettings settings)
    {
        // Pocket TTS speaks as whoever there's a recording of, in this folder beside the model
        private const string NarratorsName = "narrators";

        // What a GGUF file says it has in it, near the start: the name, then a type, a length and the value. The second one is
        // only in models for audio.cpp, and a "clip" is what lets a language model see pictures.
        private const string ArchitectureKey = "general.architecture";
        private const string FamilyKey = "audiocpp.model_spec.family";
        private const int HeaderLength = 4096;

        // what a Whisper model starts with, and the fewest words that one has
        private const uint WhisperMagic = 0x67676d6c;
        private const int MinWhisperWords = 51864;

        // for one run only
        private readonly Dictionary<ModelKind, string> overrides = [];

        /// <summary>The folder that a model is downloaded to, in the user's documents.</summary>
        public static string FolderFor(ModelKind kind) => kind == ModelKind.LanguageModel
            ? Path.Combine(AppSettings.DocumentsFolder, "LanguageModels")
            : Path.Combine(AppSettings.DocumentsFolder, "SpeechModels", $"{kind}");

        /// <summary>What audio.cpp calls one of its models.</summary>
        public static string FamilyOf(ModelKind kind) => kind == ModelKind.Kokoro ? "kokoro_tts" : "pocket_tts";

        public static string NameOf(ModelKind kind) => kind switch
        {
            ModelKind.LanguageModel => "The language model",
            ModelKind.PocketTts => "Pocket TTS",
            _ => $"{kind}",
        };

        /// <summary>Whether a model is there, with what it needs.</summary>
        public bool IsReady(ModelKind kind) =>
            Find(kind) != null && (kind != ModelKind.PocketTts || FindRecordings(FindNarratorsFolder()).Any());

        /// <summary>A model's file; null if there's none.</summary>
        public string? Find(ModelKind kind) => FindIn(kind, PathSetFor(kind)) ?? FindIn(kind, FolderFor(kind));

        /// <summary>The folder with the recordings for Pocket TTS: beside the model, or else where they're downloaded to.</summary>
        public string FindNarratorsFolder()
        {
            string beside = Path.Combine(Path.GetDirectoryName(Find(ModelKind.PocketTts)) ?? "", NarratorsName);

            return Directory.Exists(beside) ? beside : DefaultNarratorsFolder;
        }

        public static string DefaultNarratorsFolder => Path.Combine(FolderFor(ModelKind.PocketTts), NarratorsName);

        /// <summary>What a voice of the PC's is loaded from; null if its model isn't there, or something it needs.</summary>
        public VoiceSource? FindVoice(VoiceModel model, bool isOnGraphicsCard = false)
        {
            ModelKind kind = VoiceModels.KindOf(model);

            if (!IsReady(kind) || Find(kind) is not string path)
            {
                return null;
            }

            return new VoiceSource(FamilyOf(kind), path, kind == ModelKind.PocketTts ? FindNarratorsFolder() : null, isOnGraphicsCard);
        }

        /// <summary>What the voice that the player wants is loaded from.</summary>
        /// <exception cref="FileNotFoundException">Its model isn't there.</exception>
        public VoiceSource GetVoice(VoiceSettings wanted) => FindVoice(wanted.Model, wanted.IsOnGraphicsCard) ??
            throw new FileNotFoundException($"There's no {NameOf(VoiceModels.KindOf(wanted.Model))} model to read with yet. " +
                "You can download it in ZorkML's settings.");

        /// <summary>The recordings of narrators in a folder.</summary>
        public static IEnumerable<string> FindRecordings(string folder) =>
            Directory.Exists(folder) ? Directory.GetFiles(folder).Where(path => !path.EndsWith(ModelDownload.PartExtension)) : [];

        /// <summary>
        /// Takes a model from somewhere else for this run, without a change to the settings. False if there's none there.
        /// </summary>
        /// <param name="path">Its file, or the folder with it. Null for no change.</param>
        public bool TryOverride(ModelKind kind, string? path)
        {
            if (path == null)
            {
                return true;
            }

            if (FindIn(kind, path) is not string found)
            {
                return false;
            }

            overrides[kind] = found;

            return true;
        }

        /// <summary>Where the player said a model is, or null.</summary>
        public string? PathSetFor(ModelKind kind) => overrides.GetValueOrDefault(kind) ?? kind switch
        {
            ModelKind.LanguageModel => settings.LanguageModelPath,
            ModelKind.Kokoro => settings.KokoroPath,
            ModelKind.Whisper => settings.WhisperPath,
            _ => settings.PocketTtsPath,
        };

        /// <summary>Changes where a model is: its file, or the folder with it. Null for where downloads go.</summary>
        public void SetPath(ModelKind kind, string? path)
        {
            overrides.Remove(kind);

            switch (kind)
            {
                case ModelKind.LanguageModel:
                    settings.LanguageModelPath = path;
                    break;

                case ModelKind.Kokoro:
                    settings.KokoroPath = path;
                    break;

                case ModelKind.Whisper:
                    settings.WhisperPath = path;
                    break;

                default:
                    settings.PocketTtsPath = path;
                    break;
            }
        }

        /// <summary>What's wrong with a file as a model, in a sentence, or null if it's one.</summary>
        public static string? FindProblem(ModelKind kind, string path)
        {
            if (!File.Exists(path))
            {
                return "There's no such file.";
            }

            try
            {
                if (kind == ModelKind.Whisper)
                {
                    return IsWhisper(path) ? null : "This isn't a Whisper model for whisper.cpp.";
                }

                string? family = ReadValue(path, FamilyKey);

                if (kind == ModelKind.LanguageModel)
                {
                    return family == null && ReadValue(path, ArchitectureKey) is not (null or "clip")
                        ? null
                        : "This isn't a language model in the GGUF format.";
                }

                return family == FamilyOf(kind) ? null : $"This isn't a {NameOf(kind)} model for audio.cpp.";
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

        /// <summary>One of the texts at the start of a GGUF file, or null if it isn't there.</summary>
        private static string? ReadValue(string path, string name)
        {
            byte[] header = new byte[HeaderLength];

            using FileStream file = File.OpenRead(path);

            int count = file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);

            // one character for each byte
            string text = Encoding.Latin1.GetString(header, 0, count);
            int key = text.StartsWith("GGUF") ? text.IndexOf(name) : -1;
            int lengthAt = key + name.Length + sizeof(int);

            if (key < 0 || lengthAt + sizeof(long) > count)
            {
                return null;
            }

            long length = BitConverter.ToInt64(header, lengthAt);
            int valueAt = lengthAt + sizeof(long);

            return length >= 0 && length <= count - valueAt ? text.Substring(valueAt, (int)length) : null;
        }

        private static string? FindIn(ModelKind kind, string? path)
        {
            if (File.Exists(path))
            {
                return path;
            }

            string pattern = kind == ModelKind.Whisper ? "ggml-*.bin" : "*.gguf";

            if (!Directory.Exists(path))
            {
                return null;
            }

            // a language model can have another one beside it, for pictures
            IEnumerable<string> files = Directory.GetFiles(path, pattern).Order()
                .Where(file => !Path.GetFileName(file).StartsWith("mmproj", StringComparison.OrdinalIgnoreCase));

            // the one that's downloaded comes first
            return files.OrderByDescending(file => ModelDownload.IsDefault(kind, Path.GetFileName(file))).FirstOrDefault();
        }
    }

    /// <summary>The models behind the voices, as the player sees them. Each system has its own.</summary>
    public static class VoiceModels
    {
        public static IReadOnlyList<(string Name, VoiceModel Model)> OnPC { get; } =
            [("Pocket TTS", VoiceModel.PocketTts), ("Kokoro", VoiceModel.Kokoro)];

        public static IReadOnlyList<(string Name, VoiceModel Model)> OnAndroid { get; } = [("Android", VoiceModel.Android)];

        /// <summary>The files that a model of the PC's needs.</summary>
        public static ModelKind KindOf(VoiceModel model) => model switch
        {
            VoiceModel.PocketTts => ModelKind.PocketTts,
            VoiceModel.Kokoro => ModelKind.Kokoro,
            _ => throw new ArgumentOutOfRangeException(nameof(model), model, "This model has no files."),
        };
    }
}
