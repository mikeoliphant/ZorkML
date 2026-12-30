namespace ZorkML
{
    /// <summary>Whether a game's parser understands a command, and if not, what it says about it.</summary>
    public record ParserCheck(bool Understood, string Complaint);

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
        /// Finds the ways out of the player's room, for the map: those that the game mentions, in its description or when asked for the
        /// exits, if they lead somewhere now. So a secret way stays one.
        /// </summary>
        Task FindExitsAsync(IGame game, GameMap map);

        /// <summary>Which of these directions lead somewhere now. All of them if they can't be tried.</summary>
        Task<IReadOnlyCollection<string>> FindWorkingAsync(IGame game, IReadOnlyCollection<string> directions);

        /// <summary>Whether the game has a command of its own that lists the exits (<see cref="ExitList"/>).</summary>
        Task<bool> ListsExitsAsync(IGame game);
    }

    /// <summary>What's the same for all kinds of games: telling prompts apart, and finding rooms and ways with moves in the copy.</summary>
    public abstract class ShadowGameBase : IShadowGame
    {
        /// <summary>What to try in the copy to see the player move.</summary>
        private static readonly string[] Ways = ["n", "s", "e", "w", "ne", "nw", "se", "sw", "u", "d", "in", "out"];

        /// <summary>How often to try them all: the player can be locked up.</summary>
        private const int MaxSearches = 3;

        /// <summary>No game knows it. A question answers it as it does "look", but a parser doesn't.</summary>
        private const string Nonsense = "qwzxv";

        private const string ExitsCommand = "exits";

        // Where the game waits for an ordinary command, as far as is known. At any other prompt (a yes/no question, or what to do
        // after dying), "look" would be taken as the answer.
        private readonly HashSet<string> commandPrompts = [];

        // how often the player's room was looked for in vain
        private int searches;

        // whether the game has been seen to list its exits when asked
        private bool listsExits;

        /// <summary>What a command printed itself, without what happens next.</summary>
        /// <param name="Depth">How many of the routines that waited for the command were still running when it printed.</param>
        /// <param name="LeastDepth">The fewest of them that were still running when anything was printed, also after it.</param>
        protected record Reply(string Text, int Depth, int LeastDepth);

        public async Task<string?> AskAsync(IGame game, string command)
        {
            string? shown = (await InCopyAsync(game, () => RunAsync(game, command)))?.Text;

            return string.IsNullOrEmpty(shown) ? null : shown;
        }

        /// <remarks>
        /// The parser is the part of the main loop that was waiting for the command, and it prints its complaints itself, while a
        /// command it understands is carried out after it's done. "look" shows which is which: it's always understood. The parser can
        /// also print a note about a command it does understand, such as which object it takes it to mean, so text from after the
        /// parser is what counts.
        /// </remarks>
        public async Task<ParserCheck?> CheckAsync(IGame game, string command)
        {
            if (await InCopyAsync(game, () => RunAsync(game, "look")) is not { Text.Length: > 0 } look ||
                await InCopyAsync(game, () => RunAsync(game, command)) is not Reply reply)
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

            string prompt = PromptOf(game);

            if (commandPrompts.Contains(prompt))
            {
                return true;
            }

            try
            {
                if (!await IsCommandPromptAsync(game))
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

        public abstract Task<bool> SaveAsync(IGame game, string path);

        /// <remarks>It can take a move, so one is made in the copy. Only the room itself is noted, not where the move led to.</remarks>
        public async Task LocateAsync(IGame game)
        {
            if (game.Location != null || !CanFindRoom(game) || searches == MaxSearches || !await IsAtCommandPromptAsync(game))
            {
                return;
            }

            try
            {
                await FindRoomAsync(game);
            }
            catch (Exception)
            {
                // then the player's own first move shows it
                await DiscardCopyAsync();
            }
        }

        private async Task FindRoomAsync(IGame game)
        {
            KeptRooms known = game.KeepRooms();

            string? heading = known.Heading ?? (await TryMoveAsync(game, "look", known))?.KeepRooms().Heading;

            // the game hasn't said where the player is either
            if (heading == null)
            {
                return;
            }

            known = known with { Heading = heading };

            foreach (string way in Ways)
            {
                if (await TryMoveAsync(game, way, known) is not { LocationBefore: ZLocation room } moved)
                {
                    continue;
                }

                Dictionary<ushort, string> names = new(known.Names ?? []) { [room.Id] = heading };

                game.RestoreRooms(moved.KeepRooms() with { Heading = heading, Names = names });

                return;
            }

            searches++;
        }

        /// <remarks>
        /// It isn't always the opposite direction. All directions are tried in the copy, until one leads back. The others aren't
        /// noted: they're for the player to find.
        /// </remarks>
        public async Task LinkBackAsync(IGame game, GameMap map)
        {
            if (map.NewWay is not GameMap.OpenWay way || game.Location?.Id != way.Room || !await IsAtCommandPromptAsync(game))
            {
                return;
            }

            try
            {
                await LinkBackAsync(game, map, way);
            }
            catch (Exception)
            {
                // the map still has its guess
                await DiscardCopyAsync();
            }
        }

        private async Task LinkBackAsync(IGame game, GameMap map, GameMap.OpenWay way)
        {
            KeptRooms known = game.KeepRooms();

            IEnumerable<string> commands = way.Guess == null ? Ways : Ways.Prepend(way.Guess).Distinct();

            foreach (string command in commands)
            {
                if (await TryMoveAsync(game, command, known) is not IGame moved)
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
            if (game.Location is not ZLocation room || await AskAsync(game, "look") is not string description)
            {
                return;
            }

            try
            {
                await FindExitsAsync(game, map, room, description);
            }
            catch (Exception)
            {
                // then the map doesn't show any
                await DiscardCopyAsync();
            }
        }

        private async Task FindExitsAsync(IGame game, GameMap map, ZLocation room, string description)
        {
            KeptRooms known = game.KeepRooms();
            HashSet<string> listed = await AskForExitsAsync(game, room, known);
            HashSet<string> mentioned = [.. ExitWords.FindIn(description), .. listed];

            // each direction that was tried, and the room it leads to, if any
            Dictionary<string, ushort?> tried = [];

            foreach (string direction in mentioned)
            {
                if (!await TryAsync(direction))
                {
                    return;
                }
            }

            List<string> working = [.. mentioned.Where(direction => tried[direction] != null)];

            listsExits |= working.Any(listed.Contains);

            // "up" can be another word for a direction that isn't mentioned. Not for the others: in a large game it takes a while
            bool hasLevel = working.Any(direction => direction is "up" or "down");

            foreach (string direction in ExitWords.Compass.Where(direction => hasLevel && !tried.ContainsKey(direction)))
            {
                if (!await TryAsync(direction))
                {
                    return;
                }
            }

            // where the player has been from here is known without trying
            foreach ((string direction, ushort destination) in map.DirectionsTaken(room))
            {
                tried.TryAdd(direction, destination);
            }

            map.NoteExits(room, mentioned, working, FindSameWays(mentioned, tried));

            // false if the copy can't be used
            async Task<bool> TryAsync(string direction)
            {
                if (await TryMoveAsync(game, GameMap.Abbreviate(direction), known) is not IGame moved)
                {
                    return false;
                }

                tried[direction] = LeadsAway(moved, room) ? moved.Location!.Id : null;

                return true;
            }
        }

        /// <summary>Whether a move led to another room, and didn't end the game.</summary>
        private static bool LeadsAway(IGame moved, ZLocation room) =>
            moved.InputMode == ZInputMode.Line && moved.Location != null && moved.Location.Id != room.Id;

        /// <summary>The directions that the game names when asked for the exits. None if it has no such command.</summary>
        private async Task<HashSet<string>> AskForExitsAsync(IGame game, ZLocation room, KeptRooms known)
        {
            HashSet<string> listed = ExitWords.FindIn(await AskAsync(game, ExitsCommand) ?? "");

            if (listed.Count == 0)
            {
                return listed;
            }

            // a game could take it for "exit", and then it's the next room that it describes
            bool isStill = await TryMoveAsync(game, ExitsCommand, known) is { InputMode: ZInputMode.Line } moved &&
                moved.Location?.Id == room.Id;

            return isStill ? listed : [];
        }

        public async Task<IReadOnlyCollection<string>> FindWorkingAsync(IGame game, IReadOnlyCollection<string> directions)
        {
            if (game.Location is not ZLocation room || !await IsAtCommandPromptAsync(game))
            {
                return directions;
            }

            try
            {
                KeptRooms known = game.KeepRooms();
                List<string> working = [];

                foreach (string direction in directions)
                {
                    if (await TryMoveAsync(game, GameMap.Abbreviate(direction), known) is not IGame moved)
                    {
                        return directions;
                    }

                    if (LeadsAway(moved, room))
                    {
                        working.Add(direction);
                    }
                }

                return working;
            }
            catch (Exception)
            {
                await DiscardCopyAsync();

                return directions;
            }
        }

        /// <remarks>
        /// It does if it understands the command and names directions, even if none of them leads anywhere now. A complaint about a command
        /// can have a direction in it too.
        /// </remarks>
        public async Task<bool> ListsExitsAsync(IGame game)
        {
            if (listsExits || game.Location is not ZLocation room)
            {
                return listsExits;
            }

            try
            {
                listsExits = (await AskForExitsAsync(game, room, game.KeepRooms())).Count > 0 &&
                    await CheckAsync(game, ExitsCommand) is { Understood: true };
            }
            catch (Exception)
            {
                await DiscardCopyAsync();
            }

            return listsExits;
        }

        /// <summary>
        /// For directions that lead to the same room as another one, the one that counts: a compass direction, mentioned if possible, and
        /// rather a diagonal, which says more. Only for rooms that a mentioned one leads to.
        /// </summary>
        /// <param name="tried">Where each direction leads, if anywhere, as far as is known.</param>
        private static Dictionary<string, string> FindSameWays(HashSet<string> mentioned, Dictionary<string, ushort?> tried)
        {
            Dictionary<string, string> same = [];

            foreach (IGrouping<ushort?, string> ways in tried.Where(way => way.Value != null).GroupBy(way => way.Value, way => way.Key))
            {
                if (!ways.Any(mentioned.Contains))
                {
                    continue;
                }

                string best = ways.OrderByDescending(ExitWords.Compass.Contains)
                                  .ThenByDescending(mentioned.Contains)
                                  .ThenByDescending(ExitWords.IsDiagonal)
                                  .First();

                foreach (string way in ways.Where(way => way != best))
                {
                    same[way] = best;
                }
            }

            return same;
        }

        /// <summary>Does something with the copy. Null if the game isn't waiting for an ordinary command, or if it failed.</summary>
        protected async Task<Reply?> InCopyAsync(IGame game, Func<Task<Reply?>> runAsync)
        {
            if (!await IsAtCommandPromptAsync(game))
            {
                return null;
            }

            try
            {
                return await runAsync();
            }
            catch (Exception)
            {
                // the copy is only a helper: whatever went wrong in it, the player's game goes on without it
                await DiscardCopyAsync();

                return null;
            }
        }

        /// <summary>
        /// Finds out whether the game waits for a command, by trying two lines in the copy: the answer to a question of the game's
        /// own is wrong in the same way whether it's "look" or nonsense.
        /// </summary>
        protected virtual async Task<bool> IsCommandPromptAsync(IGame game)
        {
            string? description = await TryLineAsync(game, "look");

            return !string.IsNullOrEmpty(description) && description != await TryLineAsync(game, Nonsense);
        }

        /// <summary>Whether moves in the copy can show which room the player is in.</summary>
        protected virtual bool CanFindRoom(IGame game) => true;

        /// <summary>Which of its prompts the game is at: where in its code it waits for the line.</summary>
        protected abstract string PromptOf(IGame game);

        /// <summary>Runs a command in the copy, from where the game is now. Null if there's no copy.</summary>
        protected abstract Task<Reply?> RunAsync(IGame game, string command);

        /// <summary>What the copy prints for a line. Null if the game doesn't wait at the same prompt again after it.</summary>
        protected abstract Task<string?> TryLineAsync(IGame game, string line);

        /// <summary>The copy, after a line for which it knows this much about the rooms. Null if there's no copy.</summary>
        protected abstract Task<IGame?> TryMoveAsync(IGame game, string line, KeptRooms known);

        /// <summary>Has the next line make a new copy.</summary>
        protected abstract ValueTask DiscardCopyAsync();

        public async ValueTask DisposeAsync()
        {
            await DiscardCopyAsync();

            GC.SuppressFinalize(this);
        }
    }
}
