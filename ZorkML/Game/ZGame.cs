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
    public class ZGame : GameBase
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

        private static readonly MethodInfo DecodeStringMethod =
            typeof(ZMachine).GetMethod("DecodeString", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(int)])
            ?? throw new MissingMethodException(nameof(ZMachine), "DecodeString");

        private readonly string storyPath;
        private readonly bool canSave;
        private readonly RoomTracker rooms;

        // going back to an earlier place can take another machine (GoBackAsync): then all of these are replaced
        private ZMachine machine;
        private ZGameIO io;
        private byte[] memory;
        private Func<ushort, string> getObjectName;
        private Func<int, string> decodeString;
        private MoveTracker? moves;
        private IReadOnlyList<PassedRoom> roomsPassed = [];
        private Task? runTask;

        private GameDictionary? dictionary;

        /// <param name="storyPath">The story file (.z1-.z8, or a Blorb containing one).</param>
        /// <param name="canSave">Whether the game's SAVE and RESTORE commands work. Without that, they fail.</param>
        /// <exception cref="NotSupportedException">It's a version 6 game.</exception>
        public ZGame(string storyPath, bool canSave = true)
            : base(new GameSaves(storyPath))
        {
            this.storyPath = storyPath;
            this.canSave = canSave;

            byte[] story = File.ReadAllBytes(storyPath);

            // ZLR would start it, and fail at its first picture or window
            if (StoryFile.FindVersion(story) == StoryFile.GraphicalVersion)
            {
                throw new NotSupportedException(StoryFile.NeedsGraphics);
            }

            io = new ZGameIO();

            // ZLR reads the whole story into memory, but wants the stream to stay open for as long as it runs
            machine = new ZMachine(new MemoryStream(story), io);

            memory = (byte[])MemoryField.GetValue(machine)!;
            getObjectName = GetObjectNameMethod.CreateDelegate<Func<ushort, string>>(machine);
            decodeString = DecodeStringMethod.CreateDelegate<Func<int, string>>(machine);

            rooms = new RoomTracker(new ZObjectTree(this));

            FollowMachine();
        }

        /// <summary>Has the machine come to this game with what it needs, and notices what happens in it.</summary>
        private void FollowMachine()
        {
            io.ChooseFile = canSave ? ChooseFileAsync : null;
            io.ScreenCleared = NoteRestart;

            if (Version <= 3)
            {
                moves = new MoveTracker(this, machine.Debug().Events, moves);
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
        public override ZStatusLine? Status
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
        public override ZLocation? Location => Version <= 3 ? LocationInStatus : base.Location;

        private ZLocation? LocationInStatus => ReadGlobal(0) is ushort room and not 0 ? new ZLocation(room, GetObjectName(room)) : null;

        /// <summary>
        /// Whether the last line sent is what moved the player to another room, rather than something that happened to
        /// them (see <see cref="MoveTracker"/>). Null for V4+ games, where there's no telling.
        /// </summary>
        public override bool? MovedByCommand => moves?.MovedByCommand;

        /// <summary>
        /// The rooms that the player only passed through during the last line sent, if the game printed their names. None for V4+
        /// games, where there's no telling.
        /// </summary>
        public override IReadOnlyList<PassedRoom> RoomsPassed => roomsPassed;

        /// <summary>
        /// The room that the player was in before the last line sent. In V4+ games, that can be known now when it wasn't then, as
        /// a move is what shows where the game keeps the player. Null if it isn't known, always in V1-3 games.
        /// </summary>
        public override ZLocation? LocationBefore => Version <= 3 ? null : base.LocationBefore;

        public override IGameDictionary Dictionary => dictionary ??= new GameDictionary(this);

        /// <summary>
        /// Which story this is: its release number, serial number and checksum, from the header.
        /// </summary>
        public override string StoryId
        {
            get
            {
                string serial = string.Concat(Enumerable.Range(0x12, 6).Select(address => (char)ReadByte(address)));

                return $"{ReadWord(0x02)}.{serial}.{ReadWord(0x1C):x4}";
            }
        }

        public override IShadowGame CreateShadow(bool canSave = false) => new ZShadowGame(storyPath, canSave);

        /// <param name="State">See <see cref="ZShadowGame.TakeState(ZGame)"/>.</param>
        /// <param name="UndoStates">For the game's own undo.</param>
        private record ZPlace(object State, ZShadowGame.Prompt Prompt, object[] UndoStates, KeptRooms Rooms, string? StatusLine,
            string[] UpperWindow) : GamePlace;

        public override GamePlace KeepPlace() => new ZPlace(ZShadowGame.TakeState(this), ZShadowGame.PromptAt(this),
            ZShadowGame.KeepUndoStates(this), KeepRooms(), io.StatusLine, io.KeepUpper());

        /// <remarks>
        /// The machine is waiting for input in the middle of an instruction, and can't be made to wait in another. So when the game
        /// asks something else now, as after the player has died, it goes on in a new machine.
        /// </remarks>
        public override async Task<bool> GoBackAsync(GamePlace place)
        {
            ZPlace earlier = (ZPlace)place;

            if (!ZShadowGame.IsAtPrompt(this, earlier.Prompt))
            {
                ZGame other = new(storyPath, canSave: false);

                if (!await ZShadowGame.StartAtPromptAsync(other, earlier.Prompt, earlier.State))
                {
                    await other.DisposeAsync();

                    return false;
                }

                await TakeMachineAsync(other);
            }

            ZShadowGame.SetState(this, earlier.State);
            ZShadowGame.RestoreUndoStates(this, earlier.UndoStates);

            RestoreRooms(earlier.Rooms);

            roomsPassed = [];

            io.StatusLine = earlier.StatusLine;

            RestoreUpperWindow(earlier.UpperWindow);

            InputMode = ZInputMode.Line;

            ForgetTurn();

            return true;
        }

        /// <summary>Goes on in the machine of another game, which can't be used any more, not even to dispose of it.</summary>
        private async Task TakeMachineAsync(ZGame other)
        {
            await StopMachineAsync();

            machine = other.machine;
            io = other.io;
            memory = other.memory;
            getObjectName = other.getObjectName;
            decodeString = other.decodeString;
            runTask = other.runTask;

            FollowMachine();
        }

        /// <summary>The VM itself, for <see cref="ZShadowGame"/> to copy its state.</summary>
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

        private protected override RoomTracker Rooms => rooms;

        protected override bool HasStarted => runTask != null;

        protected override string? FileProblem
        {
            get => io.FileProblem;
            set => io.FileProblem = value;
        }

        protected override async Task<ZText> RunFromStartAsync()
        {
            runTask = Task.Run(RunMachineAsync);

            return await ReceiveAsync();
        }

        /// <summary>
        /// Starts the game as it was when it was saved to a file, instead of at its beginning (<see cref="StartAsync"/>). What it
        /// says about that is dropped.
        /// </summary>
        /// <returns>False if the file isn't a save of this game. Then this can't be used any more.</returns>
        public override async Task<bool> ContinueAsync(string savePath)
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
        public override string[] KeepUpperWindow() => io.KeepUpper();

        /// <summary>Puts the upper window back: the game goes on as if it was still there.</summary>
        public override void RestoreUpperWindow(IReadOnlyList<string> lines)
        {
            io.RestoreUpper(lines);

            UpperWindow = io.UpperLines();
        }

        protected override async Task<ZText> RunLineAsync(string line)
        {
            object? stack = StackField.GetValue(machine);
            ushort[] before = rooms.Snapshot();

            moves?.StartTurn();

            io.SupplyInput(line);

            return await ReceiveAsync(before, stack);
        }

        #region Memory

        // These read the VM's memory without synchronization, so they're only meaningful between commands, while
        // the game is waiting for input (that is, outside StartAsync and SendAsync).

        public int MemorySize => memory.Length;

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

        /// <summary>
        /// The text at an address. Null if it runs out of memory. Anything else there is read as if it was one, which makes no sense then.
        /// </summary>
        public string? ReadText(int address)
        {
            try
            {
                return address > 0 && address < memory.Length ? decodeString(address) : null;
            }
            catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException)
            {
                return null;
            }
        }

        #endregion

        /// <param name="before">The object tree's parents from before the command; null for the opening text.</param>
        /// <param name="stack">The VM's stack from before the command.</param>
        private async Task<ZText> ReceiveAsync(ushort[]? before = null, object? stack = null)
        {
            ZGameOutput output = await io.NextOutputAsync();

            // the file it was given can be damaged, or another game's
            bool isRestored = stack != null && !ReferenceEquals(stack, StackField.GetValue(machine));

            NoteFiles(io.SavedPath, isRestored ? io.RestorePath : null);

            InputMode = output.InputMode;
            UpperWindow = output.UpperWindow;

            moves?.EndTurn();

            ZText text = output.Text.WithoutPrompt();

            NoteRooms(text, before);

            if (Version <= 3)
            {
                text = MarkRoomHeadings(text);
            }

            return WithFileProblem(text);
        }

        /// <summary>
        /// Notices that the game starts over. The VM doesn't tell, but it clears the screen then, when no routine is running: the
        /// game does that from its routines only.
        /// </summary>
        private void NoteRestart() => WasRestarted |= ((ICollection)CallStackField.GetValue(machine)!).Count == 0;

        /// <summary>
        /// Shows the room headings in bold, as later games print them, and notes which rooms were only passed through. V1-3 games
        /// can't style text, so a heading is recognized from the game's state instead: by the name of the room the player is in, or
        /// was in during the turn.
        /// </summary>
        private ZText MarkRoomHeadings(ZText text)
        {
            ushort current = ReadGlobal(0);

            text = MarkRoomHeading(text, GetObjectName(current), out _);

            ushort[] entered = [.. moves!.RoomsEntered];
            List<PassedRoom> passed = [];

            foreach (ushort room in entered.Distinct())
            {
                if (room == 0 || room == current)
                {
                    continue;
                }

                string name = GetObjectName(room);

                text = MarkRoomHeading(text, name, out bool isNamed);

                // without its name, the player can't know that they were there
                if (isNamed)
                {
                    passed.Add(new PassedRoom(new ZLocation(room, name), moves.WalkedIntoFirst && room == entered[0]));
                }
            }

            roomsPassed = passed;

            return text;
        }

        /// <summary>
        /// Shows a room's heading in bold: a line that is its name, alone or followed by a comma (as in "Reservoir, in the magic boat").
        /// </summary>
        /// <param name="isNamed">Whether there was one.</param>
        private static ZText MarkRoomHeading(ZText text, string name, out bool isNamed)
        {
            isNamed = false;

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
                    isNamed = true;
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

        private async Task StopMachineAsync()
        {
            if (runTask == null)
            {
                return;
            }

            // a game waiting for input stops with an exception, which RunMachineAsync absorbs
            io.Abort();

            await runTask;
        }

        public override async ValueTask DisposeAsync()
        {
            await StopMachineAsync();

            GC.SuppressFinalize(this);
        }
    }
}
