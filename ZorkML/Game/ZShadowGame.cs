using System.Collections;
using System.Reflection;
using ZLR.VM;
using ZLR.VM.Debugging;

namespace ZorkML
{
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
    public class ZShadowGame : ShadowGameBase
    {
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        /// <summary>The first version of the Z-machine that has undo.</summary>
        private const int UndoVersion = 5;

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
        internal record InputInstruction(int Address, ushort[] Operands);

        /// <summary>Where a game waits for input.</summary>
        /// <param name="Instruction">Null if it isn't known.</param>
        internal record Prompt(ZInputMode Mode, int ProgramCounter, InputInstruction? Instruction);

        private readonly string storyPath;
        private readonly bool canSave;

        private ZGame? copy;

        // for the copy's SAVE; otherwise null, so that it can't
        private string? savePath;

        // the call stack when the command was sent, and the main loop's call that printed the text being kept
        private object[] waitingFrames = [];
        private int? keptCall;
        private bool hasText;

        // the fewest of the waiting routines that were still running when any text was printed
        private int textDepth;

        /// <param name="storyPath">The story file the player's game is running.</param>
        /// <param name="canSave">Whether <see cref="SaveAsync"/> is going to be used.</param>
        public ZShadowGame(string storyPath, bool canSave = false)
        {
            this.storyPath = storyPath;
            this.canSave = canSave;
        }

        /// <summary>
        /// What "look" would show if the player were in another room, for version 1-3 games. Null if there's no telling, as
        /// for <see cref="ShadowGameBase.AskAsync"/>.
        /// </summary>
        public async Task<string?> LookInAsync(ZGame game, ushort room)
        {
            string? shown = (await InCopyAsync(game, () => RunAsync(game, "look", room)))?.Text;

            return string.IsNullOrEmpty(shown) ? null : shown;
        }

        /// <summary>
        /// Saves the player's game to a file, with the game's own SAVE command, without the game knowing. False if it couldn't be
        /// done, as for <see cref="ShadowGameBase.AskAsync"/>.
        /// </summary>
        public override async Task<bool> SaveAsync(IGame game, string path)
        {
            savePath = path;

            try
            {
                return await InCopyAsync(game, () => RunAsync(game, "save")) != null && copy is { WasSaved: true };
            }
            finally
            {
                savePath = null;
            }
        }

        /// <remarks>Without undo, a copy can't take over the game's state at just any place in the code.</remarks>
        protected override bool CanFindRoom(IGame game) => ((ZGame)game).Version >= UndoVersion;

        protected override string PromptOf(IGame game) => $"{ProgramCounter((ZGame)game)}";

        protected override async Task<bool> IsCommandPromptAsync(IGame game)
        {
            // a copy of these can't be put at another prompt than the first one, which is hardly ever a question
            if (((ZGame)game).Version < UndoVersion)
            {
                return await GetCopyAsync((ZGame)game) != null;
            }

            return await base.IsCommandPromptAsync(game);
        }

        protected override Task<Reply?> RunAsync(IGame game, string command) => RunAsync((ZGame)game, command, room: null);

        /// <param name="room">The room to put the player in first, if not the one they're in (version 1-3 games only).</param>
        private async Task<Reply?> RunAsync(ZGame game, string command, ushort? room)
        {
            if (await GetCopyAsync(game) is not ZGame shadow)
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

            return new Reply(text.Text.Trim(), textDepth, textDepth);
        }

        protected override async Task<string?> TryLineAsync(IGame game, string line)
        {
            if (await GetCopyAsync((ZGame)game) is not ZGame shadow)
            {
                return null;
            }

            CopyState((ZGame)game, shadow);

            shadow.KeepText = null;

            ZText text = await shadow.SendAsync(line);

            return IsAtPrompt(shadow, PromptAt((ZGame)game)) ? text.Text.Trim() : null;
        }

        protected override async Task<IGame?> TryMoveAsync(IGame game, string line, KeptRooms known)
        {
            if (await GetCopyAsync((ZGame)game) is not ZGame shadow)
            {
                return null;
            }

            CopyState((ZGame)game, shadow);

            shadow.KeepText = null;
            shadow.RestoreRooms(known);
            shadow.RestoreUpperWindow(game.KeepUpperWindow());

            await shadow.SendAsync(line);

            return shadow;
        }

