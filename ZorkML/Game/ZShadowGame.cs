using System.Collections;
using System.Reflection;
using ZLR.VM;
using ZLR.VM.Debugging;

namespace ZorkML
{
    /// <summary>Whether a game's parser understands a command, and if not, what it says about it.</summary>
    public record ParserCheck(bool Understood, string Complaint);

    /// <summary>
    /// Finds out what a command such as "look" or "inventory" would show right now, without sending it to the
    /// player's game: a second copy of the game is given the first one's state, and runs the command instead. No
    /// time passes in the player's game, and nothing happens in it.
    /// </summary>
    /// <remarks>
    /// Time does pass in the copy, so it also prints whatever is about to happen next, which the player can't know
    /// yet. That text is dropped. A game's main loop first carries out the command, then runs the clock; the call
    /// stack shows which of the main loop's calls each piece of text came from, and only the first one's text is
    /// kept. This relies on how games are written (Infocom's and Inform's both work this way), not on a rule of the
    /// Z-machine.
    /// </remarks>
    public class ShadowGame : IShadowGame
    {
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        /// <summary>The first version of the Z-machine that has undo.</summary>
        private const int UndoVersion = 5;

        /// <summary>What to try in the copy to see the player move.</summary>
        internal static readonly string[] Ways = ["n", "s", "e", "w", "ne", "nw", "se", "sw", "u", "d", "in", "out"];

        /// <summary>How often to try them all: the player can be locked up.</summary>
        internal const int MaxSearches = 3;

        /// <summary>No game knows it. A question answers it as it does "look", but a parser doesn't.</summary>
        private const string Nonsense = "qwzxv";

        /// <summary>How many key presses to give the copy to get past an opening that waits for them.</summary>
        private const int MaxOpeningKeys = 20;

        // ZLR has no public access to any of this. UndoState is its own snapshot of a running game, made for the
        // undo opcode: the memory the game can change, the stacks and the program counter.
        private static readonly FieldInfo MemoryField = Field("zmem");
        private static readonly FieldInfo StackField = Field("stack");
        private static readonly FieldInfo CallStackField = Field("callStack");
        private static readonly FieldInfo ProgramCounterField = Field("pc");

        private static readonly FieldInfo UndoStatesField = Field("undoStates");

        private static readonly PropertyInfo RomStartProperty =
            typeof(ZMachine).GetProperty("RomStart", Members)
            ?? throw new MissingMemberException(nameof(ZMachine), "RomStart");

        private static readonly MethodInfo SetTopFrameMethod =
            typeof(ZMachine).GetMethod("SetTopFrame", Members)
            ?? throw new MissingMethodException(nameof(ZMachine), "SetTopFrame");

        private static readonly Type UndoStateType =
            typeof(ZMachine).GetNestedType("UndoState", BindingFlags.NonPublic)
            ?? throw new MissingMemberException(nameof(ZMachine), "UndoState");

        private static readonly ConstructorInfo SaveStateConstructor = UndoStateType.GetConstructors(Members)[0];

        private static readonly MethodInfo RestoreStateMethod =
            UndoStateType.GetMethod("Restore", Members)
            ?? throw new MissingMethodException("UndoState", "Restore");

        /// <summary>The instruction that a game waits for a line in, with the values of its operands.</summary>
        private record InputInstruction(int Address, ushort[] Operands);

        private readonly string storyPath;
        private readonly bool canSave;

        private ZGame? copy;

        // for the copy's SAVE; otherwise null, so that it can't
        private string? savePath;

        // Where the game's code waits for an ordinary command, as far as is known. At any other prompt (a yes/no question, or what
        // to do after dying), "look" would be taken as the answer.
        private readonly HashSet<int> commandPrompts = [];

        // how often the player's room was looked for in vain
        private int searches;

        // the call stack when the command was sent, and the main loop's call that printed the text being kept
        private object[] waitingFrames = [];
        private int? keptCall;
        private bool hasText;

