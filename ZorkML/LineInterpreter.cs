namespace ZorkML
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

        /// <param name="isUsualWord">Whether the recognizer knows a word well, and is likely to get it right.</param>
        public LineInterpreter(ZGame game, string storyPath, Func<string, bool> isUsualWord)
        {
            this.game = game;

            GameDictionary dictionary = new(game);

            shadow = new ShadowGame(storyPath);
            shortcuts = new Shortcuts(dictionary);
            words = new GameWords(dictionary, isUsualWord);
        }

        /// <summary>What the recognizer should know, as of now.</summary>
        public RecognizerHints Hints => words.Hints;

        /// <summary>Finds out what's in the room and carried now, for the hints. No time passes in the game.</summary>
        public async Task LookAroundAsync()
        {
            string text = "";

            foreach (string command in SpokenLine.WhatIsHere)
            {
                text += await shadow.AskAsync(game, command) + "\n";
            }

            words.SetHere(text);
        }

        /// <summary>Takes in some text that the game printed, for its words.</summary>
        public void Add(string printed) => words.Add(printed);

        /// <param name="heard">What the recognizer made of it.</param>
        /// <param name="isOfferOpen">Whether the player has just been offered something, and could say yes.</param>
        public Task<SpokenLine> InterpretAsync(string heard, bool isOfferOpen) =>
            SpokenLine.FromAsync(heard, isOfferOpen, game, shadow, shortcuts, words);

        public ValueTask DisposeAsync() => shadow.DisposeAsync();
    }
}
