using System.Text;
using GLR;

namespace ZorkML
{
    /// <summary>
    /// Tries out commands for a Glulx game in a copy of it, as <see cref="ZShadowGame"/> does for the Z-machine, and keeps the player's
    /// place.
    /// </summary>
    /// <remarks>
    /// This goes by the functions that are running when text is printed. The main loop is the innermost one that was running when the
    /// command was sent and still is. It first calls the parser, which waits for the line and prints its complaints, then has the
    /// command carried out, and then lets time pass. So the command's own text is that of the first of its calls that prints anything.
    /// Games by Inform 6 and 7 both work this way.
    /// </remarks>
    public class GlrShadowGame : ShadowGameBase
    {
        private GlrGame? copy;

        /// <summary>Where in its code the game waits, and where the functions that are running go on.</summary>
        protected override string PromptOf(IGame game)
        {
            if (game.InputMode != ZInputMode.Line)
            {
                return "";
            }

            GlulxMachine machine = ((GlrGame)game).Machine;
            IEnumerable<uint> places = machine.GetCalls().Select(call => call.ReturnAddress);

            return string.Join(' ', places.Append(machine.ProgramCounter));
        }

        protected override async Task<string?> TryLineAsync(IGame game, string line)
        {
            Reply? reply = await RunAsync(game, line);

            return PromptOf(copy!) == PromptOf(game) ? reply?.Text : null;
        }

        protected override async Task<IGame?> TryMoveAsync(IGame game, string line, KeptRooms known)
        {
            GlrGame shadow = CopyOf((GlrGame)game);

            shadow.SetTo(((GlrGame)game).Capture(), known);

            await shadow.SendAsync(line);

            return shadow;
        }

        protected override async Task<Reply?> RunAsync(IGame game, string command)
        {
            GlrGame shadow = CopyOf((GlrGame)game);
            GlulxMachine machine = shadow.Machine;

            StringBuilder text = new();
            GlulxCall? kept = null;
            int depth = 0;
            int leastDepth = int.MaxValue;
            bool isOver = false;

            void Note(GlkWindow window, uint character)
            {
                Rune rune = Rune.IsValid(character) ? new Rune(character) : Rune.ReplacementChar;
                bool isBlank = Rune.IsWhiteSpace(rune);

                // the player's own line, and what comes before any text
                if (window.Style == GlkStyle.Input || (isBlank && kept == null))
                {
                    return;
                }

                List<GlulxCall> calls = machine.GetCalls();
                int waiting = calls.TakeWhile(call => !call.IsNew).Count();

                // no call, if the main loop prints it by itself
                GlulxCall call = waiting < calls.Count ? calls[waiting] : default;

                if (kept == null)
                {
                    kept = call;
                    depth = waiting;
                }

                if (!isBlank)
                {
                    leastDepth = Math.Min(leastDepth, waiting);

                    // once something else has printed, the rest is about what happens next
                    isOver |= call != kept || waiting != depth;
                }

                if (!isOver)
                {
                    text.Append(rune);
                }
            }

            shadow.SetTo(((GlrGame)game).Capture(), game.KeepRooms());

            machine.TracesCalls = true;
            machine.Glk.TextPrinted = Note;

            try
            {
                await shadow.SendAsync(command);
            }
            finally
            {
                machine.TracesCalls = false;
                machine.Glk.TextPrinted = null;
            }

            string shown = ZText.Plain(text.ToString()).WithoutPrompt().Text.Trim();

            return new Reply(shown, depth, leastDepth);
        }

        /// <summary>Keeps the place wherever the game waits for input, also in a menu.</summary>
        /// <exception cref="IOException">The file can't be written.</exception>
        /// <exception cref="UnauthorizedAccessException">The file can't be written.</exception>
        public override async Task<bool> SaveAsync(IGame game, string path)
        {
            if (game.IsFinished)
            {
                return false;
            }

            await Task.Run(() => SaveFile.Create(path, SaveFile.StateSection, ((GlrGame)game).KeepState()));

            return true;
        }

        private GlrGame CopyOf(GlrGame game) => copy ??= game.Copy();

        protected override ValueTask DiscardCopyAsync()
        {
            copy = null;

            return ValueTask.CompletedTask;
        }
    }
}