        // the fewest of the waiting routines that were still running when any text was printed
        private int textDepth;

        /// <param name="storyPath">The story file the player's game is running.</param>
        /// <param name="canSave">Whether <see cref="SaveAsync"/> is going to be used.</param>
        public ShadowGame(string storyPath, bool canSave = false)
        {
            this.storyPath = storyPath;
            this.canSave = canSave;
        }

        /// <summary>
        /// The text the game would show for a command if the player typed it now. Null if there's no telling: the
        /// game isn't waiting for an ordinary command, or the copy failed.
        /// </summary>
        /// <param name="game">The player's game, which must be waiting for input. It isn't changed.</param>
        public async Task<string?> AskAsync(IGame game, string command)
        {
            string? shown = await RunInCopyAsync((ZGame)game, command);

            return string.IsNullOrEmpty(shown) ? null : shown;
        }

        /// <summary>
        /// What "look" would show if the player were in another room, for version 1-3 games. Null if there's no telling, as
        /// for <see cref="AskAsync"/>.
        /// </summary>
        public async Task<string?> LookInAsync(ZGame game, ushort room)
        {
            string? shown = await RunInCopyAsync(game, "look", room);

            return string.IsNullOrEmpty(shown) ? null : shown;
        }

        /// <summary>
        /// Saves the player's game to a file, with the game's own SAVE command, without the game knowing. False if it couldn't be
        /// done, as for <see cref="AskAsync"/>.
        /// </summary>
        public async Task<bool> SaveAsync(IGame game, string path)
        {
            savePath = path;

            try
            {
                return await RunInCopyAsync((ZGame)game, "save") != null && copy is { WasSaved: true };
            }
            finally
            {
                savePath = null;
            }
        }

        /// <summary>
        /// Whether the game's parser would understand a command, without saying what the command would do. Null if
        /// there's no telling, as for <see cref="AskAsync"/>.
        /// </summary>
        /// <remarks>
        /// The parser is the part of the main loop that was waiting for the command, and it prints its complaints
        /// itself, while a command it understands is carried out after it's done. "look" shows which is which: it's
        /// always understood. The parser can also print a note about a command it does understand, such as which
        /// object it takes it to mean, so text from after the parser is what counts.
        /// </remarks>
        public async Task<ParserCheck?> CheckAsync(IGame game, string command)
        {
            if (string.IsNullOrEmpty(await RunInCopyAsync((ZGame)game, "look")))
            {
                return null;
            }

            int understoodDepth = textDepth;

            string? shown = await RunInCopyAsync((ZGame)game, command);

            if (shown == null)
            {
                return null;
            }

            bool understood = shown.Length == 0 || textDepth <= understoodDepth;

            return new ParserCheck(understood, understood ? "" : shown);
        }

        /// <summary>
        /// Whether the game is waiting for an ordinary command, rather than for a key or an answer to a question of
        /// its own, such as whether to quit.
        /// </summary>
        public async Task<bool> IsAtCommandPromptAsync(IGame game)
        {
            if (game.InputMode != ZInputMode.Line)
            {
                return false;
            }

            int prompt = ProgramCounter((ZGame)game);

            if (commandPrompts.Contains(prompt))
            {
                return true;
            }

            try
            {
                if (!await IsCommandPromptAsync((ZGame)game))
                {
                    return false;
                }
            }
            catch (Exception)
            {
                // no telling without the copy: take it for the usual case
                await DiscardCopyAsync();

                return true;
            }

            commandPrompts.Add(prompt);

            return true;
        }

