namespace ZorkML.Voice
{
    /// <summary>The speech models that the player can download, or have somewhere already.</summary>
    public enum SpeechModelKind
    {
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
