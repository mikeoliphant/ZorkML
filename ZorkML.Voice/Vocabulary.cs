using System.Speech.Recognition;

namespace ZorkML.Voice
{
    /// <summary>
    /// The usual English words, from the Vosk model that listens for "stop": what isn't one of them is a name that a game made
    /// up. Without a model, every word is usual.
    /// </summary>
    public class Vocabulary : IDisposable
    {
        private readonly Vosk.Model? model = StopListener.IsAvailable
            ? new Vosk.Model(SpeechRecognitionEngine.InstalledRecognizers()[0].AdditionalInfo["ModelPath"])
            : null;

        public bool Contains(string word) => model == null || model.FindWord(word) >= 0;

        public void Dispose() => model?.Dispose();
    }
}
