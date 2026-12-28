namespace ZorkML.Recognition
{
    /// <summary>Something that was said, as recognized.</summary>
    /// <param name="WhileSpeaking">Whether it was said while the app itself was speaking.</param>
    /// <param name="Learn">To be called when it turns out to be meant for the app, and not a noise. Can be called on any thread.</param>
    /// <param name="Details">How it was recognized, to show to a developer.</param>
    public record HeardText(string Text, bool WhileSpeaking, Action Learn, string Details = "");

    /// <summary>A sound that didn't become a <see cref="HeardText"/>.</summary>
    /// <param name="Description">What happened, to show to a developer.</param>
    /// <param name="IsMissed">Whether the user should know, as they may have said something.</param>
    public record UnheardSound(string Description, bool IsMissed);
}
