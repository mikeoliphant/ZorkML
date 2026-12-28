namespace ZorkML.Narration
{
    /// <summary>How text is to be read.</summary>
    /// <param name="Narrator">Who the voice speaks as. Empty for its default.</param>
    /// <param name="IsJoined">Whether it reads several sentences in one go, but for the first.</param>
    public record ReadingSettings(string Narrator = "", bool IsJoined = false);
}
