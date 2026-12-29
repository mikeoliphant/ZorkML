using System.Collections;
using System.Reflection;
using System.Text;
using ZLR.VM;

namespace ZorkML
{
    /// <summary>
    /// What the game is waiting for after producing some output.
    /// </summary>
    public enum ZInputMode
    {
        /// <summary>A command line, the usual case.</summary>
        Line,

        /// <summary>A single key press, as in "press any key". The first character of the next command is used.</summary>
        Key,

        /// <summary>Nothing: the game has ended.</summary>
        Finished,
    }

    /// <summary>
    /// The text a game printed between two input requests, and what it wants next.
    /// </summary>
    /// <param name="UpperWindow">The upper window's lines as the game left them (see <see cref="ZGame.UpperWindow"/>).</param>
    public record ZGameOutput(ZText Text, ZInputMode InputMode, string[] UpperWindow);

    /// <summary>A room: its object number (which tells apart rooms that share a name) and its name.</summary>
    public record ZLocation(ushort Id, string Name);

    /// <summary>
    /// The V1-3 status line values: the current location (its object number and name) plus either score and
    /// turns, or the time of day.
    /// </summary>
    public record ZStatusLine(ushort LocationId, string Location, short ScoreOrHours, short TurnsOrMinutes, bool IsTime)
    {
        public override string ToString() => IsTime
            ? $"{Location} | Time: {ScoreOrHours}:{TurnsOrMinutes:00}"
            : $"{Location} | Score: {ScoreOrHours} | Moves: {TurnsOrMinutes}";
    }

