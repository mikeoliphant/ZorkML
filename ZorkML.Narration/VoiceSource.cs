namespace ZorkML.Narration
{
    /// <summary>What a voice is loaded from.</summary>
    /// <param name="Model">The kind of speech model, as what runs it calls it.</param>
    /// <param name="File">The model's file.</param>
    /// <param name="RecordingsFolder">For a model that speaks with the voice of a recording: the folder with those, each named after
    /// who it is. Otherwise null.</param>
    /// <param name="IsOnGraphicsCard">Whether it runs on the graphics card, and not on the CPU.</param>
    public record VoiceSource(string Model, string File, string? RecordingsFolder = null, bool IsOnGraphicsCard = false);
}
