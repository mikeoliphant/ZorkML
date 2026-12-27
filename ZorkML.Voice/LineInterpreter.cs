namespace ZorkML.Voice
{
    /// <summary>
    /// Makes lines for a game out of what was heard, knowing the game's words. Not to be used while the game is handling a
    /// line.
    /// </summary>
    public class LineInterpreter : IAsyncDisposable
    {
        private readonly ZGame game;
        private readonly ShadowGame shadow;
        private readonly Shortcuts shortcuts;
        private readonly GameWords words;

        public LineInterpreter(ZGame game, string storyPath, Vocabulary vocabulary)
        {
            this.game = game;

            GameDictionary dictionary = new(game);

            shadow = new ShadowGame(storyPath);
            shortcuts = new Shortcuts(dictionary);
            words = new GameWords(dictionary, vocabulary.Contains);
        }

        /// <summary>Text for the recognizer to go on from (see <see cref="GameWords.Prompt"/>).</summary>
        public string Prompt => words.Prompt;

        /// <summary>Takes in some text that the game printed, for its words.</summary>
        public void Add(string printed) => words.Add(printed);

        /// <param name="heard">What the recognizer made of it.</param>
        /// <param name="isOfferOpen">Whether the player has just been offered something, and could say yes.</param>
        public Task<SpokenLine> InterpretAsync(string heard, bool isOfferOpen) =>
            SpokenLine.FromAsync(heard, isOfferOpen, game, shadow, shortcuts, words);

        /// <summary>Whether a reply of the model's ends with an offer.</summary>
        public static bool IsOffer(string reply) => reply.EndsWith(SpeechText.OfferEnd);

        public ValueTask DisposeAsync() => shadow.DisposeAsync();
    }
}
