using System.Diagnostics.CodeAnalysis;

namespace ZorkML.UI
{
    /// <summary>Something the player said, as recognized.</summary>
    /// <param name="WhileSpeaking">Whether it was said while the text was read aloud.</param>
    /// <param name="Learn">To be called when it turns out to be the player's, and not a noise. Can be called on any thread.</param>
    /// <param name="Seconds">How long it took to recognize; 0 if that isn't known.</param>
    public record HeardText(string Text, bool WhileSpeaking, Action Learn, float Seconds = 0);

    /// <summary>A sound that didn't become a <see cref="HeardText"/>.</summary>
    /// <param name="Description">What happened, to show to a developer.</param>
    /// <param name="IsMissed">Whether the player should know, as they may have said something.</param>
    public record UnheardSound(string Description, bool IsMissed);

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

        /// <summary>The usual words, once listening has started.</summary>
        Vocabulary? Vocabulary { get; }

        /// <summary>Text for the recognizer to go on from (see <see cref="GameWords.Prompt"/>). Called on any thread.</summary>
        Func<string> Prompt { get; set; }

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
