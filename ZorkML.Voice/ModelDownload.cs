using System.IO.Compression;
using System.Security.Cryptography;

namespace ZorkML.Voice
{
    /// <summary>
    /// Downloads a speech model, with some recordings for Pocket TTS to speak like. Files that are there already are kept, and
    /// one only gets its name when all of it has arrived as it should be.
    /// </summary>
    public class ModelDownload
    {
        // fixed versions, which the checksums are of
        private const string ModelsUrl =
            "https://huggingface.co/audio-cpp/audio.cpp-gguf/resolve/b0cc520b36ebcf0434a97184224a670677379895/";

        private const string VoicesUrl =
            "https://huggingface.co/kyutai/tts-voices/resolve/323332d33f997de8394f24a193e1a76df720e01a/voice-zero/";

        private const string WhisperUrl =
            "https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/";

        /// <summary>What's added to a name until all of it is there.</summary>
        public const string PartExtension = ".part";

        private const int BufferSize = 1 << 17;

        // without anything arriving
        private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(60);

        private static readonly RemoteFile Kokoro = new(ModelsUrl + "Kokoro-82M-GGUF/kokoro-82m-bf16.gguf", "kokoro-82m-bf16.gguf",
            211956384, "0d2c2afac39b0ff01fb20b5633a6a5543735e612942b3af571424502b9c2dfaa");

        private static readonly RemoteFile Pocket = new(ModelsUrl + "PocketTTS-GGUF/english/pocket-tts-english-bf16.gguf",
            "pocket-tts-english-bf16.gguf", 219107328, "24ab011c231ea33e7e8b88453c8faec02cdeb37c9b62dbb946ec5c806ec35902");

        private static readonly RemoteFile Whisper = new(WhisperUrl + "ggml-small.en.bin", "ggml-small.en.bin",
            487614201, "c6138d6d58ecc8322097e0f987c32f1be8bb0a18532a3f88f734d1bbf9c41e5d");

        // unpacked to a folder with the same name
        private static readonly RemoteFile Vosk = new("https://alphacephei.com/vosk/models/vosk-model-small-en-us-0.15.zip",
            "vosk-model-small-en-us-0.15.zip", 41205931, "30f26242c4eb449f948e42cb302dd7a686cb29a3423a8367f99ff41780942498");

        // readers of LibriVox's audiobooks
        private static readonly RemoteFile[] Narrators =
        [
            new(VoicesUrl + "bill_boerst.wav", "Bill Boerst.wav",
                955496, "be4815e4fb760ba1b78117545a260cce4a4c124c7657bc5c6127a0fef8ba661f"),
            new(VoicesUrl + "caro_davy.wav", "Caro Davy.wav",
                743528, "40c692c005a0268a7a5b6ebae348077d3dca6a86eb6b12bd36e343bbcd71b5f6"),
            new(VoicesUrl + "peter_yearsley.wav", "Peter Yearsley.wav",
                524448, "fbb3920fda7ae26a5a8b317ffcae1d55c0bd5d89d075205f5a52b1e924b83f51"),
            new(VoicesUrl + "stuart_bell.wav", "Stuart Bell.wav",
                745776, "00c7baeb2fb7a8c1c6198e045b5e853a7ccc04002a51a09b4be3dd7c96994f73"),
        ];

        private static readonly HttpClient Client = new() { Timeout = Timeout.InfiniteTimeSpan };

        private readonly List<(RemoteFile File, string Path)> files;
        private readonly CancellationTokenSource stopping = new();

        private long received;

