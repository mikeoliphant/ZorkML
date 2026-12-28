namespace ZorkML.Remote
{
    /// <summary>The device's own voice.</summary>
    public interface IPhoneVoice : IDisposable
    {
        /// <summary>Raised when a text has been read, was stopped, or couldn't be read. On any thread.</summary>
        event Action<int>? Ended;

        event Action<string>? Failed;

        bool IsSpeaking { get; }

        void Say(int number, string text);

        void StopSpeaking();
    }

    /// <summary>Plays the PC's voice, which arrives in pieces. Each text that's read has a number.</summary>
    public interface IStreamedVoice
    {
        /// <summary>Raised when a text has been played, was stopped, or couldn't be played. On any thread.</summary>
        event Action<int>? Ended;

        event Action<string>? Failed;

        bool IsSpeaking { get; }

        /// <summary>For a new connection, whose numbers start again.</summary>
        void Reset();

        /// <summary>Plays 16-bit mono samples, after the ones before.</summary>
        void Add(int number, int sampleRate, byte[] samples);

        /// <summary>Marks a place between the samples of a text.</summary>
        void MarkPlace(int number, int place);

        /// <summary>Drops the samples that are waiting, from the first place among them.</summary>
        /// <returns>The place, or -1 if there's none.</returns>
        int DropFromNextPlace(int number);

        /// <summary>That was all of a text: it ends when it has been played.</summary>
        void Complete(int number);

        void StopSpeaking();
    }
}
