using System.Diagnostics.CodeAnalysis;
using ZorkML.Recognition;

namespace ZorkML.UI
{

    /// <summary>
    /// Reads the text of a game that's played here aloud, and turns what the player says into text. Each can be on without the other,
    /// and goes off by itself if something is missing for it. Nothing here waits: the screen asks each frame what's new.
    /// </summary>
    public interface IGameVoice
    {
        bool IsReading { get; }

        bool IsListening { get; }

        /// <summary>Whether it can listen at all.</summary>
        bool CanListen => true;

        /// <summary>True while the player is saying something, and until it's known what.</summary>
        bool IsHearing { get; }

        /// <summary>True while what the player said is being recognized. Part of <see cref="IsHearing"/>.</summary>
        bool IsRecognizing => false;

        /// <summary>Whether the recognizer knows a word well, and is likely to get it right. Null until listening has started.</summary>
        Func<string, bool>? IsUsualWord { get; }

        /// <summary>Whether the recognizer uses the words for what's in the room and carried.</summary>
        bool UsesCurrentWords => false;

        /// <summary>What the recognizer should know of the game. Called on any thread.</summary>
        Func<RecognizerHints> Hints { get; set; }

        void SetReading(bool isOn);

        void SetListening(bool isOn);

        /// <summary>Reads something, after what's being read already.</summary>
        void Read(string text);

        /// <summary>Stops reading, also what's still waiting. Can be called on any thread.</summary>
        void StopReading();

        /// <summary>Says that the player is typing: the microphone hears that, and it's not speech.</summary>
        void NoteTyping();

        bool TryTakeHeard([NotNullWhen(true)] out HeardText? heard);

        /// <summary>A sound that nothing comes of.</summary>
        bool TryTakeUnheard([NotNullWhen(true)] out UnheardSound? sound)
        {
            sound = null;

            return false;
        }

        /// <summary>Something to tell the player, such as what's missing.</summary>
        bool TryTakeMessage([NotNullWhen(true)] out string? message);
    }
}