    /// <summary>
    /// A Z-machine game played as a simple text exchange: send a command, get back the text it printed.
    /// Wraps ZLR, hiding its screen model and I/O interface.
    /// </summary>
    public class ZGame : IGame
    {
        // ZLR has no public memory API, so the VM's memory array and object-name decoder are reached by
        // reflection. The array is allocated once; undo and restore copy into it, so the reference stays valid.
        private static readonly FieldInfo MemoryField =
            typeof(ZMachine).GetField("zmem", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(nameof(ZMachine), "zmem");

        // a new one is made only when a game is restored from a file
        private static readonly FieldInfo StackField =
            typeof(ZMachine).GetField("stack", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(nameof(ZMachine), "stack");

        private static readonly FieldInfo CallStackField =
            typeof(ZMachine).GetField("callStack", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(nameof(ZMachine), "callStack");

        private static readonly MethodInfo GetObjectNameMethod =
            typeof(ZMachine).GetMethod("GetObjectName", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(ushort)])
            ?? throw new MissingMethodException(nameof(ZMachine), "GetObjectName");

        private readonly string storyPath;
        private readonly ZMachine machine;
        private readonly ZGameIO io;
        private readonly byte[] memory;
        private readonly Func<ushort, string> getObjectName;
        private readonly RoomTracker rooms;
        private readonly MoveTracker? moves;

        private GameDictionary? dictionary;
        private Task? runTask;

        // for the command being handled: whether it saves or restores without asking for a file
        private bool isQuick;

        /// <param name="storyPath">The story file (.z1-.z8, or a Blorb containing one).</param>
        /// <param name="canSave">Whether the game's SAVE and RESTORE commands work. Without that, they fail.</param>
        /// <exception cref="NotSupportedException">It's a version 6 game.</exception>
        public ZGame(string storyPath, bool canSave = true)
        {
            this.storyPath = storyPath;

            byte[] story = File.ReadAllBytes(storyPath);

            // ZLR would start it, and fail at its first picture or window
            if (StoryFile.FindVersion(story) == StoryFile.GraphicalVersion)
            {
                throw new NotSupportedException(StoryFile.NeedsGraphics);
            }

            Saves = new GameSaves(storyPath);
            io = new ZGameIO();

            if (canSave)
            {
                io.ChooseFile = ChooseFileAsync;
            }

            // ZLR reads the whole story into memory, but wants the stream to stay open for as long as it runs
            machine = new ZMachine(new MemoryStream(story), io);

            memory = (byte[])MemoryField.GetValue(machine)!;
            getObjectName = GetObjectNameMethod.CreateDelegate<Func<ushort, string>>(machine);

            rooms = new RoomTracker(this);

            io.ScreenCleared = NoteRestart;

            if (Version <= 3)
            {
                moves = new MoveTracker(this, machine.Debug().Events);
            }
        }

        /// <summary>
        /// The Z-machine version of the story file.
        /// </summary>
        public int Version => machine.ZVersion;

        /// <summary>
        /// The status line values, read from memory, for V1-3 games (which include all of the Zork trilogy).
        /// Null for later versions, where the Z-machine doesn't define them.
        /// </summary>
        public ZStatusLine? Status
        {
            get
            {
                if (Version > 3)
                {
                    return null;
                }

                // V1-3: global 0 is the player's location, globals 1 and 2 are score and moves (or hours and
                // minutes, when bit 1 of header flags 1 is set, from V3 on)
                ushort location = ReadGlobal(0);
                bool isTime = Version == 3 && (ReadByte(0x01) & 0x02) != 0;

                return new ZStatusLine(location, GetObjectName(location), (short)ReadGlobal(1), (short)ReadGlobal(2),
                    isTime);
            }
        }

        /// <summary>
        /// The player's room, for games of any version: from global 0 in V1-3 games, and from the object tree in
        /// later ones (see <see cref="RoomTracker"/>), where it can be null until the game has named a room the
        /// player is in, typically until the first move. The name is empty if it isn't known.
        /// </summary>
        public ZLocation? Location
        {
            get
            {
                ushort room = Version <= 3 ? ReadGlobal(0) : rooms.Room;

                return room == 0 ? null : LocationOf(room);
            }
        }

        /// <summary>
        /// Whether the last line sent is what moved the player to another room, rather than something that happened to
        /// them (see <see cref="MoveTracker"/>). Null for V4+ games, where there's no telling.
        /// </summary>
        public bool? MovedByCommand => moves?.MovedByCommand;

        /// <summary>
        /// The room that the player was in before the last line sent. In V4+ games, that can be known now when it wasn't then, as
        /// a move is what shows where the game keeps the player. Null if it isn't known, always in V1-3 games.
        /// </summary>
        public ZLocation? LocationBefore => Version <= 3 || rooms.RoomBefore == 0 ? null : LocationOf(rooms.RoomBefore);

        private ZLocation LocationOf(ushort room) => new(room, Version <= 3 ? GetObjectName(room) : rooms.NameOf(room));

        /// <summary>
        /// What the game is waiting for, after the most recent output.
        /// </summary>
        public ZInputMode InputMode { get; private set; } = ZInputMode.Line;

        public bool IsFinished => InputMode == ZInputMode.Finished;

        /// <summary>
        /// The top of the screen as of the most recent output: in V1-3 games the status line (as interpreters draw
        /// it), then the upper window (window 1), the lines of a fixed-width grid, trailing spaces trimmed, which the
        /// game draws in by position, such as its own status line in V4+ games or a boxed quotation. Empty when
        /// there's nothing to show. Not part of the text that
        /// <see cref="StartAsync"/> and <see cref="SendAsync"/> return.
        /// </summary>
        public string[] UpperWindow { get; private set; } = [];

        public IGameDictionary Dictionary => dictionary ??= new GameDictionary(this);

        public GameSaves Saves { get; }

        /// <summary>
        /// Asks the player for a file when the game saves or restores. The answer is its path, or null to leave it. The game waits
        /// for it, on a thread of its own. Without this, the default, SAVE makes a quicksave and RESTORE takes the latest save,
        /// as "quicksave" and "quickrestore" always do.
        /// </summary>
        public Func<SaveRequest, Task<string?>>? AskForFile { get; set; }

        /// <summary>The file that the game was last saved to or restored from. Null if it hasn't been.</summary>
        public string? SavePath { get; private set; }

        /// <summary>Whether the last line sent made the game save itself.</summary>
        public bool WasSaved { get; private set; }

        /// <summary>Whether the last line sent made the game go back to a save.</summary>
        public bool WasRestored { get; private set; }

        /// <summary>Whether the last line sent made the game start over from its beginning.</summary>
        public bool WasRestarted { get; private set; }

        /// <summary>
        /// Which story this is: its release number, serial number and checksum, from the header.
        /// </summary>
        public string StoryId
        {
            get
            {
                string serial = string.Concat(Enumerable.Range(0x12, 6).Select(address => (char)ReadByte(address)));

                return $"{ReadWord(0x02)}.{serial}.{ReadWord(0x1C):x4}";
            }
        }

        public IShadowGame CreateShadow(bool canSave = false) => new ShadowGame(storyPath, canSave);

        /// <summary>The VM itself, for <see cref="ShadowGame"/> to copy its state.</summary>
        internal ZMachine Machine => machine;

        /// <summary>
        /// Decides, for each piece of text as the game prints it, whether it goes into the text that
        /// <see cref="SendAsync"/> returns. Null, the default, keeps everything.
        /// </summary>
        internal Func<string, bool>? KeepText
        {
            get => io.KeepText;
            set => io.KeepText = value;
        }

        /// <summary>
        /// Starts the game, and returns the text it prints before first asking for input.
        /// </summary>
        public async Task<ZText> StartAsync()
        {
            if (runTask != null)
            {
                throw new InvalidOperationException("The game has already been started.");
            }

            runTask = Task.Run(RunMachineAsync);

            return await ReceiveAsync();
        }

        /// <summary>
        /// Starts the game as it was when it was saved to a file, instead of at its beginning (<see cref="StartAsync"/>). What it
        /// says about that is dropped.
        /// </summary>
        /// <returns>False if the file isn't a save of this game. Then this can't be used any more.</returns>
        public async Task<bool> ContinueAsync(string savePath)
        {
            Func<SaveRequest, Task<string?>>? askForFile = AskForFile;

            AskForFile = _ => Task.FromResult<string?>(savePath);

            StartWithRestore();

            await StartAsync();

            AskForFile = askForFile;

            return !IsFinished;
        }

        /// <summary>
        /// Makes the game start with a "restore" instruction, and then "quit" for when that fails. They're written over other data
        /// just after the header, which comes back with the restore, as does the address that the game starts at.
        /// </summary>
        private void StartWithRestore()
        {
            const int address = 0x40;

            // The result is a branch to the next instruction up to version 3, and a value, put on the stack, after that
            byte[] instructions = Version switch
            {
                <= 3 => [0xB6, 0xC2, 0xBA],
                4 => [0xB6, 0x00, 0xBA],
                _ => [0xBE, 0x01, 0xFF, 0x00, 0xBA],
            };

            instructions.CopyTo(memory, address);

            memory[0x06] = address >> 8;
            memory[0x07] = address & 0xFF;
        }

        /// <summary>The upper window, which a save doesn't have, for <see cref="RestoreUpperWindow"/>.</summary>
        public string[] KeepUpperWindow() => io.KeepUpper();

        /// <summary>Puts the upper window back: the game goes on as if it was still there.</summary>
        public void RestoreUpperWindow(IReadOnlyList<string> lines)
        {
            io.RestoreUpper(lines);

            UpperWindow = io.UpperLines();
        }

        /// <summary>What was learned about where the game keeps the player, for <see cref="RestoreRooms"/>.</summary>
        public KeptRooms KeepRooms() => rooms.Keep();

        public void RestoreRooms(KeptRooms kept) => rooms.Restore(kept);

        /// <summary>
        /// Sends a command (or, when <see cref="InputMode"/> is <see cref="ZInputMode.Key"/>, a key press),
        /// and returns the text the game prints in response.
        /// </summary>
        public async Task<ZText> SendAsync(string command)
        {
            if (runTask == null)
            {
                throw new InvalidOperationException("The game has not been started.");
            }

            if (IsFinished)
            {
                throw new InvalidOperationException("The game has ended.");
            }

            string? gameCommand = InputMode == ZInputMode.Line ? GameSaves.GameCommandFor(command) : null;

            isQuick = gameCommand != null;
            WasSaved = false;
            WasRestored = false;
            WasRestarted = false;

            object? stack = StackField.GetValue(machine);
            ushort[] before = rooms.Snapshot();

            moves?.StartTurn();

            io.SupplyInput(gameCommand ?? command);

            return await ReceiveAsync(before, stack);
        }

        /// <summary>The file to save to or to restore from. Called by the VM, in the middle of a command.</summary>
        private async Task<string?> ChooseFileAsync(bool isSaving)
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
                io.FileProblem = "There's no saved game yet.";
            }

            return latest;
        }