        /// <summary>
        /// Finds out whether the game waits for a command, by trying two lines in the copy: the answer to a question of the game's
        /// own is wrong in the same way whether it's "look" or nonsense.
        /// </summary>
        private async Task<bool> IsCommandPromptAsync(ZGame game)
        {
            // a copy of these can't be put at another prompt than the first one, which is hardly ever a question
            if (game.Version < UndoVersion)
            {
                return await GetCopyAsync(game) != null;
            }

            string? description = await TryLineAsync(game, "look");

            return !string.IsNullOrEmpty(description) && description != await TryLineAsync(game, Nonsense);
        }

        /// <summary>
        /// Has the game know which room the player is in, if it doesn't. That can take a move (<see cref="ZGame.Location"/>), so one
        /// is made in the copy. Only the room itself is noted, not where the move led to.
        /// </summary>
        public async Task LocateAsync(IGame game)
        {
            if (game.Location != null || ((ZGame)game).Version < UndoVersion || searches == MaxSearches || !await IsAtCommandPromptAsync(game))
            {
                return;
            }

            try
            {
                if (!await FindRoomAsync(game, async (line, known) => await TryMoveAsync((ZGame)game, line, known)))
                {
                    searches++;
                }
            }
            catch (Exception)
            {
                // then the player's own first move shows it
                await DiscardCopyAsync();
            }
        }

        /// <summary>Finds the player's room with moves in a copy.</summary>
        /// <param name="tryMoveAsync">Returns the copy after a line for which it knows as much about the rooms as it's given. Null if there's no
        /// copy.</param>
        /// <returns>False if the player couldn't be moved.</returns>
        internal static async Task<bool> FindRoomAsync(IGame game, Func<string, KeptRooms, Task<IGame?>> tryMoveAsync)
        {
            KeptRooms known = game.KeepRooms();

            string? heading = known.Heading ?? (await tryMoveAsync("look", known))?.KeepRooms().Heading;

            // the game hasn't said where the player is either
            if (heading == null)
            {
                return true;
            }

            known = known with { Heading = heading };

            foreach (string way in Ways)
            {
                if (await tryMoveAsync(way, known) is not { LocationBefore: ZLocation room } moved)
                {
                    continue;
                }

                Dictionary<ushort, string> names = new(known.Names ?? []) { [room.Id] = heading };

                game.RestoreRooms(moved.KeepRooms() with { Heading = heading, Names = names });

                return true;
            }

            return false;
        }

        /// <summary>
        /// Finds the way back of a way that the player has just found, for the map: it isn't always the opposite direction. All
        /// directions are tried in the copy, until one leads back. The others aren't noted: they're for the player to find.
        /// </summary>
        public async Task LinkBackAsync(IGame game, GameMap map)
        {
            if (map.NewWay is not GameMap.OpenWay way || game.Location?.Id != way.Room || !await IsAtCommandPromptAsync(game))
            {
                return;
            }

            try
            {
                await LinkBackAsync(game, map, way, async (line, known) => await TryMoveAsync((ZGame)game, line, known));
            }
            catch (Exception)
            {
                // the map still has its guess
                await DiscardCopyAsync();
            }
        }

        /// <summary>Finds the way back with moves in a copy, and puts it on the map.</summary>
        /// <param name="tryMoveAsync">As for <see cref="FindRoomAsync"/>.</param>
        internal static async Task LinkBackAsync(IGame game, GameMap map, GameMap.OpenWay way,
            Func<string, KeptRooms, Task<IGame?>> tryMoveAsync)
        {
            KeptRooms known = game.KeepRooms();

            IEnumerable<string> commands = way.Guess == null ? Ways : Ways.Prepend(way.Guess).Distinct();

            foreach (string command in commands)
            {
                if (await tryMoveAsync(command, known) is not IGame moved)
                {
                    return;
                }

                if (moved.InputMode == ZInputMode.Line && moved.Location?.Id == way.Back)
                {
                    map.LinkBack(way, command);

                    return;
                }
            }

            map.LinkBack(way, null);
        }

