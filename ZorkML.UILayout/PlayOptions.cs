namespace ZorkML.UILayout
{
    /// <summary>How every game in the window is played, from the command line.</summary>
    /// <param name="IsDirect">Without the LLM.</param>
    /// <param name="IsCheating">With the whole map filled in from the start (see <see cref="StoryMap"/>).</param>
    /// <param name="ModelName">The Ollama model to use; null for the default.</param>
    public record PlayOptions(bool IsDirect = false, bool IsCheating = false, string? ModelName = null);
}
