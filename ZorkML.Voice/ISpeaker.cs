namespace ZorkML.Voice
{
    /// <summary>What speech is played on: the phone, or this PC. Each text that's said has a number, counting up.</summary>
    public interface ISpeaker
    {
        /// <summary>Raised when a text has been played, was stopped, or couldn't be played. On any thread.</summary>
        event Action<int>? Ended;

        /// <summary>Says a text with the speaker's own voice, if it has one. A heading has an empty line after it.</summary>
        void Say(int number, string text);

        /// <summary>Plays some of a text, after what came before. It can wait until there's room for it.</summary>
        /// <param name="samples">Mono, from -1 to 1.</param>
        void Play(int number, int sampleRate, ReadOnlySpan<float> samples);

        /// <summary>That was all of a text: it ends when it has been played.</summary>
        void Complete(int number);

        /// <summary>Ends what's being said at once.</summary>
        void StopSpeaking();
    }
}
