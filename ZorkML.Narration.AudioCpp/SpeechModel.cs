using AudioCpp;

namespace ZorkML.Narration.AudioCpp
{
    /// <summary>A speech model that audio.cpp has loaded, on the CPU or the graphics card.</summary>
    public class SpeechModel : IDisposable
    {
        // what audio.cpp reaches the graphics card through
        private static readonly string GraphicsCard = OperatingSystem.IsMacOS() ? "metal" : "vulkan";

        private readonly AudioCppRegistry registry;
        private readonly AudioCppModel model;

        /// <param name="file">The model, a .gguf file.</param>
        /// <param name="family">What audio.cpp calls this kind of model.</param>
        /// <param name="mode">"offline", or "streaming" to get the sound in pieces as it's made.</param>
        /// <param name="isOnGraphicsCard">Whether it runs on the graphics card, and not on the CPU.</param>
        /// <param name="threads">How many of the processor's threads to use.</param>
        /// <exception cref="IOException">audio.cpp isn't there.</exception>
        /// <exception cref="AudioCppException">It can't be run, such as when there's no graphics card that can.</exception>
        public SpeechModel(string file, string family, string mode, bool isOnGraphicsCard, int threads,
            IEnumerable<KeyValuePair<string, string>>? options = null)
        {
            try
            {
                registry = AudioCppRegistry.Create();
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                // Without audiocpp.dll, Windows finds the C# library AudioCpp.dll instead, which has none of its functions
                throw new FileNotFoundException("The voice needs audio.cpp, which this app was built without.", ex);
            }

            BackendConfig backend = new(isOnGraphicsCard ? GraphicsCard : "cpu", 0, threads);

            model = registry.Load(file, family);
            Session = model.CreateSession("tts", mode, backend, options);
        }

        public AudioCppSession Session { get; }

        public void Dispose()
        {
            Session.Dispose();
            model.Dispose();
            registry.Dispose();
        }
    }
}
