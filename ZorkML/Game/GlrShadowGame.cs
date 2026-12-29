using System.Text;
using GLR;

namespace ZorkML
{
    /// <summary>
    /// Tries out commands for a Glulx game in a copy of it, as <see cref="ShadowGame"/> does for the Z-machine, and keeps the player's
    /// place.
    /// </summary>
    /// <remarks>
    /// This goes by the functions that are running when text is printed. The main loop is the innermost one that was running when the
    /// command was sent and still is. It first calls the parser, which waits for the line and prints its complaints, then has the
    /// command carried out, and then lets time pass. So the command's own text is that of the first of its calls that prints anything.
    /// Games by Inform 6 and 7 both work this way.
    /// </remarks>
    public class GlrShadowGame : IShadowGame
    {
        /// <summary>No game knows it. A question answers it as it does "look", but a parser doesn't.</summary>
        private const string Nonsense = "qwzxv";

        private GlrGame? copy;

        // where the game waits for an ordinary command, as far as is known (PromptOf)
        private readonly HashSet<string> commandPrompts = [];

        // how often the player's room was looked for in vain
        private int searches;

        /// <summary>What a command printed itself.</summary>
        /// <param name="Depth">How many of the functions that waited for it were still running when it started to print.</param>
        /// <param name="LeastDepth">The fewest of them that were still running when anything was printed, also after it.</param>
        private record Reply(string Text, int Depth, int LeastDepth);

        public async Task<string?> AskAsync(IGame game, string command)
        {
            string? shown = (await RunInCopyAsync((GlrGame)game, command))?.Text;

            return string.IsNullOrEmpty(shown) ? null : shown;
        }

        /// <remarks>
        /// "look" is always understood, and shows how much of the parser is still running then. The parser can also print a note about
        /// a command that it does understand, so any text from after it counts.
        /// </remarks>
        public async Task<ParserCheck?> CheckAsync(IGame game, string command)
        {
            if (await RunInCopyAsync((GlrGame)game, "look") is not { Text.Length: > 0 } look ||
                await RunInCopyAsync((GlrGame)game, command) is not Reply reply)
            {
                return null;
            }

            bool understood = reply.Text.Length == 0 || reply.LeastDepth <= look.Depth;

            return new ParserCheck(understood, understood ? "" : reply.Text);
        }

        public async Task<bool> IsAtCommandPromptAsync(IGame game)
        {
            if (game.InputMode != ZInputMode.Line)
            {
                return false;
            }

            string prompt = PromptOf((GlrGame)game);

            if (commandPrompts.Contains(prompt))
            {
                return true;
            }

            try
            {
                if (!await IsCommandPromptAsync((GlrGame)game, prompt))
                {
                    return false;
                }
            }
            catch (Exception)
            {
                // no telling without the copy: take it for the usual case
                copy = null;

                return true;
            }

            commandPrompts.Add(prompt);

            return true;
        }

        /// <summary>Finds out whether the game waits for a command, by trying two lines in the copy.</summary>
        private async Task<bool> IsCommandPromptAsync(GlrGame game, string prompt)
        {
            Reply look = await TryLineAsync(game, "look");

            if (look.Text.Length == 0 || PromptOf(copy!) != prompt)
            {
                return false;
            }

            Reply nonsense = await TryLineAsync(game, Nonsense);

            return look.Text != nonsense.Text;
        }

        /// <summary>Which of its prompts a game is at: where in its code it waits, and where the functions that are running go on.</summary>
        private static string PromptOf(GlrGame game)
        {
            if (game.InputMode != ZInputMode.Line)
            {
                return "";
            }

            IEnumerable<uint> places = game.Machine.GetCalls().Select(call => call.ReturnAddress);

            return string.Join(' ', places.Append(game.Machine.ProgramCounter));
        }

        /// <summary>Runs a command in the copy. Null if the game doesn't wait for one, or if it failed.</summary>
        private async Task<Reply?> RunInCopyAsync(GlrGame game, string command)
        {
            if (!await IsAtCommandPromptAsync(game))
            {
                return null;
            }

            try
            {
                return await TryLineAsync(game, command);
            }
            catch (Exception)
            {
                // the copy is only a helper: whatever went wrong in it, the player's game goes on without it
                copy = null;

                return null;
            }
        }

        /// <summary>Sends a line to the copy, and finds out what of the text is the command's own.</summary>
        private async Task<Reply> TryLineAsync(GlrGame game, string line)
        {
            GlrGame shadow = copy ??= game.Copy();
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

            shadow.SetTo(game.Capture(), game.KeepRooms());

            machine.TracesCalls = true;
            machine.Glk.TextPrinted = Note;

            try
            {
                await shadow.SendAsync(line);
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
        public async Task<bool> SaveAsync(IGame game, string path)
        {
            if (game.IsFinished)
            {
                return false;
            }

            await Task.Run(() => SaveFile.Create(path, SaveFile.StateSection, ((GlrGame)game).KeepState()));

            return true;
        }

        public async Task LocateAsync(IGame game)
        {
            if (game.Location != null || searches == ShadowGame.MaxSearches || !await IsAtCommandPromptAsync(game))
            {
                return;
            }

            try
            {
                if (!await ShadowGame.FindRoomAsync(game, MovesFrom((GlrGame)game)))
                {
                    searches++;
                }
            }
            catch (Exception)
            {
                // then the player's own first move shows it
                copy = null;
            }
        }

        public async Task LinkBackAsync(IGame game, GameMap map)
        {
            if (map.NewWay is not GameMap.OpenWay way || game.Location?.Id != way.Room || !await IsAtCommandPromptAsync(game))
            {
                return;
            }

            try
            {
                await ShadowGame.LinkBackAsync(game, map, way, MovesFrom((GlrGame)game));
            }
            catch (Exception)
            {
                // the map still has its guess
                copy = null;
            }
        }

        public async Task FindExitsAsync(IGame game, GameMap map)
        {
            if (game.Location is not ZLocation room || !map.NeedsExits(room) || await AskAsync(game, "look") is not string description)
            {
                return;
            }

            try
            {
                await ShadowGame.FindExitsAsync(game, map, room, description, MovesFrom((GlrGame)game));
            }
            catch (Exception)
            {
                // then the map doesn't show any
                copy = null;
            }
        }

        /// <summary>Tries out lines, each from where the game is now. It returns the copy, after the line.</summary>
        private Func<string, KeptRooms, Task<IGame?>> MovesFrom(GlrGame game)
        {
            GlrGame shadow = copy ??= game.Copy();
            MachineState state = game.Capture();

            return async (line, known) =>
            {
                shadow.SetTo(state, known);

                await shadow.SendAsync(line);

                return shadow;
            };
        }

        public ValueTask DisposeAsync()
        {
            GC.SuppressFinalize(this);

            return ValueTask.CompletedTask;
        }
    }
}
