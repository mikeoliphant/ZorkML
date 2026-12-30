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

        /// <summary>
        /// The rooms that the player only passed through during the last line sent, if the game printed their names, such as one they were
        /// carried off from at once. None if there's no telling.
        /// </summary>
        IReadOnlyList<PassedRoom> RoomsPassed { get; }

        /// <summary>
        /// The objects that the player carried before the last line sent and doesn't now, wherever they are. Also those that a player
        /// knows nothing of. None if there's no telling.
        /// </summary>
        IReadOnlyList<ushort> ThingsLetGo { get; }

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

        /// <summary>What the game is like now, for <see cref="GoBackAsync"/>. It must be waiting for a line. Each can be used once.</summary>
        GamePlace KeepPlace();

        /// <summary>
        /// Has the game be as it was earlier, wherever it is now, also if it has ended. It prints nothing.
        /// </summary>
        /// <returns>False if it couldn't be done. Then nothing has changed.</returns>
        Task<bool> GoBackAsync(GamePlace place);

        /// <summary>Makes something that tries out commands in a copy of this game.</summary>
        /// <param name="canSave">Whether <see cref="IShadowGame.SaveAsync"/> is going to be used.</param>
        IShadowGame CreateShadow(bool canSave = false);

        /// <summary>Where an object is now.</summary>
        ThingPlace FindThing(ushort thing);

        /// <summary>What was learned about where the game keeps the player, for <see cref="RestoreRooms"/>.</summary>
        KeptRooms KeepRooms();

        void RestoreRooms(KeptRooms kept);

        /// <summary>The upper window, which a save may not have, for <see cref="RestoreUpperWindow"/>.</summary>
        string[] KeepUpperWindow();

        /// <summary>Puts the upper window back: the game goes on as if it was still there.</summary>
        void RestoreUpperWindow(IReadOnlyList<string> lines);
    }

    /// <summary>A room that the player was in for less than a turn (<see cref="IGame.RoomsPassed"/>).</summary>
    /// <param name="IsWalkedInto">Whether the command led there from the room before, and what happened to the player came after.</param>
    public record PassedRoom(ZLocation Room, bool IsWalkedInto);

    /// <summary>Where an object is (<see cref="IGame.FindThing"/>).</summary>
    /// <param name="Name">What the object is called. Empty if that isn't known.</param>
    /// <param name="Around">All that it's in, from the outside in: the room, or what holds the rooms, comes first.</param>
    /// <param name="Holder">What it's in directly: a room, a container, or a person. 0 for nothing.</param>
    public record ThingPlace(string Name, IReadOnlyList<ushort> Around, bool IsCarried, ushort Holder, string HolderName)
    {
        public bool IsIn(ushort place) => Around.Contains(place);
    }

    /// <summary>A moment in a game, kept in memory (<see cref="IGame.KeepPlace"/>). What's in it is up to the kind of game.</summary>
    public abstract record GamePlace;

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

    /// <summary>What's the same for all kinds of games: the player's room, choosing files for saves, and noting what happened.</summary>
    public abstract class GameBase : IGame
    {
        // for the command being handled: whether it saves or restores without asking for a file
        private bool isQuick;

        protected GameBase(GameSaves saves)
        {
            Saves = saves;
        }

        public virtual ZStatusLine? Status => null;

        public virtual ZLocation? Location => LocationOf(Rooms.Room);

        public virtual ZLocation? LocationBefore => LocationOf(Rooms.RoomBefore);

        public virtual bool? MovedByCommand => null;

        public virtual IReadOnlyList<PassedRoom> RoomsPassed => [];

        public IReadOnlyList<ushort> ThingsLetGo => Rooms.FindThingsLetGo();

        public ZInputMode InputMode { get; protected set; } = ZInputMode.Line;

        public bool IsFinished => InputMode == ZInputMode.Finished;

        public string[] UpperWindow { get; protected set; } = [];

        public abstract IGameDictionary Dictionary { get; }

        public abstract string StoryId { get; }

        public GameSaves Saves { get; }

        public Func<SaveRequest, Task<string?>>? AskForFile { get; set; }

        public string? SavePath { get; private set; }

        public bool WasSaved { get; private set; }

        public bool WasRestored { get; private set; }

        public bool WasRestarted { get; protected set; }

        private protected abstract RoomTracker Rooms { get; }

        protected abstract bool HasStarted { get; }

        /// <summary>What went wrong with a file since the last input, for the player. Null if nothing did.</summary>
        protected abstract string? FileProblem { get; set; }

        public async Task<ZText> StartAsync()
        {
            if (HasStarted)
            {
                throw new InvalidOperationException("The game has already been started.");
            }

            return await RunFromStartAsync();
        }

        public abstract Task<bool> ContinueAsync(string savePath);

        public async Task<ZText> SendAsync(string command)
        {
            if (!HasStarted)
            {
                throw new InvalidOperationException("The game has not been started.");
            }

            if (IsFinished)
            {
                throw new InvalidOperationException("The game has ended.");
            }

            string? gameCommand = InputMode == ZInputMode.Line ? GameSaves.GameCommandFor(command) : null;

            isQuick = gameCommand != null;

            ForgetTurn();

            return await RunLineAsync(gameCommand ?? command);
        }

        public abstract GamePlace KeepPlace();

        public abstract Task<bool> GoBackAsync(GamePlace place);

        public abstract IShadowGame CreateShadow(bool canSave = false);

        public ThingPlace FindThing(ushort thing) => Rooms.FindThing(thing);

        public KeptRooms KeepRooms() => Rooms.Keep();

        public void RestoreRooms(KeptRooms kept) => Rooms.Restore(kept);

        public abstract string[] KeepUpperWindow();

        public abstract void RestoreUpperWindow(IReadOnlyList<string> lines);

        public abstract ValueTask DisposeAsync();

        /// <summary>Forgets what the last line did.</summary>
        protected void ForgetTurn()
        {
            WasSaved = false;
            WasRestored = false;
            WasRestarted = false;
        }

        /// <summary>Runs the game from its beginning until it wants input, and returns what it printed.</summary>
        protected abstract Task<ZText> RunFromStartAsync();

        /// <summary>Gives the game the line or the key that it waits for, runs it until it wants the next one, and returns what it
        /// printed.</summary>
        protected abstract Task<ZText> RunLineAsync(string line);

        /// <summary>The file to save to or to restore from. Null for none.</summary>
        protected async Task<string?> ChooseFileAsync(bool isSaving)
        {
            if (AskForFile != null && !isQuick)
            {
                return await AskForFile(isSaving ? Saves.AskToSave(GameSaves.Describe(Status, Location)) : Saves.AskToRestore());
            }

            if (isSaving)
            {
                return Saves.NewQuicksavePath();
            }

            string? latest = Saves.FindLatest();

            if (latest == null)
            {
                FileProblem = "There's no saved game yet.";
            }

            return latest;
        }

        /// <summary>Notes that the game was saved or restored, once it's certain: being given a file isn't enough.</summary>
        /// <param name="savedPath">The file it was saved to. Null if it wasn't.</param>
        /// <param name="restoredPath">The file it was restored from. Null if it wasn't.</param>
        protected void NoteFiles(string? savedPath, string? restoredPath)
        {
            if (savedPath != null)
            {
                WasSaved = true;
                SavePath = savedPath;

                if (GameSaves.IsQuicksave(savedPath))
                {
                    Saves.RemoveOldQuicksaves(savedPath);
                }
            }

            if (restoredPath != null)
            {
                WasRestored = true;
                SavePath = restoredPath;
            }
        }

        /// <summary>
        /// Learns about the rooms from what the game printed. After <see cref="NoteFiles"/>, and with <see cref="UpperWindow"/> as it
        /// is now.
        /// </summary>
        /// <param name="before">The object tree's parents from before the command. Null for the opening text.</param>
        protected void NoteRooms(ZText text, ushort[]? before)
        {
            // after going to another time, what changed in the tree says nothing about a move
            Rooms.Update(WasRestored || WasRestarted ? null : before, text, UpperWindow);
        }

        /// <summary>The text, with what went wrong with a file, if anything did.</summary>
        protected ZText WithFileProblem(ZText text) => FileProblem == null ? text : text.Append($"\n({FileProblem})");

        private ZLocation? LocationOf(ushort room) => room == 0 ? null : new ZLocation(room, Rooms.NameOf(room));
    }
}
