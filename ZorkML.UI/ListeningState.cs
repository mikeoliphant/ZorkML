namespace ZorkML.UI
{
    /// <summary>What a game's screen tells about listening, where there's a place for it (<see cref="IPhonePlatform.ShowListening"/>).</summary>
    public enum ListeningState
    {
        /// <summary>The app doesn't listen.</summary>
        Off,

        /// <summary>The player can say something.</summary>
        Waiting,

        /// <summary>They are saying something.</summary>
        Hearing,

        /// <summary>What they said is being worked out.</summary>
        Recognizing,

        /// <summary>Nothing came of it. Shown for a moment.</summary>
        Missed,
    }
}
