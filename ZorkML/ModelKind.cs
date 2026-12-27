namespace ZorkML
{
    /// <summary>The models that the player can download, or have somewhere already.</summary>
    public enum ModelKind
    {
        /// <summary>Answers questions, and suggests commands.</summary>
        LanguageModel,

        /// <summary>Reads aloud.</summary>
        PocketTts,

        /// <summary>Reads aloud.</summary>
        Kokoro,

        /// <summary>Turns what the player says into text.</summary>
        Whisper,

        /// <summary>Listens for "stop", and knows the usual words. A folder, and not a file.</summary>
        Vosk,
    }
}
