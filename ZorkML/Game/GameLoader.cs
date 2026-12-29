namespace ZorkML
{
    /// <summary>Makes the right kind of game for a story file.</summary>
    public static class GameLoader
    {
        /// <param name="storyPath">The story file. The game isn't started yet.</param>
        /// <exception cref="NotSupportedException">It's a game that can't be played.</exception>
        public static IGame Load(string storyPath) =>
            StoryFile.IsGlulx(File.ReadAllBytes(storyPath)) ? new GlrGame(storyPath) : new ZGame(storyPath);
    }
}
