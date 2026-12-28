namespace ZorkML.Recognition
{
    /// <summary>Turns speech into text. One utterance at a time: whoever has more waits.</summary>
    public interface IRecognizer : IDisposable
    {
        /// <param name="speech">What was said, mono, at <see cref="SpeechAudio.SampleRate"/>.</param>
        /// <param name="hints">What may be said. How to use it, if at all, is up to the recognizer.</param>
        /// <returns>What was heard. If it wasn't speech, it's empty, or says so in brackets.</returns>
        Task<string> RecognizeAsync(float[] speech, RecognizerHints hints);

        /// <summary>
        /// Whether it knows a word well, and is likely to get it right. Others, such as made-up names, may need to be corrected
        /// in what it heard. A recognizer that can't tell says yes.
        /// </summary>
        bool IsUsualWord(string word) => true;

        /// <summary>Whether it uses <see cref="RecognizerHints.Current"/>. If not, that can be left empty: finding those words can take
        /// some work.</summary>
        bool UsesCurrentWords => false;
    }
}
