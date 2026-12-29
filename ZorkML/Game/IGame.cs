namespace ZorkML
{
    /// <summary>
    /// A game played as a simple text exchange: send a command, get back the text it printed. There's a class for each kind of story
    /// file, and everything that depends on the kind is in there.
    /// </summary>
    public interface IGame : IAsyncDisposable
    {
        /// <summary>The values of the game's status line. Null if there's no telling.</summary>
        ZStatusLine? Status { get; }

        /// <summary>The player's room. Null if it isn't known (yet). The name is empty if that isn't known.</summary>
        ZLocation? Location { get; }

        /// <summary>
        /// The room that the player was in before the last line sent, which can be known now when it wasn't then. Null if there's
        /// nothing new to tell.
        /// </summary>
        ZLocation? LocationBefore { get; }

        /// <summary>
        /// Whether the last line sent is what moved the player to another room, rather than something that happened to them. Null if
        /// there's no telling.
        /// </summary>
        bool? MovedByCommand { get; }

        /// <summary>What the game is waiting for, after the most recent output.</summary>
        ZInputMode InputMode { get; }

        bool IsFinished { get; }

        /// <summary>
        /// The top of the screen as of the most recent output: the lines of a fixed-width grid, trailing spaces trimmed, such as a
        /// status line or a boxed quotation. Empty when there's nothing to show. Not part of the text that <see cref="StartAsync"/>
        /// and <see cref="SendAsync"/> return.
        /// </summary>
        string[] UpperWindow { get; }

        /// <summary>The words that the game knows. Only to be used once the game has started.</summary>
        IGameDictionary Dictionary { get; }

        /// <summary>Which story this is: the same for each copy of the file, and another for each release.</summary>
        string StoryId { get; }

        GameSaves Saves { get; }

        /// <summary>
        /// Asks the player for a file when the game saves or restores. The answer is its path, or null to leave it. The game waits
        /// for it. Without this, the default, SAVE makes a quicksave and RESTORE takes the latest save, as "quicksave" and
        /// "quickrestore" always do.
        /// </summary>
        Func<SaveRequest, Task<string?>>? AskForFile { get; set; }

        /// <summary>The file that the game was last saved to or restored from. Null if it hasn't been.</summary>
        string? SavePath { get; }

        /// <summary>Whether the last line sent made the game save itself.</summary>
        bool WasSaved { get; }

        /// <summary>Whether the last line sent made the game go back to a save.</summary>
        bool WasRestored { get; }

        /// <summary>Whether the last line sent made the game start over from its beginning.</summary>
        bool WasRestarted { get; }

        /// <summary>Starts the game, and returns the text it prints before first asking for input.</summary>
        Task<ZText> StartAsync();

        /// <summary>
        /// Starts the game at a place that was kept with <see cref="IShadowGame.SaveAsync"/>, instead of at its beginning
        /// (<see cref="StartAsync"/>).
        /// </summary>
        /// <returns>False if the file isn't from this game. Then this can't be used any more.</returns>
        Task<bool> ContinueAsync(string savePath);

        /// <summary>
        /// Sends a command (or, when <see cref="InputMode"/> is <see cref="ZInputMode.Key"/>, a key press), and returns the text the
        /// game prints in response.
        /// </summary>
        Task<ZText> SendAsync(string command);

        /// <summary>Makes something that tries out commands in a copy of this game.</summary>
        /// <param name="canSave">Whether <see cref="IShadowGame.SaveAsync"/> is going to be used.</param>
        IShadowGame CreateShadow(bool canSave = false);

        /// <summary>What was learned about where the game keeps the player, for <see cref="RestoreRooms"/>.</summary>
        KeptRooms KeepRooms();

        void RestoreRooms(KeptRooms kept);

        /// <summary>The upper window, which a save may not have, for <see cref="RestoreUpperWindow"/>.</summary>
        string[] KeepUpperWindow();

        /// <summary>Puts the upper window back: the game goes on as if it was still there.</summary>
        void RestoreUpperWindow(IReadOnlyList<string> lines);
    }

    /// <summary>The words a game's parser knows.</summary>
    public interface IGameDictionary
    {
        /// <summary>Whether its words could be read. If not, there's no telling, and every word counts as one that the game knows.</summary>
        bool IsKnown { get; }

        /// <summary>Whether the game knows a word.</summary>
        bool Knows(string word);

        /// <summary>
        /// The words that are verbs and not nouns, in lower case, without those that may be only the start of a word. None if there's
        /// no telling.
        /// </summary>
        IEnumerable<string> Verbs { get; }
    }

    /// <summary>
    /// Finds out what a command would do right now, without sending it to the player's game: it runs in a copy instead. No time
    /// passes in the player's game, and nothing happens in it.
    /// </summary>
    /// <remarks>
    /// The game that's passed in is the player's, waiting for input, and of the same story as the one that made this
    /// (<see cref="IGame.CreateShadow"/>).
    /// </remarks>
    public interface IShadowGame : IAsyncDisposable
    {
        /// <summary>
        /// The text the game would show for a command if the player typed it now. Null if there's no telling, as when the game isn't
        /// waiting for an ordinary command.
        /// </summary>
        Task<string?> AskAsync(IGame game, string command);

        /// <summary>Whether the game's parser would understand a command. Null if there's no telling.</summary>
        Task<ParserCheck?> CheckAsync(IGame game, string command);

        /// <summary>
        /// Whether the game is waiting for an ordinary command, rather than for a key or an answer to a question of its own, such as
        /// whether to quit.
        /// </summary>
        Task<bool> IsAtCommandPromptAsync(IGame game);

        /// <summary>
        /// Keeps the player's place in a file, without the game knowing, for <see cref="IGame.ContinueAsync"/>. False if it couldn't
        /// be done.
        /// </summary>
        Task<bool> SaveAsync(IGame game, string path);

        /// <summary>Has the game know which room the player is in, if it doesn't and that can be found out.</summary>
        Task LocateAsync(IGame game);

        /// <summary>Finds the way back of a way that the player has just found, for the map.</summary>
        Task LinkBackAsync(IGame game, GameMap map);

        /// <summary>
        /// Finds the ways out of the player's room, for the map: those that the game's own description mentions, if they lead somewhere
        /// now. So a secret way stays one, and there are none in the dark.
        /// </summary>
        Task FindExitsAsync(IGame game, GameMap map);
    }
}
