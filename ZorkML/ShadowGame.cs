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
    public class ShadowGame : IAsyncDisposable
    {
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        /// <summary>How many key presses to give the copy to get past an opening that waits for them.</summary>
        private const int MaxOpeningKeys = 20;

        // ZLR has no public access to any of this. UndoState is its own snapshot of a running game, made for the
        // undo opcode: the memory the game can change, the stacks and the program counter.
        private static readonly FieldInfo MemoryField = Field("zmem");
        private static readonly FieldInfo StackField = Field("stack");
        private static readonly FieldInfo CallStackField = Field("callStack");
        private static readonly FieldInfo ProgramCounterField = Field("pc");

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

        private readonly string storyPath;
        private readonly bool canSave;

        private ZGame? copy;

        // for the copy's SAVE; otherwise null, so that it can't
        private string? savePath;

        // where the copy's code waits for an ordinary command. At any other prompt (a yes/no question, or what to do
        // after dying), "look" would be taken as the answer.
        private int commandPrompt;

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
        public async Task<string?> AskAsync(ZGame game, string command)
        {
            string? shown = await RunInCopyAsync(game, command);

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
        public async Task<bool> SaveAsync(ZGame game, string path)
        {
            savePath = path;

            try
            {
                return await RunInCopyAsync(game, "save") != null && copy is { WasSaved: true };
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
        public async Task<ParserCheck?> CheckAsync(ZGame game, string command)
        {
            if (string.IsNullOrEmpty(await RunInCopyAsync(game, "look")))
            {
                return null;
            }

            int understoodDepth = textDepth;

            string? shown = await RunInCopyAsync(game, command);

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
        public async Task<bool> IsAtCommandPromptAsync(ZGame game)
        {
            try
            {
                await GetCopyAsync();
            }
            catch (Exception)
            {
                // no telling without the copy: take it for the usual case
                await DiscardCopyAsync();

                return game.InputMode == ZInputMode.Line;
            }

            return game.InputMode == ZInputMode.Line && ProgramCounter(game) == commandPrompt;
        }

        /// <summary>
        /// Runs a command in the copy, and returns its own text, which can be empty. Null if it couldn't be run.
        /// </summary>
        /// <param name="room">The room to put the player in first, if not the one they're in (version 1-3 games only).</param>
        private async Task<string?> RunInCopyAsync(ZGame game, string command, ushort? room = null)
        {
            try
            {
                ZGame shadow = await GetCopyAsync();

                if (game.InputMode != ZInputMode.Line || ProgramCounter(game) != commandPrompt)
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
        /// A copy waiting for an ordinary command: the current one, unless its last command left it elsewhere, as
        /// when the player died in it.
        /// </summary>
        private async Task<ZGame> GetCopyAsync()
        {
            if (copy != null && copy.InputMode == ZInputMode.Line && ProgramCounter(copy) == commandPrompt)
            {
                return copy;
            }

            await DiscardCopyAsync();

            // it only tries things out: that mustn't save anything (but in SaveAsync), or ask the player for a file
            copy = new ZGame(storyPath, canSave) { AskForFile = request => Task.FromResult(request.IsSaving ? savePath : null) };

            await copy.StartAsync();

            for (int i = 0; i < MaxOpeningKeys && copy.InputMode == ZInputMode.Key; i++)
            {
                await copy.SendAsync(" ");
            }

            commandPrompt = ProgramCounter(copy);
            copy.KeepText = IsCommandsOwnText;

            return copy;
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

        private static void CopyState(ZGame from, ZGame to)
        {
            ZMachine source = from.Machine;
            ZMachine target = to.Machine;

            object state = SaveStateConstructor.Invoke(
            [
                MemoryField.GetValue(source), RomStartProperty.GetValue(source), StackField.GetValue(source),
                CallStackField.GetValue(source), ProgramCounterField.GetValue(source), (byte)0,
            ]);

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
