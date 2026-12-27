namespace ZorkML.Voice
{
    /// <summary>Turns text into speech.</summary>
    public interface IVoice : IDisposable
    {
        int SampleRate { get; }

        /// <summary>Who it can speak as.</summary>
        IReadOnlyList<string> Narrators { get; }

        /// <summary>
        /// Speaks one sentence, handing over the audio in pieces as it's made. Returns when all of it has been handed over, or
        /// when it was told to stop. A second caller waits for the first.
        /// </summary>
        /// <param name="narrator">One of <see cref="Narrators"/>. For anything else, a default.</param>
        /// <param name="isWarmedUp">Whether to say something first that isn't handed over, for a better start.</param>
        /// <param name="onAudio">Takes mono samples from -1 to 1. False stops.</param>
        void Speak(string sentence, string narrator, bool isWarmedUp, Func<ReadOnlySpan<float>, bool> onAudio);
    }
}