        public async Task FindExitsAsync(IGame game, GameMap map)
        {
            if (game.Location is not ZLocation room || !map.NeedsExits(room) || await AskAsync(game, "look") is not string description)
            {
                return;
            }

            try
            {
                await FindExitsAsync(game, map, room, description, async (line, known) => await TryMoveAsync((ZGame)game, line, known));
            }
            catch (Exception)
            {
                // then the map doesn't show any
                await DiscardCopyAsync();
            }
        }

        /// <summary>Tries out the directions that a room's description mentions, and puts those that lead somewhere on the map.</summary>
        /// <param name="tryMoveAsync">As for <see cref="FindRoomAsync"/>.</param>
        internal static async Task FindExitsAsync(IGame game, GameMap map, ZLocation room, string description,
            Func<string, KeptRooms, Task<IGame?>> tryMoveAsync)
        {
            KeptRooms known = game.KeepRooms();
            HashSet<string> mentioned = ExitWords.FindIn(description);
            List<string> working = [];

            foreach (string direction in mentioned)
            {
                if (await tryMoveAsync(GameMap.Abbreviate(direction), known) is not IGame moved)
                {
                    return;
                }

                // not one that ends the game
                if (moved.InputMode == ZInputMode.Line && moved.Location is ZLocation other && other.Id != room.Id)
                {
                    working.Add(direction);
                }
            }

            map.NoteExits(room, mentioned, working);
        }

        /// <summary>The copy, after a line for which it knows as much about the rooms as the game. Null if there's no copy.</summary>
        private async Task<ZGame?> TryMoveAsync(ZGame game, string line, KeptRooms rooms)
        {
            if (await GetCopyAsync(game) is not ZGame shadow)
            {
                return null;
            }

            CopyState(game, shadow);

            shadow.KeepText = null;
            shadow.RestoreRooms(rooms);
            shadow.RestoreUpperWindow(game.KeepUpperWindow());

            await shadow.SendAsync(line);

            return shadow;
        }

        /// <summary>
        /// All that the copy prints for a line. Null if the game doesn't wait at the same place again after it.
        /// </summary>
        private async Task<string?> TryLineAsync(ZGame game, string line)
        {
            if (await GetCopyAsync(game) is not ZGame shadow)
            {
                return null;
            }

            CopyState(game, shadow);

            shadow.KeepText = null;

            ZText text = await shadow.SendAsync(line);

            return IsAtSamePrompt(shadow, game) ? text.Text.Trim() : null;
        }

        /// <summary>
        /// Runs a command in the copy, and returns its own text, which can be empty. Null if it couldn't be run.
        /// </summary>
        /// <param name="room">The room to put the player in first, if not the one they're in (version 1-3 games only).</param>
        private async Task<string?> RunInCopyAsync(ZGame game, string command, ushort? room = null)
        {
            try
            {
                if (!await IsAtCommandPromptAsync(game) || await GetCopyAsync(game) is not ZGame shadow)
                {
                    return null;
                }

                CopyState(game, shadow);

                if (room is ushort elsewhere)
                {
                    // global 0 is the player's location
                    byte[] memory = (byte[])MemoryField.GetValue(shadow.Machine)!;
                    int location = shadow.ReadWord(0x0C);

                    memory[location] = (byte)(elsewhere >> 8);
                    memory[location + 1] = (byte)elsewhere;
                }

                waitingFrames = Frames(shadow);
                shadow.KeepText = IsCommandsOwnText;
                keptCall = null;
                hasText = false;
                textDepth = int.MaxValue;

                ZText text = await shadow.SendAsync(command);

                return text.Text.Trim();
            }
            catch (Exception)
            {
                // the copy is only a helper: whatever went wrong in it, the player's game goes on without it
                await DiscardCopyAsync();

                return null;
            }
        }

