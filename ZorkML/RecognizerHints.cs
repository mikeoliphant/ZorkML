namespace ZorkML
{
    /// <summary>
    /// What a speech recognizer is told of the game, to get its words right. It's the same for all of them: what they make of it,
    /// and how much of it they can take, is up to each.
    /// </summary>
    /// <param name="Here">Words for what's in the room and carried now.</param>
    /// <param name="Commands">What players usually say, as far as the game knows it, with the directions first.</param>
    /// <param name="Printed">Words that the game has printed and knows, the latest last.</param>
    /// <param name="Verbs">All that the game knows, printed or not.</param>
    public record RecognizerHints(IReadOnlyList<string> Here, IReadOnlyList<string> Commands, IReadOnlyList<string> Printed,
        IReadOnlyList<string> Verbs)
    {
        // how many can be from the game's earlier text in a list of the likeliest
        private const int MaxPrinted = 40;

        // in every text, and never what a command is about
        private static readonly string[] SmallWords =
            ["the", "and", "with", "for", "from", "into", "onto", "are", "but", "you", "your", "all", "this", "that", "there", "here", "its"];

        public static RecognizerHints None { get; } = new([], [], [], []);

        /// <summary>One list of what the player is likely to say, the likeliest first, for a recognizer that takes just that.</summary>
        public IReadOnlyList<string> Likeliest(int count)
        {
            IEnumerable<string> printed = Printed.Reverse().Except(SmallWords).Take(MaxPrinted);

            return [.. Here.Concat(Commands).Concat(printed).Concat(Verbs).Except(SmallWords).Take(count)];
        }
    }
}
