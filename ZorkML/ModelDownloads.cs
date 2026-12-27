using System.Collections.Concurrent;

namespace ZorkML
{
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