        /// <summary>
        /// A copy waiting for input at the same place as the game: the current one, unless its last command left it elsewhere, as
        /// when the player died in it. Null if there's no getting one there.
        /// </summary>
        private async Task<ZGame?> GetCopyAsync(ZGame game)
        {
            Prompt prompt = PromptAt(game);

            if (copy != null && IsAtPrompt(copy, prompt))
            {
                return copy;
            }

            await DiscardCopyAsync();

            // it only tries things out: that mustn't save anything (but in SaveAsync), or ask the player for a file
            copy = new ZGame(storyPath, canSave) { AskForFile = request => Task.FromResult(request.IsSaving ? savePath : null) };

            return await StartAtPromptAsync(copy, prompt, TakeState(game)) ? copy : null;
        }

        /// <summary>
        /// Starts a new copy, and gets it to wait where a game did. Before version 5, that's only possible for the first line that the
        /// game asks for.
        /// </summary>
        /// <param name="state">From the game at that prompt. The copy may not have it yet after this (<see cref="SetState"/>).</param>
        internal static async Task<bool> StartAtPromptAsync(ZGame copy, Prompt prompt, object state)
        {
            if (prompt.Instruction != null)
            {
                StartAtInput(copy, state);
            }

            await copy.StartAsync();

            for (int i = 0; i < MaxOpeningKeys && copy.InputMode == ZInputMode.Key; i++)
            {
                await copy.SendAsync(" ");
            }

            return IsAtPrompt(copy, prompt);
        }

        internal static Prompt PromptAt(ZGame game) => new(game.InputMode, ProgramCounter(game), FindInputInstruction(game));

        internal static bool IsAtPrompt(ZGame copy, Prompt prompt)
        {
            if (copy.InputMode != ZInputMode.Line || prompt.Mode != ZInputMode.Line || ProgramCounter(copy) != prompt.ProgramCounter)
            {
                return false;
            }

            // The copy has read its operands already. A game can use the same instruction with another place for the line.
            ushort[]? operands = FindInputInstruction(copy)?.Operands;
            ushort[]? gameOperands = prompt.Instruction?.Operands;

            return operands == null || gameOperands == null || operands.SequenceEqual(gameOperands);
        }

        /// <summary>
        /// Makes the copy start where the game waits for a line, instead of at its beginning: with an "undo" that goes back to the
        /// game's state, and on to the instruction that reads the line.
        /// </summary>
        private static void StartAtInput(ZGame copy, object state)
        {
            const int address = 0x40;

            // "restore_undo", with its result on the stack, and "quit". They're written over other data just after the header, all of
            // which comes back with the state.
            byte[] instructions = [0xBE, 0x0A, 0xFF, 0x00, 0xBA];
            byte[] memory = (byte[])MemoryField.GetValue(copy.Machine)!;

            instructions.CopyTo(memory, address);

            memory[0x06] = address >> 8;
            memory[0x07] = address & 0xFF;

            UndoStatesOf(copy).Add(state);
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

        protected override async ValueTask DiscardCopyAsync()
        {
            ZGame? old = copy;
            copy = null;

            if (old != null)
            {
                await old.DisposeAsync();
            }
        }

        /// <summary>
        /// What the game is like now. When ZLR restores it, the game goes on with the instruction that reads the line, if that's known.
        /// Only to be restored once: the calls in it are then the machine's own.
        /// </summary>
        internal static object TakeState(ZGame game)
        {
            ZMachine machine = game.Machine;
            int address = FindInputInstruction(game)?.Address ?? ProgramCounter(game);

            return SaveStateConstructor.Invoke(
            [
                MemoryField.GetValue(machine), RomStartProperty.GetValue(machine), StackField.GetValue(machine),
                CallStackField.GetValue(machine), address, (byte)0,
            ]);
        }

        private static void CopyState(ZGame from, ZGame to) => SetState(to, TakeState(from));

        /// <summary>Gives a game a state from <see cref="TakeState"/>. It must be waiting at the same prompt already.</summary>
        internal static void SetState(ZGame game, object state)
        {
            ZMachine target = game.Machine;

            // the last two are out parameters, the program counter and an undo result, which aren't needed at the same prompt
            object?[] restoreArguments =
            [
                MemoryField.GetValue(target), StackField.GetValue(target), CallStackField.GetValue(target), null, null,
            ];

            RestoreStateMethod.Invoke(state, restoreArguments);
            SetTopFrameMethod.Invoke(target, null);
        }

        private static IList UndoStatesOf(ZGame game) => (IList)UndoStatesField.GetValue(game.Machine)!;

        /// <summary>The states that the game itself has kept, for its own undo.</summary>
        internal static object[] KeepUndoStates(ZGame game) => [.. UndoStatesOf(game).Cast<object>()];

        internal static void RestoreUndoStates(ZGame game, object[] kept)
        {
            IList states = UndoStatesOf(game);

            states.Clear();

            foreach (object state in kept)
            {
                states.Add(state);
            }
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

    }
}
