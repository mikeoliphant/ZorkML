namespace ZorkML.Narration
{
    /// <summary>What speech is played on: the phone, or this PC. Each text that's said has a number, counting up.</summary>
    public interface ISpeaker
    {
        /// <summary>Raised when a text has been played, was stopped, or couldn't be played. On any thread.</summary>
        event Action<int>? Ended;


        /// <summary>Plays some of a text, after what came before. It can wait until there's room for it.</summary>
        /// <param name="samples">Mono, from -1 to 1.</param>
        void Play(int number, int sampleRate, ReadOnlySpan<float> samples);

        /// <summary>Marks where a text has got to, between two calls of <see cref="Play"/>.</summary>
        /// <param name="place">Counts up from 0. It's used again after it was dropped.</param>
        void MarkPlace(int number, int place);

        /// <summary>Drops what hasn't been played yet of a text, from the first place that hasn't been reached.</summary>
        /// <returns>That place, or -1 if there's none and nothing was dropped.</returns>
        int DropFromNextPlace(int number);

        /// <summary>That was all of a text: it ends when it has been played.</summary>
        void Complete(int number);

        /// <summary>Ends what's being said at once.</summary>
        void StopSpeaking();
    }

    /// <summary>A speaker on another device, which has a speech model of its own.</summary>
    public interface IRemoteSpeaker : ISpeaker
    {
        /// <summary>Has the device say a text with its own model. It's in the form that <see cref="SpeechText"/> makes.</summary>
        void Say(int number, string text);
    }
}