        /// <summary>Prepares to download what's missing of a model.</summary>
        public ModelDownload(SpeechModelKind kind, SpeechModelStore store)
        {
            Kind = kind;

            files = [];

            if (store.Find(kind) == null)
            {
                RemoteFile file = kind switch
                {
                    SpeechModelKind.Kokoro => Kokoro,
                    SpeechModelKind.Whisper => Whisper,
                    SpeechModelKind.Vosk => Vosk,
                    _ => Pocket,
                };

                files.Add((file, Path.Combine(SpeechModelStore.FolderFor(kind), file.Name)));
            }

            if (kind == SpeechModelKind.PocketTts && PocketVoice.FindNarrators(store.FindNarratorsFolder()).Count == 0)
            {
                files.AddRange(Narrators.Select(file => (file, Path.Combine(store.FindNarratorsFolder(), file.Name))));
            }

            Size = files.Sum(item => item.File.Size);
        }

        private record RemoteFile(string Url, string Name, long Size, string Sha256);

        public SpeechModelKind Kind { get; }

        /// <summary>How much there is to download, in bytes.</summary>
        public long Size { get; }

        /// <summary>How much of it is there, from 0 to 1.</summary>
        public double Progress => Size == 0 ? 1 : (double)Interlocked.Read(ref received) / Size;

        /// <summary>Downloads it. Only once for each of these.</summary>
        /// <exception cref="OperationCanceledException">It was stopped.</exception>
        /// <exception cref="IOException">It failed, for the reason in the message.</exception>
        public async Task RunAsync()
        {
            foreach ((RemoteFile file, string path) in files)
            {
                try
                {
                    await DownloadAsync(file, path);
                }
                catch (OperationCanceledException) when (!stopping.IsCancellationRequested)
                {
                    throw new IOException("The server doesn't answer.");
                }
                catch (Exception ex) when (ex is HttpRequestException or UnauthorizedAccessException or InvalidDataException)
                {
                    throw new IOException(ex.Message, ex);
                }
            }
        }

        public void Stop() => stopping.Cancel();

        private async Task DownloadAsync(RemoteFile file, string path)
        {
            string partPath = path + PartExtension;

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            try
            {
                await ReceiveAsync(file, partPath);

                if (file == Vosk)
                {
                    Unpack(partPath, Path.ChangeExtension(path, null));
                }
                else
                {
                    File.Move(partPath, path, overwrite: true);
                }
            }
            finally
            {
                File.Delete(partPath);
            }
        }

        /// <summary>Unpacks a file with one folder in it, which has the name of the folder to make.</summary>
        private static void Unpack(string zipPath, string folder)
        {
            string partFolder = folder + PartExtension;

            // from a time when it was interrupted
            DeleteFolder(partFolder);

            try
            {
                ZipFile.ExtractToDirectory(zipPath, partFolder);

                // it wasn't a whole model, or it wouldn't be downloaded again
                DeleteFolder(folder);

                Directory.Move(Path.Combine(partFolder, Path.GetFileName(folder)), folder);
            }
            finally
            {
                DeleteFolder(partFolder);
            }
        }

        private static void DeleteFolder(string path)
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }

        private async Task ReceiveAsync(RemoteFile file, string path)
        {
            using CancellationTokenSource waiting = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);

            waiting.CancelAfter(MaxWait);

            using HttpResponseMessage response = await Client.GetAsync(file.Url, HttpCompletionOption.ResponseHeadersRead, waiting.Token);

            response.EnsureSuccessStatusCode();

            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using Stream source = await response.Content.ReadAsStreamAsync(waiting.Token);
            await using FileStream target = File.Create(path);

            byte[] buffer = new byte[BufferSize];
            long length = 0;
            int count;

            while ((count = await source.ReadAsync(buffer, waiting.Token)) > 0)
            {
                waiting.CancelAfter(MaxWait);

                length += count;

                // it can't be the right one any more
                if (length > file.Size)
                {
                    break;
                }

                hash.AppendData(buffer, 0, count);

                await target.WriteAsync(buffer.AsMemory(0, count), waiting.Token);

                Interlocked.Add(ref received, count);
            }

            if (length != file.Size || !Convert.ToHexStringLower(hash.GetHashAndReset()).Equals(file.Sha256))
            {
                throw new IOException($"{file.Name} didn't arrive as it should.");
            }
        }
    }
}
