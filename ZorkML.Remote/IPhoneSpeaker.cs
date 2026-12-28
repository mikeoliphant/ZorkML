using ZorkML.Narration;

namespace ZorkML.Remote
{
    /// <summary>What a phone plays speech on, wherever that was made: on the phone, or on the PC.</summary>
    public interface IPhoneSpeaker : ISpeaker
    {
        /// <summary>Raised when the sound can't be played. On any thread.</summary>
        event Action<string>? Failed;

        bool IsSpeaking { get; }

        /// <summary>For a new connection, whose numbers start again.</summary>
        void Reset();
    }
}
