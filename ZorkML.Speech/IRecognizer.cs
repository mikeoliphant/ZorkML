namespace ZorkML.Speech
{
    /// <summary>Turns speech into text. One utterance at a time: whoever has more waits.</summary>
    public interface IRecognizer : IDisposable
    {
        /// <param name="speech">What was said, mono, at <see cref="SpeechAudio.SampleRate"/>.</param>
        /// <param name="hints">What the game knows. How to use it, if at all, is up to the recognizer.</param>
        /// <returns>What was heard. If it wasn't speech, it's empty, or says so in brackets.</returns>
        Task<string> RecognizeAsync(float[] speech, RecognizerHints hints);

        /// <summary>
        /// Whether it knows a word well, and is likely to get it right. The game is quicker to correct what may be one of the
        /// others, such as names that it made up. A recognizer that can't tell says yes.
        /// </summary>
        bool IsUsualWord(string word) => true;
    }
}
