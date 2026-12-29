using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace ZorkML
{
    /// <summary>
    /// Downloads a model, with some recordings for Pocket TTS to speak like. Files that are there already are kept, and
    /// one only gets its name when all of it has arrived as it should be.
    /// When the connection is lost, it goes on from there.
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

        // how often in a row to connect again without getting anything, and how much longer to wait each time
        private const int MaxRetries = 5;
        private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

        private static readonly RemoteFile LanguageModel = new(
            "https://huggingface.co/unsloth/Qwen3.5-9B-GGUF/resolve/3885219b6810b007914f3a7950a8d1b469d598a5/Qwen3.5-9B-Q4_K_M.gguf",
            "Qwen3.5-9B-Q4_K_M.gguf", 5680522464, "03b74727a860a56338e042c4420bb3f04b2fec5734175f4cb9fa853daf52b7e8");

        private static readonly RemoteFile Kokoro = new(ModelsUrl + "Kokoro-82M-GGUF/kokoro-82m-bf16.gguf", "kokoro-82m-bf16.gguf",
            211956384, "0d2c2afac39b0ff01fb20b5633a6a5543735e612942b3af571424502b9c2dfaa");

        private static readonly RemoteFile Pocket = new(ModelsUrl + "PocketTTS-GGUF/english/pocket-tts-english-bf16.gguf",
            "pocket-tts-english-bf16.gguf", 219107328, "24ab011c231ea33e7e8b88453c8faec02cdeb37c9b62dbb946ec5c806ec35902");

        private static readonly RemoteFile Whisper = new(WhisperUrl + "ggml-small.en.bin", "ggml-small.en.bin",
            487614201, "c6138d6d58ecc8322097e0f987c32f1be8bb0a18532a3f88f734d1bbf9c41e5d");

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
        public ModelDownload(ModelKind kind, ModelStore store)
        {
            Kind = kind;

            files = [];

            if (store.Find(kind) == null)
            {
                RemoteFile file = FileOf(kind);

                files.Add((file, Path.Combine(ModelStore.FolderFor(kind), file.Name)));
            }

            if (kind == ModelKind.PocketTts && !ModelStore.FindRecordings(store.FindNarratorsFolder()).Any())
            {
                files.AddRange(Narrators.Select(file => (file, Path.Combine(store.FindNarratorsFolder(), file.Name))));
            }

            Size = files.Sum(item => item.File.Size);
        }

        private record RemoteFile(string Url, string Name, long Size, string Sha256);

        public ModelKind Kind { get; }

        /// <summary>How much there is to download, in bytes.</summary>
        public long Size { get; }

        /// <summary>How much of it is there, from 0 to 1.</summary>
        public double Progress => Size == 0 ? 1 : (double)Interlocked.Read(ref received) / Size;

        /// <summary>Whether a file has the name of the one that's downloaded.</summary>
        public static bool IsDefault(ModelKind kind, string fileName) => fileName == FileOf(kind).Name;

        private static RemoteFile FileOf(ModelKind kind) => kind switch
        {
            ModelKind.LanguageModel => LanguageModel,
            ModelKind.Kokoro => Kokoro,
            ModelKind.Whisper => Whisper,
            _ => Pocket,
        };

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
                catch (Exception ex) when (ex is HttpRequestException or SocketException or UnauthorizedAccessException or InvalidDataException)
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

                File.Move(partPath, path, overwrite: true);
            }
            finally
            {
                File.Delete(partPath);
            }
        }

        private async Task ReceiveAsync(RemoteFile file, string path)
        {
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using FileStream target = File.Create(path);

            int retries = 0;

            while (target.Position < file.Size)
            {
                long before = target.Position;

                try
                {
                    await ReceiveRestAsync(file, target, hash);

                    // it ended too early, which is as good as a lost connection
                    if (target.Position == before)
                    {
                        throw new HttpRequestException("The server doesn't send all of it.");
                    }
                }
                catch (Exception ex) when (IsConnectionLost(ex) && !stopping.IsCancellationRequested)
                {
                    retries = target.Position > before ? 0 : retries + 1;

                    if (retries > MaxRetries)
                    {
                        throw;
                    }

                    await Task.Delay(RetryDelay * (retries + 1), stopping.Token);
                }
            }

            if (target.Position != file.Size || Convert.ToHexStringLower(hash.GetHashAndReset()) != file.Sha256)
            {
                throw new IOException($"{file.Name} didn't arrive as it should.");
            }
        }

        /// <summary>Receives what's still missing of a file.</summary>
        private async Task ReceiveRestAsync(RemoteFile file, FileStream target, IncrementalHash hash)
        {
            using CancellationTokenSource waiting = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);

            waiting.CancelAfter(MaxWait);

            using HttpRequestMessage request = new(HttpMethod.Get, file.Url);

            if (target.Position > 0)
            {
                request.Headers.Range = new RangeHeaderValue(target.Position, null);
            }

            using HttpResponseMessage response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, waiting.Token);

            response.EnsureSuccessStatusCode();

            if (target.Position > 0 && response.StatusCode != HttpStatusCode.PartialContent)
            {
                throw new IOException("The connection was lost, and the server can't go on from there.");
            }

            await using Stream source = await response.Content.ReadAsStreamAsync(waiting.Token);

            byte[] buffer = new byte[BufferSize];
            int count;

            // more than there should be can't be the right one any more
            while (target.Position <= file.Size && (count = await source.ReadAsync(buffer, waiting.Token)) > 0)
            {
                waiting.CancelAfter(MaxWait);

                hash.AppendData(buffer, 0, count);

                await target.WriteAsync(buffer.AsMemory(0, count), stopping.Token);

                Interlocked.Add(ref received, count);
            }
        }

        // not when the server says no, or the disk is full
        private static bool IsConnectionLost(Exception ex) =>
            ex is HttpRequestException { StatusCode: null } or HttpRequestException { StatusCode: >= HttpStatusCode.InternalServerError }
               or HttpIOException or OperationCanceledException or IOException { InnerException: SocketException };
    }

    /// <summary>The downloads of models that are going on, one for each model at most.</summary>
    public class ModelDownloads(ModelStore store) : IDisposable
    {
        private readonly ConcurrentDictionary<ModelKind, ModelDownload> downloads = new();
        private readonly ConcurrentDictionary<ModelKind, string> problems = new();

        /// <summary>Raised when a model has been downloaded, on another thread.</summary>
        public event Action<ModelKind>? Completed;

        /// <summary>The download of a model that's going on, or null.</summary>
        public ModelDownload? Of(ModelKind kind) => downloads.GetValueOrDefault(kind);

        /// <summary>Why the last download of a model failed, or null if it didn't.</summary>
        public string? ProblemOf(ModelKind kind) => problems.GetValueOrDefault(kind);

        /// <summary>Downloads what's missing of a model. Never fails: see <see cref="ProblemOf"/>.</summary>
        public async Task StartAsync(ModelKind kind)
        {
            ModelDownload download = new(kind, store);

            if (!downloads.TryAdd(kind, download))
            {
                return;
            }

            problems.TryRemove(kind, out _);

            try
            {
                await Task.Run(download.RunAsync);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException ex)
            {
                problems[kind] = ex.Message;

                return;
            }
            finally
            {
                downloads.TryRemove(kind, out _);
            }

            Completed?.Invoke(kind);
        }

        /// <summary>Stops them all.</summary>
        public void Dispose()
        {
            foreach (ModelDownload download in downloads.Values)
            {
                download.Stop();
            }
        }
    }
}
