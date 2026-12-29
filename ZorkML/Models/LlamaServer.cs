using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace ZorkML
{
    /// <summary>The language model can't be used, for the reason in the message, which is for the player.</summary>
    public class LanguageModelException(string message, Exception? innerException = null) : Exception(message, innerException);

    /// <summary>
    /// Runs the language model, with llama.cpp's server as a process of its own. It's started when it's needed, and again if
    /// it's gone, or if the model is another one by then. Disposing this stops it, which frees the graphics card's memory.
    /// </summary>
    /// <remarks>
    /// Only this program can use it: it listens on this PC only, on a port that's free, and wants a key that's new each time.
    /// Otherwise, any web page in the player's browser could.
    /// </remarks>
    /// <param name="findModel">Finds the model's file; null if there's none.</param>
    public class LlamaServer(Func<string?> findModel) : IDisposable
    {
        /// <summary>The model's context window in tokens.</summary>
        public const int ContextSize = 32768;

        // for what it has read before, in the PC's own memory, in MB: going back to an earlier prompt is quick then
        private const int CacheSize = 4096;

        // of what it writes, to find out why it failed
        private const int MaxLines = 200;

        private static readonly TimeSpan CheckInterval = TimeSpan.FromMilliseconds(100);

        // from a slow disk
        private static readonly TimeSpan MaxLoadTime = TimeSpan.FromMinutes(5);

        // held while it's started, until it's ready
        private readonly SemaphoreSlim starting = new(1);

        private readonly Queue<string> lines = new();

        private Process? process;
        private Connection? connection;
        private volatile bool isReady;
        private volatile bool isDisposed;

        /// <summary>How to reach it.</summary>
        public record Connection(string ModelPath, Uri Address, string Key)
        {
            /// <summary>Lets a request in.</summary>
            public void Authorize(HttpRequestMessage request) =>
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Key);
        }

        /// <summary>The name of the model's file, without the extension; null if there's no model.</summary>
        public string? ModelName => Path.GetFileNameWithoutExtension(findModel());

        /// <summary>Whether there's a model, loaded or not.</summary>
        public bool HasModel => findModel() != null;

        /// <summary>Whether there's a model that has to be loaded before it can answer.</summary>
        public bool MustLoad => findModel() is string path && !(isReady && IsRunning(path));

        // in a folder of its own: audio.cpp has libraries with the same names
        private static string ProgramPath =>
            Path.Combine(AppContext.BaseDirectory, "llama", OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server");

        /// <summary>Loads the model, if there's one, so that the first question doesn't have to wait for it.</summary>
        public async Task PreloadAsync()
        {
            try
            {
                await EnsureReadyAsync();
            }
            catch (Exception)
            {
                // the first question will show it
            }
        }

        /// <summary>Starts it if needed, and waits until the model is loaded.</summary>
        /// <exception cref="LanguageModelException">There's no model, or it can't be loaded.</exception>
        public async Task<Connection> EnsureReadyAsync(CancellationToken cancellationToken = default)
        {
            await starting.WaitAsync(cancellationToken);

            try
            {
                ObjectDisposedException.ThrowIf(isDisposed, this);

                if (findModel() is not string path)
                {
                    throw new LanguageModelException("There's no language model yet. You can download one in ZorkML's settings.");
                }

                if (!IsRunning(path))
                {
                    Stop();

                    Start(path);
                }

                // also if someone else gave up waiting for it
                if (!isReady)
                {
                    await WaitUntilReadyAsync(cancellationToken);

                    isReady = true;
                }

                return connection!;
            }
            finally
            {
                starting.Release();
            }
        }

        private bool IsRunning(string path)
        {
            Process? running = process;

            try
            {
                return running is { HasExited: false } && connection?.ModelPath == path;
            }
            catch (InvalidOperationException)
            {
                // stopped just now
                return false;
            }
        }

        private void Start(string path)
        {
            if (!File.Exists(ProgramPath))
            {
                throw new LanguageModelException("llama.cpp's server, which runs the language model, isn't there. " +
                    "ZorkML's README says how to get it.");
            }

            MakeExecutable();

            int port = FindPort();
            string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

            ProcessStartInfo startInfo = new(ProgramPath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            };

            // how much of it goes on the graphics card is up to the server, which looks at what fits
            string[] arguments =
            [
                "--model", path,
                "--host", $"{IPAddress.Loopback}",
                "--port", $"{port}",
                "--ctx-size", $"{ContextSize}",
                "--cache-ram", $"{CacheSize}",

                // one question at a time
                "--parallel", "1",

                // no thinking before each answer: it adds seconds on models that think, such as Qwen3.5
                "--reasoning", "off",

                "--no-mmproj",
                "--no-ui",
                "--no-slots",
            ];

            foreach (string argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            // not an argument, which other programs can see
            startInfo.Environment["LLAMA_API_KEY"] = key;

            lock (lines)
            {
                lines.Clear();
            }

            Process started = new() { StartInfo = startInfo };

            started.OutputDataReceived += (_, e) => Keep(e.Data);
            started.ErrorDataReceived += (_, e) => Keep(e.Data);

            try
            {
                started.Start();

                process = started;

                ProcessGroup.Add(started);
            }
            catch (Win32Exception ex)
            {
                Stop();

                throw new LanguageModelException($"llama.cpp's server can't be started: {ex.Message}", ex);
            }

            started.BeginOutputReadLine();
            started.BeginErrorReadLine();

            connection = new Connection(path, new Uri($"http://{IPAddress.Loopback}:{port}"), key);
        }

        /// <summary>On Linux and Macs, a program has to be marked as one, which a package made on Windows can't do.</summary>
        private static void MakeExecutable()
        {
            if (OperatingSystem.IsWindows())
            {
                return;
            }

            try
            {
                File.SetUnixFileMode(ProgramPath, File.GetUnixFileMode(ProgramPath) | UnixFileMode.UserExecute);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // it's someone else's, who has probably seen to it
            }
        }

        private async Task WaitUntilReadyAsync(CancellationToken cancellationToken)
        {
            using HttpClient client = new() { BaseAddress = connection!.Address, Timeout = TimeSpan.FromSeconds(3) };

            Stopwatch time = Stopwatch.StartNew();

            while (true)
            {
                ObjectDisposedException.ThrowIf(isDisposed, this);

                if (process!.HasExited)
                {
                    throw new LanguageModelException($"The language model can't be loaded. {FindError()}".Trim());
                }

                if (await IsHealthyAsync(client, cancellationToken))
                {
                    return;
                }

                if (time.Elapsed > MaxLoadTime)
                {
                    Stop();

                    throw new LanguageModelException("The language model took too long to load.");
                }

                await Task.Delay(CheckInterval, cancellationToken);
            }
        }

        /// <summary>Whether it answers, and has the model loaded.</summary>
        private static async Task<bool> IsHealthyAsync(HttpClient client, CancellationToken cancellationToken)
        {
            try
            {
                using HttpResponseMessage response = await client.GetAsync("/health", cancellationToken);

                return response.IsSuccessStatusCode;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                return false;
            }
        }

        // someone else could take it before the server does, but it would have to be in that moment
        private static int FindPort()
        {
            using TcpListener listener = new(IPAddress.Loopback, 0);

            listener.Start();

            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        private void Keep(string? line)
        {
            if (line == null)
            {
                return;
            }

            lock (lines)
            {
                lines.Enqueue(line);

                if (lines.Count > MaxLines)
                {
                    lines.Dequeue();
                }
            }
        }

        /// <summary>The first thing that it said went wrong, if any.</summary>
        private string FindError()
        {
            lock (lines)
            {
                string error = lines.FirstOrDefault(line => line.Contains("error", StringComparison.OrdinalIgnoreCase)) ?? "";

                // without the time and the level
                return Regex.Replace(error, @"^[\d.]+ [A-Z] ", "");
            }
        }

        private void Stop()
        {
            isReady = false;
            connection = null;

            Process? running = process;

            process = null;

            if (running == null)
            {
                return;
            }

            try
            {
                running.Kill(entireProcessTree: true);

                // the next one needs the graphics card's memory
                running.WaitForExit(TimeSpan.FromSeconds(5));
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
            {
                // it's gone already, or never started
            }

            running.Dispose();
        }

        public void Dispose()
        {
            isDisposed = true;

            Stop();
        }
    }
}