        /// <summary>
        /// A copy waiting for input at the same place as the game: the current one, unless its last command left it elsewhere, as
        /// when the player died in it. Null if there's no getting one there.
        /// </summary>
        private async Task<ZGame?> GetCopyAsync(ZGame game)
        {
            if (copy != null && IsAtSamePrompt(copy, game))
            {
                return copy;
            }

            await DiscardCopyAsync();

            // it only tries things out: that mustn't save anything (but in SaveAsync), or ask the player for a file
            copy = new ZGame(storyPath, canSave) { AskForFile = request => Task.FromResult(request.IsSaving ? savePath : null) };

            if (FindInputInstruction(game) is InputInstruction instruction)
            {
                StartAtInput(copy, game, instruction.Address);
            }

            await copy.StartAsync();

            for (int i = 0; i < MaxOpeningKeys && copy.InputMode == ZInputMode.Key; i++)
            {
                await copy.SendAsync(" ");
            }

            return IsAtSamePrompt(copy, game) ? copy : null;
        }

        private static bool IsAtSamePrompt(ZGame copy, ZGame game)
        {
            if (copy.InputMode != ZInputMode.Line || game.InputMode != ZInputMode.Line || ProgramCounter(copy) != ProgramCounter(game))
            {
                return false;
            }

            // The copy has read its operands already. A game can use the same instruction with another place for the line.
            ushort[]? operands = FindInputInstruction(copy)?.Operands;
            ushort[]? gameOperands = FindInputInstruction(game)?.Operands;

            return operands == null || gameOperands == null || operands.SequenceEqual(gameOperands);
        }

        /// <summary>
        /// Makes the copy start where the game waits for a line, instead of at its beginning: with an "undo" that goes back to the
        /// game's state, and on to the instruction that reads the line.
        /// </summary>
        private static void StartAtInput(ZGame copy, ZGame game, int instruction)
        {
            const int address = 0x40;

            // "restore_undo", with its result on the stack, and "quit". They're written over other data just after the header, all of
            // which comes back with the state.
            byte[] instructions = [0xBE, 0x0A, 0xFF, 0x00, 0xBA];
            byte[] memory = (byte[])MemoryField.GetValue(copy.Machine)!;

            instructions.CopyTo(memory, address);

            memory[0x06] = address >> 8;
            memory[0x07] = address & 0xFF;

            ((IList)UndoStatesField.GetValue(copy.Machine)!).Add(TakeState(game, instruction));
        }

        /// <summary>
        /// The instruction that the game waits for a line in. The program counter is after it already, so it's the one that ends
        /// there. Null if there's none that could be run again, always before version 5, which has no undo.
        /// </summary>
        private static InputInstruction? FindInputInstruction(ZGame game)
        {
            const int read = 0xE4;
            const int maxOperandBytes = 8;

            if (game.Version < UndoVersion || game.InputMode != ZInputMode.Line)
            {
                return null;
            }

            int end = ProgramCounter(game);

            // the instruction, a byte with the types of its operands, those, and where the result goes
            for (int length = 1; length <= maxOperandBytes; length++)
            {
                int start = end - length - 3;

                if (game.ReadByte(start) == read && ReadOperands(game, start + 1, length) is ushort[] operands)
                {
                    return new InputInstruction(start, operands);
                }
            }

            return null;
        }

        /// <summary>
        /// The values of an instruction's operands. Null if they don't take that many bytes, or if one of them comes from the
        /// stack: it's gone from there.
        /// </summary>
        /// <param name="types">The address of the byte with their types, two bits each.</param>
        private static ushort[]? ReadOperands(ZGame game, int types, int length)
        {
            const int none = 3;

            List<ushort> operands = [];
            int address = types + 1;

            for (int shift = 6; shift >= 0; shift -= 2)
            {
                int type = (game.ReadByte(types) >> shift) & 3;

                if (type == none)
                {
                    break;
                }

                if (type == 0)
                {
                    operands.Add(game.ReadWord(address));
                    address += 2;

                    continue;
                }

                byte value = game.ReadByte(address);
                address++;

                if (type == 1)
                {
                    operands.Add(value);
                }
                else if (ReadVariable(game, value) is ushort variable)
                {
                    operands.Add(variable);
                }
                else
                {
                    return null;
                }
            }

            return address - types - 1 == length ? [.. operands] : null;
        }

