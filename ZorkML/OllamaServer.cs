using System.Diagnostics;

namespace ZorkML
{
    /// <summary>
    /// Makes sure an Ollama server is answering, starting <c>ollama serve</c> if needed. Disposing it stops the
    /// server only if this started it, to free VRAM.
    /// </summary>
    public class OllamaServer : IDisposable
    {
        private readonly Process? process;

        private OllamaServer(Process? process)
        {
            this.process = process;
        }

        /// <summary>True if this started the server, rather than finding one already running.</summary>
        public bool StartedHere => process != null;

        public static async Task<OllamaServer> EnsureRunningAsync(Uri endpoint)
        {
            using HttpClient httpClient = new() { BaseAddress = endpoint, Timeout = TimeSpan.FromSeconds(3) };

            if (await IsReadyAsync(httpClient))
            {
                return new OllamaServer(null); // already running externally
            }

            ProcessStartInfo startInfo = new()
            {
                FileName = "ollama",
                Arguments = "serve",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            startInfo.Environment["OLLAMA_FLASH_ATTENTION"] = "1";
            startInfo.Environment["OLLAMA_KV_CACHE_TYPE"] = "q8_0";

            Process process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Could not start 'ollama serve'.");

            for (int i = 0; i < 40; i++)
            {
                if (process.HasExited)
                {
                    int exitCode = process.ExitCode;

                    process.Dispose();

                    // usually because another Ollama (such as the tray app) already has the port
                    if (await IsReadyAsync(httpClient))
                    {
                        return new OllamaServer(null);
                    }

                    throw new InvalidOperationException($"'ollama serve' exited with code {exitCode}.");
                }

                if (await IsReadyAsync(httpClient))
                {
                    return new OllamaServer(process);
                }

                await Task.Delay(250);
            }

            process.Kill(entireProcessTree: true);
            process.Dispose();

            throw new TimeoutException("Ollama did not start in time.");
        }

        public void Dispose()
        {
            if (process == null)
            {
                return;
            }

            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            process.Dispose();
        }

        private static async Task<bool> IsReadyAsync(HttpClient client)
        {
            try
            {
                using HttpResponseMessage res = await client.GetAsync("/");

                return res.IsSuccessStatusCode;
            }
            catch
            {
                return false;
            }
        }
    }
}