        #region Memory

        // These read the VM's memory without synchronization, so they're only meaningful between commands, while
        // the game is waiting for input (that is, outside StartAsync and SendAsync).

        public byte ReadByte(int address) => memory[address];

        public ushort ReadWord(int address) => (ushort)((memory[address] << 8) | memory[address + 1]);

        /// <summary>
        /// Reads a global variable, numbered from 0 (Z-machine variable 0x10).
        /// </summary>
        public ushort ReadGlobal(int number)
        {
            // header word 0x0C is the address of the globals table
            return ReadWord(ReadWord(0x0C) + 2 * number);
        }

        /// <summary>
        /// The short name of an object, such as a room's name. Empty for object 0.
        /// </summary>
        public string GetObjectName(ushort obj) => getObjectName(obj);

        #endregion

        /// <param name="before">The object tree's parents from before the command; null for the opening text.</param>
        /// <param name="stack">The VM's stack from before the command.</param>
        private async Task<ZText> ReceiveAsync(ushort[]? before = null, object? stack = null)
        {
            ZGameOutput output = await io.NextOutputAsync();

            NoteFiles(stack);

            InputMode = output.InputMode;
            UpperWindow = output.UpperWindow;

            moves?.EndTurn();

            ZText text = Clean(output.Text);

            // after going to another time, what changed in the tree says nothing about a move
            rooms.Update(WasRestored || WasRestarted ? null : before, text, UpperWindow);

            if (Version <= 3)
            {
                text = MarkRoomHeading(text);
            }

            return io.FileProblem == null ? text : text.Append($"\n({io.FileProblem})");
        }

