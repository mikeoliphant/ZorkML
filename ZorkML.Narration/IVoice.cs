namespace ZorkML.Narration
{
    /// <summary>Turns text into speech.</summary>
    public interface IVoice : IDisposable
    {
        int SampleRate { get; }

        /// <summary>Who it can speak as. If finding out takes a while, it's empty until then: this doesn't wait.</summary>
        IReadOnlyList<string> Narrators { get; }

        /// <summary>
        /// Speaks one sentence, handing over the audio in pieces as it's made. Returns when all of it has been handed over, or
        /// when it was told to stop. A second caller waits for the first.
        /// </summary>
        /// <param name="narrator">One of <see cref="Narrators"/>. For anything else, a default.</param>
        /// <param name="onAudio">Takes mono samples from -1 to 1. False stops.</param>
        void Speak(string sentence, string narrator, Func<ReadOnlySpan<float>, bool> onAudio);
    }
}
