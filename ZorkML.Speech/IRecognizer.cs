namespace ZorkML.Speech
{
    /// <summary>Turns speech into text. One utterance at a time: whoever has more waits.</summary>
    public interface IRecognizer : IDisposable
    {
        /// <param name="speech">What was said, mono, at <see cref="SpeechAudio.SampleRate"/>.</param>
        /// <param name="prompt">Text to go on from, for its style and its words. Not every recognizer can use it.</param>
        /// <returns>What was heard. If it wasn't speech, it's empty, or says so in brackets.</returns>
        Task<string> RecognizeAsync(float[] speech, string prompt);
    }
}
