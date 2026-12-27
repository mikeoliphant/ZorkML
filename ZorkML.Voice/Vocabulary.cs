namespace ZorkML.Voice
{
    /// <summary>
    /// The usual English words, from the Vosk model that listens for "stop": what isn't one of them is a name that a game made
    /// up. Without a model, every word is usual.
    /// </summary>
    public class Vocabulary : IDisposable
    {
        private volatile Vosk.Model? model;

        /// <summary>Takes the words from a model, if there are none yet.</summary>
        /// <param name="modelPath">The model's folder; null if there's none.</param>
        public void Load(string? modelPath)
        {
            if (modelPath != null && model == null)
            {
                model = new Vosk.Model(modelPath);
            }
        }

        public bool Contains(string word) => model is not Vosk.Model words || words.FindWord(word) >= 0;

        public void Dispose() => model?.Dispose();
    }
}