        /// <summary>
        /// Notices that the game starts over. The VM doesn't tell, but it clears the screen then, when no routine is running: the
        /// game does that from its routines only.
        /// </summary>
        private void NoteRestart() => WasRestarted |= ((ICollection)CallStackField.GetValue(machine)!).Count == 0;

        /// <summary>Finds out whether the command saved or restored the game.</summary>
        /// <param name="stack">The VM's stack from before the command.</param>
        private void NoteFiles(object? stack)
        {
            if (io.SavedPath != null)
            {
                WasSaved = true;
                SavePath = io.SavedPath;

                if (GameSaves.IsQuicksave(SavePath))
                {
                    Saves.RemoveOldQuicksaves(SavePath);
                }
            }

            // being given a file isn't enough: it can be damaged, or another game's
            if (io.RestorePath != null && stack != null && !ReferenceEquals(stack, StackField.GetValue(machine)))
            {
                WasRestored = true;
                SavePath = io.RestorePath;
            }
        }

        /// <summary>
        /// Shows the room heading in bold, as later games print it. V1-3 games can't style text, so the heading is
        /// recognized from the game's state instead: a line that is the current location's name, alone or followed
        /// by a comma (as in "Reservoir, in the magic boat").
        /// </summary>
        private ZText MarkRoomHeading(ZText text)
        {
            string name = GetObjectName(ReadGlobal(0));

            if (name.Length == 0)
            {
                return text;
            }

            string plain = text.Text;
            int lineStart = 0;

            while (lineStart < plain.Length)
            {
                int lineEnd = plain.IndexOf('\n', lineStart);

                if (lineEnd < 0)
                {
                    lineEnd = plain.Length;
                }

                ReadOnlySpan<char> line = plain.AsSpan(lineStart, lineEnd - lineStart).TrimEnd();
                bool isHeading = line.SequenceEqual(name) ||
                                 (line.StartsWith(name) && line.Length > name.Length && line[name.Length] == ',');

                if (isHeading)
                {
                    text = text.WithStyle(lineStart, line.Length, ZTextStyle.Bold);
                }

                lineStart = lineEnd + 1;
            }

            return text;
        }

        private async Task RunMachineAsync()
        {
            try
            {
                await machine.RunAsync();
            }
            catch (Exception ex)
            {
                io.Finish(ex);
                return;
            }

            io.Finish(null);
        }

        /// <summary>
        /// Normalizes line endings, and drops the trailing ">" prompt the game prints before reading a command,
        /// keeping the styles of what's left.
        /// </summary>
        private static ZText Clean(ZText text)
        {
            string raw = text.Text;
            ZTextStyle[] styles = text.CharStyles();
            StringBuilder cleaned = new(raw.Length);
            List<ZTextStyle> cleanedStyles = new(raw.Length);

            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];

                if (c == '\r')
                {
                    if (i + 1 < raw.Length && raw[i + 1] == '\n')
                    {
                        continue;
                    }

                    c = '\n';
                }

                cleaned.Append(c);
                cleanedStyles.Add(styles[i]);
            }

            int length = TrimmedLength(cleaned, cleaned.Length);

            if (length > 0 && cleaned[length - 1] == '>')
            {
                length = TrimmedLength(cleaned, length - 1);
            }

            return ZText.FromCharStyles(cleaned.ToString(0, length), cleanedStyles);
        }

        // the length without trailing white space
        private static int TrimmedLength(StringBuilder text, int length)
        {
            while (length > 0 && char.IsWhiteSpace(text[length - 1]))
            {
                length--;
            }

            return length;
        }

        public async ValueTask DisposeAsync()
        {
            if (runTask == null)
            {
                return;
            }

            // a game waiting for input stops with an exception, which RunMachineAsync absorbs
            io.Abort();

            await runTask;

            GC.SuppressFinalize(this);
        }
    }
}
