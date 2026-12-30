using ZLR.VM.Debugging;

namespace ZorkML
{
    /// <summary>
    /// Tells whether it was the player's command that moved them to another room, or something that happened to them, such
    /// as being captured. It follows the routines the game calls during a turn, so it needs no idea of what the command
    /// means. For Infocom's V1-3 games, whose main loop calls one routine to carry out the command and later another, the
    /// clock, for everything that happens by itself.
    /// </summary>
    /// <remarks>
    /// The clock is found by its place: the main loop calls it last in a turn that takes time, before starting over for the
    /// next command. A command can also run the clock itself, as waiting does.
    /// </remarks>
    public class MoveTracker
    {
        /// <param name="Room">Where it led.</param>
        private record Move(int Call, short[] Routines, ushort Room);

        private readonly ZGame game;

        // the routine running at each depth of the call stack. Entries deeper than the latest call are left over.
        private readonly List<short> running = [];

        private readonly List<Move> moves = [];
        private readonly Dictionary<short, int> clockVotes;

        // the routines that were running when a command moved the player, and nothing else did: that's how the game walks
        private readonly HashSet<string> usualMoves;

        // The routines called by the main loop, which is the outermost routine to have called anything this turn. It has a
        // loop of its own around it, which starts it again for the next turn: that's the last call.
        private readonly List<short> mainLoopCalls = [];
        private int mainLoopDepth;

        private ushort room;
        private int time;
        private bool restarted;

        /// <param name="earlier">What followed the game until now, if it goes on in another machine.</param>
        public MoveTracker(ZGame game, IDebuggerEvents events, MoveTracker? earlier = null)
        {
            this.game = game;

            clockVotes = earlier?.clockVotes ?? [];
            usualMoves = earlier?.usualMoves ?? [];

            events.EnteringFunction += (_, call) => OnCall(call.PackedAddress, call.CallDepth);

            StartTurn();
        }

        /// <summary>
        /// Whether the player's room changed during the last turn, and the command itself is what changed it. False for a
        /// line with several commands that moved the player more than once.
        /// </summary>
        public bool MovedByCommand { get; private set; }

        /// <summary>
        /// The rooms that the player went to during the last turn, in order, up to the one they're in now. None if the game went to
        /// another time.
        /// </summary>
        public IEnumerable<ushort> RoomsEntered => restarted || game.WasRestored ? [] : moves.Select(move => move.Room);

        /// <summary>
        /// Whether the player walked into the first of <see cref="RoomsEntered"/> by themselves, before something moved them on. Being
        /// carried off can happen in place of a command too, so it has to be in the way that commands usually do it.
        /// </summary>
        public bool WalkedIntoFirst { get; private set; }

        private int Time => game.ReadGlobal(2);

        /// <summary>To be called just before a line goes to the game.</summary>
        public void StartTurn()
        {
            moves.Clear();
            mainLoopCalls.Clear();

            mainLoopDepth = int.MaxValue;
            restarted = false;

            room = game.ReadGlobal(0);
            time = Time;
        }

        /// <summary>To be called when the game waits for input again.</summary>
        public void EndTurn()
        {
            NoticeMove(0);

            // the last call starts the next turn, unless the game is asking something in the middle of a turn, so one turn alone
            // doesn't settle it
            if (Time != time)
            {
                short candidate = mainLoopCalls.SkipLast(1).LastOrDefault(routine => routine != 0);

                clockVotes[candidate] = clockVotes.GetValueOrDefault(candidate) + 1;
            }

            short clock = clockVotes.Count == 0 ? (short)0 : clockVotes.MaxBy(vote => vote.Value).Key;

            // being moved again by a later call of the main loop isn't the command's doing either
            MovedByCommand = moves.Count > 0 && !restarted && !game.WasRestored &&
                             moves.All(move => move.Call == moves[0].Call && !move.Routines.Contains(clock));

            if (MovedByCommand && moves.Count == 1)
            {
                usualMoves.Add(KeyOf(moves[0]));
            }

            WalkedIntoFirst = RoomsEntered.Any() && usualMoves.Contains(KeyOf(moves[0]));
        }

        private static string KeyOf(Move move) => string.Join(' ', move.Routines);

        private void OnCall(short routine, int depth)
        {
            NoticeMove(depth);

            // only the game's very first routine is called with nothing else running
            restarted |= depth == 0;

            // the first few are the parser's own, until it returns to the main loop
            if (depth <= mainLoopDepth)
            {
                mainLoopDepth = depth;
                mainLoopCalls.Add(routine);
            }

            while (running.Count <= depth)
            {
                running.Add(0);
            }

            running[depth] = routine;
        }

        /// <summary>
        /// Checks whether the room has changed since the last call.
        /// </summary>
        /// <param name="depth">How many routines are running now.</param>
        private void NoticeMove(int depth)
        {
            ushort now = game.ReadGlobal(0);

            if (now == room)
            {
                return;
            }

            room = now;

            // back in the main loop, it was the call that has just ended
            int end = Math.Max(depth, Math.Min(mainLoopDepth, running.Count - 1) + 1);

            moves.Add(new Move(mainLoopCalls.Count, [.. running.Take(end).Skip(mainLoopDepth)], now));
        }
    }
}