        /// <summary>A variable by its number in the code: a local one up to 15, then the globals. Null for 0, the stack.</summary>
        private static ushort? ReadVariable(ZGame game, byte number)
        {
            if (number >= 0x10)
            {
                return game.ReadGlobal(number - 0x10);
            }

            short[] locals = Frames(game) is [.., ICallFrame frame] ? frame.Locals : [];

            return number >= 1 && number <= locals.Length ? (ushort)locals[number - 1] : null;
        }

        private async Task DiscardCopyAsync()
        {
            ZGame? old = copy;
            copy = null;

            if (old != null)
            {
                await old.DisposeAsync();
            }
        }

        /// <param name="address">Where the game goes on when the state is restored.</param>
        private static object TakeState(ZGame game, int address)
        {
            ZMachine machine = game.Machine;

            return SaveStateConstructor.Invoke(
            [
                MemoryField.GetValue(machine), RomStartProperty.GetValue(machine), StackField.GetValue(machine),
                CallStackField.GetValue(machine), address, (byte)0,
            ]);
        }

        private static void CopyState(ZGame from, ZGame to)
        {
            ZMachine target = to.Machine;

            object state = TakeState(from, ProgramCounter(from));

            // the last two are out parameters, the program counter and an undo result. The copy doesn't need them: it's
            // waiting at the same instruction already.
            object?[] restoreArguments =
            [
                MemoryField.GetValue(target), StackField.GetValue(target), CallStackField.GetValue(target), null, null,
            ];

            RestoreStateMethod.Invoke(state, restoreArguments);
            SetTopFrameMethod.Invoke(target, null);
        }

        /// <summary>
        /// Whether text the copy is printing comes from the command itself: from the first of the main loop's calls
        /// to print anything but white space.
        /// </summary>
        private bool IsCommandsOwnText(string text)
        {
            (int call, int depth) = MainLoopCall();
            bool isBlank = string.IsNullOrWhiteSpace(text);

            // the prompt for the next command comes from the main loop whatever happened to this one
            if (!isBlank && text.Trim() != ">")
            {
                textDepth = Math.Min(textDepth, depth);
            }

            if (call != keptCall)
            {
                if (hasText)
                {
                    return false;
                }

                keptCall = call;
            }

            hasText |= !isBlank;

            return true;
        }

        /// <summary>
        /// Identifies the main loop's call that the copy is in, by its return address. The main loop is the innermost
        /// routine that was running when the command was sent and still is. Zero when it's printing by itself. The depth
        /// is how many such routines there are.
        /// </summary>
        private (int Call, int Depth) MainLoopCall()
        {
            object[] frames = Frames(copy!);
            int shared = 0;

            while (shared < frames.Length && shared < waitingFrames.Length &&
                   ReferenceEquals(frames[shared], waitingFrames[shared]))
            {
                shared++;
            }

            return (shared < frames.Length ? ((ICallFrame)frames[shared]).ReturnPC : 0, shared);
        }

        // the call stack, outermost routine first
        private static object[] Frames(ZGame game) =>
            ((IEnumerable)CallStackField.GetValue(game.Machine)!).Cast<object>().Reverse().ToArray();

        private static int ProgramCounter(ZGame game) => (int)ProgramCounterField.GetValue(game.Machine)!;

        private static FieldInfo Field(string name) =>
            typeof(ZMachine).GetField(name, Members) ?? throw new MissingFieldException(nameof(ZMachine), name);

        public async ValueTask DisposeAsync()
        {
            await DiscardCopyAsync();

            GC.SuppressFinalize(this);
        }
    }
}
