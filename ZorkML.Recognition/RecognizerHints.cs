namespace ZorkML.Recognition
{
    /// <summary>
    /// What a recognizer is told of what may be said, to get the words right. It's the same for all of them: what they make of it,
    /// and how much of it they can take, is up to each.
    /// </summary>
    /// <param name="Current">Words for what it's about right now, for a recognizer that uses them (<see
    /// cref="IRecognizer.UsesCurrentWords"/>).</param>
    /// <param name="Frequent">What's said often, whatever it's about.</param>
    /// <param name="Recent">Words that have come up so far, the latest last.</param>
    /// <param name="Possible">Others that may be said.</param>
    /// <param name="LeadIn">Some text of the kind that's said, for a recognizer that goes on from a text and takes over its style and words.
    /// It ends where a list of words can follow.</param>
    public record RecognizerHints(IReadOnlyList<string> Current, IReadOnlyList<string> Frequent, IReadOnlyList<string> Recent,
        IReadOnlyList<string> Possible, string LeadIn = "")
    {
        // how many can be recent ones in a list of the likeliest
        private const int MaxRecent = 40;

        // in every text, and of no use as a hint
        private static readonly string[] SmallWords =
            ["the", "and", "with", "for", "from", "into", "onto", "are", "but", "you", "your", "all", "this", "that", "there", "here", "its"];

        public static RecognizerHints None { get; } = new([], [], [], []);

        /// <summary>One list of what's likely to be said, the likeliest first, for a recognizer that takes just that.</summary>
        public IReadOnlyList<string> Likeliest(int count)
        {
            IEnumerable<string> recent = Recent.Reverse().Except(SmallWords).Take(MaxRecent);

            return [.. Current.Concat(Frequent).Concat(recent).Concat(Possible).Except(SmallWords).Take(count)];
        }
    }
}
