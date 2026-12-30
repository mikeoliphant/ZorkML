using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ZorkML
{
    /// <summary>
    /// A map of the game built from watching play: which command leads from which room to which, and the most
    /// recent description of each room. Rooms are identified by their object number, read from memory, so rooms
    /// that share a name stay apart. Each room also gets a place on a grid, for drawing the map (<see cref="Snapshot"/>).
    /// </summary>
    /// <remarks>
    /// The object numbers say more than the game tells the player, which would give away a maze. So the drawn map has a single
    /// place for rooms that look alike (the same name, and the same first line of description, leaving out lines that the game
    /// prints in other places too), without the ways between them. It's marked the same as a room that leads back to itself while the game describes it anew, as if the player had
    /// got somewhere: which of the two it is, is for the player to find out.
    /// </remarks>
    public partial class GameMap
    {
        private static readonly Dictionary<string, string> Directions = new(StringComparer.OrdinalIgnoreCase)
        {
            ["n"] = "north", ["s"] = "south", ["e"] = "east", ["w"] = "west",
            ["ne"] = "northeast", ["nw"] = "northwest", ["se"] = "southeast", ["sw"] = "southwest",
            ["u"] = "up", ["d"] = "down",
            ["north"] = "north", ["south"] = "south", ["east"] = "east", ["west"] = "west",
            ["northeast"] = "northeast", ["northwest"] = "northwest", ["southeast"] = "southeast",
            ["southwest"] = "southwest", ["up"] = "up", ["down"] = "down", ["in"] = "in", ["out"] = "out",
        };

        private static readonly Dictionary<string, string> Opposites = new()
        {
            ["north"] = "south", ["south"] = "north", ["east"] = "west", ["west"] = "east",
            ["northeast"] = "southwest", ["southwest"] = "northeast",
            ["northwest"] = "southeast", ["southeast"] = "northwest",
            ["up"] = "down", ["down"] = "up", ["in"] = "out", ["out"] = "in",
        };

        // the directions with a place on a flat map
        private static readonly Dictionary<string, MapStep> Compass = new()
        {
            ["north"] = new(0, -1), ["south"] = new(0, 1), ["east"] = new(1, 0), ["west"] = new(-1, 0),
            ["northeast"] = new(1, -1), ["northwest"] = new(-1, -1),
            ["southeast"] = new(1, 1), ["southwest"] = new(-1, 1),
        };

        // How commands start that mean moving, other than the directions, for games that can't tell whether the command moved
        // the player (see MoveTracker). A rough stand-in: it's not meant to grow.
        private static readonly string[] MovementWords =
        [
            "go", "walk", "run", "head", "enter", "exit", "leave", "climb", "ascend", "descend", "board", "disembark",
            "crawl", "swim", "jump", "cross", "follow", "return",
            "get in", "get into", "get on", "get out", "get off", "in", "into", "out", "through", "up", "down",
        ];

        private static readonly string[] MovementVerbs = ["go ", "walk ", "run ", "head "];

        // room -> way out (a direction, or the command used) -> exit, in the order rooms were found
        private readonly Dictionary<ushort, Dictionary<string, Exit>> exits = [];
        private readonly Dictionary<ushort, string> names = [];
        private readonly Dictionary<ushort, string> descriptions = [];
        private readonly MapGrid grid = new();

        // the first line of each room's description, as first seen
        private readonly Dictionary<ushort, string> openings = [];

        // what the game printed under a room's name whenever the player came into it or looked at it, line by line. It tells which
        // lines are about more than one place (IsSaidElsewhere).
        private readonly Dictionary<ushort, HashSet<string>> knownLines = [];

        // the directions that the description of a room mentions and that led somewhere when they were tried out
        private readonly Dictionary<ushort, HashSet<string>> mentionedExits = [];

        // where several directions lead to the same room: for each of the others, the one that counts instead
        private readonly Dictionary<ushort, Dictionary<string, string>> sameWays = [];

        // the room whose description the game has shown since its exits were last tried out
        private ushort? shownRoom;

        // for rooms that look like one found earlier: that one, which is drawn for all of them
        private readonly Dictionary<ushort, ushort> drawnAs = [];

        // the drawn rooms that stand for more than one, or seem to
        private readonly HashSet<ushort> lookalikes = [];

        // the player can move rooms while the game is recording a move on another thread
        private readonly Lock sync = new();

        /// <param name="Command">What to send to the game to take this exit.</param>
        private record Exit(ushort Destination, bool Inferred, string Command);

        /// <summary>A way that the player has just found, without a known way back.</summary>
        /// <param name="Room">Where it led.</param>
        /// <param name="Back">The room they came from.</param>
        /// <param name="Guess">The command that most likely leads back, if there's one.</param>
        public record OpenWay(ushort Room, ushort Back, string? Guess);

        /// <summary>One step of a route: the command to send, and the room it should lead to.</summary>
        public record RouteStep(string Command, ushort Room);

        /// <summary>
        /// Whether the map is saved, restored and restarted with the game (<see cref="RecordTurn"/>). Not by default.
        /// </summary>
        public bool IsSavedWithGame { get; set; }

        /// <summary>The way that the last command found, if the way back isn't known, for <see cref="IShadowGame.LinkBackAsync"/>.</summary>
        public OpenWay? NewWay { get; private set; }

        /// <summary>Raised with a message for the player when the map can't be saved or restored.</summary>
        public event Action<string>? FileProblem;

        /// <summary>
        /// Updates the map after a command was sent to the game. When that saved the game, the map is saved too, and when it
        /// restored the game, the map goes back to what it was at the save. Without a saved map, it stays as it is. When the game
        /// was restarted, the map starts over too.
        /// </summary>
        /// <param name="inventory">What the player carried before the command, as the game lists it. Null if that isn't known: then the
        /// things they leave behind aren't noted.</param>
        public void RecordTurn(IGame game, ZLocation? before, string command, string gameReply, string? inventory = null)
        {
            if (game.WasRestored)
            {
                if (TryLoad(game))
                {
                    // the room from before the restore may not be on this map
                    Record(null, command, game.Location, gameReply);
                    RecordThings(game, null, command, gameReply, null);

                    return;
                }

                // they're from another time
                ForgetThings();
            }

            if (TryStartOver(game, gameReply))
            {
                return;
            }

            // of several commands, any could be what led there
            if (!HasSeveralCommands(command))
            {
                RecordPassed(before, command, game.RoomsPassed);
            }

            Record(before ?? game.LocationBefore, command, game.Location, gameReply, game.MovedByCommand);
            RecordThings(game, before ?? game.LocationBefore, command, gameReply, inventory);

            if (game.WasSaved)
            {
                TrySave(game);
            }
        }

        /// <summary>
        /// Updates the map after a key was sent to the game. A key isn't a way between rooms, even when a scene moves the player, but
        /// the opening of a game can end with one: then this is the first room.
        /// </summary>
        public void RecordKey(IGame game, ZLocation? before, string gameReply)
        {
            if (TryStartOver(game, gameReply))
            {
                return;
            }

            if (before == null)
            {
                Record(null, "look", game.Location, gameReply);
            }

            RecordThings(game, before, "", gameReply, null);
        }

        /// <summary>
        /// When the game was restarted, forgets the map and begins a new one with the room the player is in now, if there's one yet.
        /// </summary>
        private bool TryStartOver(IGame game, string gameReply)
        {
            // a map that was filled in stays
            if (!IsSavedWithGame || !game.WasRestarted)
            {
                return false;
            }

            Clear();

            Record(null, "look", game.Location, gameReply);

            return true;
        }

        private void TrySave(IGame game)
        {
            if (!IsSavedWithGame)
            {
                return;
            }

            try
            {
                ToSaved(game.StoryId).Write(game.SavePath!);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // the game itself is saved: no reason to stop playing
                FileProblem?.Invoke($"The map couldn't be saved: {ex.Message}");
            }
        }

        private bool TryLoad(IGame game)
        {
            if (!IsSavedWithGame)
            {
                return false;
            }

            try
            {
                if (SavedMap.Read(game.SavePath!, game.StoryId) is not SavedMap saved)
                {
                    return false;
                }

                Restore(saved);

                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                FileProblem?.Invoke($"The saved map couldn't be read: {ex.Message}");

                return false;
            }
        }

        /// <summary>The whole map, for keeping in a file.</summary>
        /// <param name="story">See <see cref="IGame.StoryId"/>.</param>
        public SavedMap ToSaved(string story)
        {
            lock (sync)
            {
                List<SavedRoom> rooms = [];

                foreach ((ushort room, string name) in names)
                {
                    bool isDrawn = DrawnAs(room) == room;
                    MapStep? place = isDrawn ? new MapStep(grid[room].X, grid[room].Y) : null;

                    rooms.Add(new SavedRoom(room, name, descriptions.GetValueOrDefault(room), openings.GetValueOrDefault(room),
                        isDrawn ? null : DrawnAs(room), lookalikes.Contains(room), place, grid.PinnedTo(room)?.ToList(), knownLines.GetValueOrDefault(room)?.ToList(),
                        mentionedExits.GetValueOrDefault(room)?.ToList(),
                        sameWays.TryGetValue(room, out Dictionary<string, string>? same) ? new(same) : null));
                }

                List<SavedExit> ways = [.. exits.SelectMany(room => room.Value.Select(way => new SavedExit(room.Key, way.Key,
                    way.Value.Destination, way.Value.Inferred, way.Value.Command)))];

                return new SavedMap(SavedMap.CurrentFormat, story, rooms, ways, SavedMap.CurrentLayout, [.. things.Values]);
            }
        }

        /// <summary>Forgets everything, pinned rooms included.</summary>
        public void Clear()
        {
            lock (sync)
            {
                names.Clear();
                descriptions.Clear();
                openings.Clear();
                mentionedExits.Clear();
                sameWays.Clear();
                knownLines.Clear();
                drawnAs.Clear();
                lookalikes.Clear();
                exits.Clear();
                grid.Clear();

                shownRoom = null;
                NewWay = null;

                ForgetThings();
            }
        }

        /// <summary>
        /// Goes back to an earlier map from this game, as for "undo". Rooms that are on both stay where they are now, and pinned if
        /// they are: where the player wants them has nothing to do with the game.
        /// </summary>
        public void GoBack(SavedMap earlier)
        {
            // a map that was filled in stays
            if (!IsSavedWithGame)
            {
                return;
            }

            lock (sync)
            {
                Dictionary<ushort, SavedRoom> now = ToSaved(earlier.Story).Rooms.ToDictionary(room => room.Id);
                HashSet<ushort> known = [.. earlier.Rooms.Select(room => room.Id)];

                // not after going to another time, such as with a restart, which can leave out rooms
                bool canStay = earlier.Rooms.All(room => room.Place == null || now.GetValueOrDefault(room.Id)?.Place != null);

                if (canStay)
                {
                    earlier = earlier with
                    {
                        Rooms = [.. earlier.Rooms.Select(room => room.Place == null ? room : room with
                        {
                            Place = now[room.Id].Place,
                            PinnedTo = now[room.Id].PinnedTo?.Where(known.Contains).ToList(),
                        })],
                    };
                }

                Restore(earlier);
            }
        }

        /// <summary>Replaces the whole map with a saved one.</summary>
        public void Restore(SavedMap saved)
        {
            lock (sync)
            {
                Clear();

                foreach (SavedRoom room in saved.Rooms)
                {
                    names[room.Id] = room.Name;

                    if (room.Description != null)
                    {
                        descriptions[room.Id] = room.Description;
                    }

                    if (room.Opening != null)
                    {
                        openings[room.Id] = room.Opening;
                    }

                    if (room.MentionedExits != null)
                    {
                        mentionedExits[room.Id] = [.. room.MentionedExits];
                    }

                    if (room.SameWays != null)
                    {
                        sameWays[room.Id] = new(room.SameWays);
                    }

                    // older maps have only the description
                    knownLines[room.Id] = [.. room.KnownLines ?? LinesOf(room.Description ?? "")];

                    if (room.HasLookalikes)
                    {
                        lookalikes.Add(room.Id);
                    }

                    if (room.DrawnAs is ushort other)
                    {
                        drawnAs[room.Id] = other;
                    }
                    else if (room.Place is MapStep place)
                    {
                        grid.Restore(room.Id, place.X, place.Y, room.PinnedTo);
                    }
                }

                foreach (SavedExit exit in saved.Exits)
                {
                    ExitsOf(exit.From)[exit.Way] = new Exit(exit.To, exit.Inferred, exit.Command);
                }

                foreach (SavedThing thing in saved.Things ?? [])
                {
                    things[thing.Id] = thing;
                }

                // maps from older versions have rooms drawn as one that differ
                SeparateLookalikes();

                bool hadDeaths = RemoveDeaths();

                if (hadDeaths || saved.Layout < SavedMap.CurrentLayout)
                {
                    LayOutAgain();
                }
            }
        }

        /// <summary>
        /// Removes the ways that older versions made of a death: from where the player died to where they were revived. That room still
        /// has the line about it, and there's no way back from there.
        /// </summary>
        /// <returns>Whether there were any.</returns>
        private bool RemoveDeaths()
        {
            bool found = false;

            foreach ((ushort revivedIn, HashSet<string> lines) in knownLines)
            {
                if (lines.RemoveWhere(IsDeath) == 0)
                {
                    continue;
                }

                foreach ((ushort room, Dictionary<string, Exit> ways) in exits)
                {
                    if (exits.TryGetValue(revivedIn, out Dictionary<string, Exit>? back) && back.Values.Any(exit => exit.Destination == room))
                    {
                        continue;
                    }

                    foreach (string way in ways.Where(way => way.Value.Destination == revivedIn).Select(way => way.Key).ToList())
                    {
                        ways.Remove(way);

                        found = true;
                    }
                }
            }

            return found;
        }

        /// <summary>Whether a line says that the player has died, as most games do: "*** You have died ***".</summary>
        private static bool IsDeath(string line) => Death().IsMatch(line);

        [GeneratedRegex(@"^\s*\*{3,}.*\b(died|dead|killed)\b.*\*{3,}\s*$", RegexOptions.IgnoreCase)]
        private static partial Regex Death();

        /// <summary>
        /// Updates the map after a command, given the player's room before and after it, and the game's reply.
        /// </summary>
        /// <param name="movedByCommand">Whether the command is what moved the player, if they moved. If not, there's no way
        /// between the rooms. Null if that isn't known: then it depends on whether the command is about moving.</param>
        public void Record(ZLocation? before, string command, ZLocation? after, string gameReply,
            bool? movedByCommand = null)
        {
            lock (sync)
            {
                NewWay = null;

                RecordMove(before, command, after, gameReply, movedByCommand);

                // what was printed can tell that the line two rooms have in common isn't about them
                SeparateLookalikes();
            }
        }

        /// <summary>
        /// Puts rooms on the map that the player was in only for a moment, before something moved them on. There's a way to one only if
        /// they walked into it. None has a description: what's printed is about what happened.
        /// </summary>
        private void RecordPassed(ZLocation? before, string command, IReadOnlyList<PassedRoom> passed)
        {
            lock (sync)
            {
                foreach ((ZLocation room, bool isWalkedInto) in passed)
                {
                    // one with the same name as another could be that one, as far as the player knows
                    if (names.Any(other => other.Key != room.Id && other.Value == room.Name))
                    {
                        continue;
                    }

                    if (isWalkedInto && before != null)
                    {
                        RecordMove(before, command, room, "", movedByCommand: true);

                        continue;
                    }

                    NoteName(room);
                    grid.Place(room.Id);
                    grid.Tidy(FindPaths());
                }
            }
        }

        private void NoteLines(ushort room, string name, string gameReply)
        {
            string[] lines = gameReply.Split('\n');
            int nameLine = HeadingLine(name, lines);

            // what comes before can be about the room that the player was in
            if (nameLine < 0)
            {
                return;
            }

            if (!knownLines.TryGetValue(room, out HashSet<string>? known))
            {
                known = [];
                knownLines[room] = known;
            }

            known.UnionWith(lines[(nameLine + 1)..].Select(line => line.Trim()).Where(line => line.Length > 0 && !IsDeath(line)));
        }

        private static IEnumerable<string> LinesOf(string text) =>
            text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        private void NoteName(ZLocation room)
        {
            string? known = names.GetValueOrDefault(room.Id);

            // it can be known from before, as from a save
            if (room.Name.Length == 0 && known != null)
            {
                return;
            }

            names[room.Id] = room.Name;

            if (!string.IsNullOrEmpty(known) && known != room.Name)
            {
                DrawByItself(room.Id);
            }
        }

        /// <summary>
        /// Stops drawing a room together with those that looked like it, when it turns out to have another name: a dark room can
        /// have one that only says so.
        /// </summary>
        private void DrawByItself(ushort room)
        {
            // what it was like under the other name
            descriptions.Remove(room);
            openings.Remove(room);
            knownLines.Remove(room);

            ushort drawn = DrawnAs(room);
            List<ushort> others = [.. drawnAs.Where(other => other.Value == drawn && other.Key != room).Select(other => other.Key)];

            if (drawn != room)
            {
                drawnAs.Remove(room);
                grid.Place(room, drawn, null);
            }
            else if (others.Count > 0)
            {
                // the others were drawn as this one, so another of them takes over
                drawn = others[0];
                others.RemoveAt(0);

                drawnAs.Remove(drawn);

                foreach (ushort other in others)
                {
                    drawnAs[other] = drawn;
                }

                lookalikes.Remove(room);
                lookalikes.Add(drawn);
                grid.Place(drawn, room, null);
            }
            else
            {
                return;
            }

            if (others.Count == 0)
            {
                lookalikes.Remove(drawn);
            }

            grid.Tidy(FindPaths());
        }

        private void RecordMove(ZLocation? before, string command, ZLocation? after, string gameReply,
            bool? movedByCommand)
        {
            if (after == null)
            {
                return;
            }

            // the older name first: the command can have changed it
            if (before != null)
            {
                NoteName(before);
            }

            NoteName(after);

            // also when the player has just lit a lamp
            if (before?.Id != after.Id || IsLook(command) || HeadingLine(after.Name, gameReply.Split('\n')) >= 0)
            {
                shownRoom = after.Id;
            }

            if (before?.Id != after.Id || IsLook(command))
            {
                NoteLines(after.Id, after.Name, gameReply);
            }

            // games often describe a room briefly on later visits, so only an explicit look replaces a description
            if (IsLook(command) || !descriptions.ContainsKey(after.Id))
            {
                RecordDescription(after.Id, after.Name, gameReply);
            }

            ushort drawnAfter = DrawnAs(after.Id);

            if (before == null)
            {
                grid.Place(drawnAfter);
                grid.Tidy(FindPaths());

                return;
            }

            ushort drawnBefore = DrawnAs(before.Id);

            grid.Place(drawnBefore);

            string? direction = ParseDirection(command) is string side ? CountingWay(before.Id, side) : null;

            if (before.Id == after.Id)
            {
                // described anew, as if the player had got somewhere: the map mustn't say that they haven't
                if (direction != null && HeadingLine(after.Name, gameReply.Split('\n')) >= 0)
                {
                    lookalikes.Add(drawnAfter);

                    return;
                }

                // the move failed, so a guessed exit this way was wrong
                if (direction != null && exits.TryGetValue(before.Id, out Dictionary<string, Exit>? from) &&
                    from.TryGetValue(direction, out Exit? guess) && guess.Inferred)
                {
                    from.Remove(direction);
                }

                return;
            }

            // with several commands on one line, there's no telling which of them led where. And a player who dies can be revived
            // somewhere else
            if (HasSeveralCommands(command) || !(movedByCommand ?? MeansMoving(command)) || gameReply.Split('\n').Any(IsDeath))
            {
                grid.Place(drawnAfter);
                grid.Tidy(FindPaths());

                return;
            }

            grid.Place(drawnAfter, drawnBefore, SideOf(direction), LevelOf(direction));

            // It's a way between the two rooms. It's keyed by direction when it is one, but replayed exactly as typed: games
            // differ in which direction words they accept (Enchanter knows "sw" but not "southwest").
            string typed = command.Trim().ToLowerInvariant();
            string way = direction ?? typed;

            bool isNewWay = drawnBefore != drawnAfter && !WaysTaken(drawnBefore, drawnAfter).Contains(way);

            bool isFirstTime = !ExitsOf(before.Id).TryGetValue(way, out Exit? known) || known.Inferred || known.Destination != after.Id;

            ExitsOf(before.Id)[way] = new Exit(after.Id, Inferred: false, Command: typed);

            // walking where the player has been before leaves the map as it is
            if (isNewWay)
            {
                grid.Tidy(FindPaths());
            }

            // guess that the opposite direction leads back, unless that's already known, written the same way as
            // the command that was typed (abbreviated or not)
            if (direction != null && Opposites.TryGetValue(direction, out string? back) &&
                !ExitsOf(after.Id).ContainsKey(back))
            {
                bool abbreviated = StripMovementVerb(typed).Length < direction.Length;
                string backCommand = abbreviated ? Abbreviate(back) : back;

                ExitsOf(after.Id)[back] = new Exit(before.Id, Inferred: true, Command: backCommand);
            }

            // among rooms that look alike, it would show which is which
            if (isFirstTime && !lookalikes.Contains(drawnBefore) && !lookalikes.Contains(drawnAfter) &&
                !ExitsOf(after.Id).Values.Any(exit => exit.Destination == before.Id && !exit.Inferred))
            {
                NewWay = new OpenWay(after.Id, before.Id,
                    ExitsOf(after.Id).Values.FirstOrDefault(exit => exit.Destination == before.Id)?.Command);
            }
        }

        /// <summary>
        /// Puts the way back of a new way on the map, as if the player had taken it. Without one, there's no guess at it any more either.
        /// </summary>
        /// <param name="command">The direction that leads back. Null if none does.</param>
        public void LinkBack(OpenWay way, string? command)
        {
            lock (sync)
            {
                Dictionary<string, Exit> ways = ExitsOf(way.Room);

                foreach (string guess in ways.Where(exit => exit.Value.Inferred && exit.Value.Destination == way.Back)
                                             .Select(exit => exit.Key).ToList())
                {
                    ways.Remove(guess);
                }

                if (command != null)
                {
                    ways[CountingWay(way.Room, ParseDirection(command) ?? command)] = new Exit(way.Back, Inferred: false, Command: command);

                    grid.Tidy(FindPaths());
                }
            }
        }

        /// <summary>
        /// Whether the exits of a room should be tried out (<see cref="NoteExits"/>): none are known yet, or the game has described the
        /// room again, and they can have changed.
        /// </summary>
        /// <remarks>
        /// Finding none isn't final: a question of the game's own can pass for an ordinary prompt, as in the opening of Counterfeit Monkey,
        /// and then there's no description to find them in.
        /// </remarks>
        public bool NeedsExits(ZLocation room)
        {
            lock (sync)
            {
                return names.ContainsKey(room.Id) &&
                    (shownRoom == room.Id || mentionedExits.GetValueOrDefault(room.Id) is not { Count: > 0 });
            }
        }

        /// <summary>The directions that the player has taken from a room, and where they led.</summary>
        public IReadOnlyDictionary<string, ushort> DirectionsTaken(ZLocation room)
        {
            lock (sync)
            {
                return exits.GetValueOrDefault(room.Id, [])
                            .Where(way => !way.Value.Inferred && (SideOf(way.Key) != null || LevelOf(way.Key) != 0))
                            .ToDictionary(way => way.Key, way => way.Value.Destination);
            }
        }

        /// <summary>
        /// The directions out of a room that the player can know of: those that the game mentioned, and those they've taken, "in" and
        /// "out" too.
        /// </summary>
        /// <param name="hasLookalikes">Whether other rooms look the same. Then it's the exits of all of them.</param>
        public IReadOnlyCollection<string> KnownExits(ZLocation room, out bool hasLookalikes)
        {
            lock (sync)
            {
                ushort drawnAs = DrawnAs(room.Id);

                hasLookalikes = lookalikes.Contains(drawnAs);

                List<ushort> members = hasLookalikes
                    ? [.. mentionedExits.Keys.Union(exits.Keys).Where(other => DrawnAs(other) == drawnAs)]
                    : [room.Id];

                HashSet<string> known = [];

                foreach (ushort member in members)
                {
                    known.UnionWith(mentionedExits.GetValueOrDefault(member, []));

                    known.UnionWith(exits.GetValueOrDefault(member, [])
                                         .Where(way => !way.Value.Inferred &&
                                             (SideOf(way.Key) != null || LevelOf(way.Key) != 0 || way.Key is "in" or "out"))
                                         .Select(way => way.Key));
                }

                return known;
            }
        }

        /// <summary>Notes what came of trying out the exits of a room.</summary>
        /// <param name="mentioned">The directions that the game mentions now, in its description or when asked for the exits.</param>
        /// <param name="working">Those of them that lead somewhere.</param>
        /// <param name="same">For directions that lead to the same room as another one, mentioned or not: the one that counts. The map
        /// then has only that one, but not among rooms that look alike: it would show which exits lead to the same one.</param>
        public void NoteExits(ZLocation room, IReadOnlyCollection<string> mentioned, IReadOnlyCollection<string> working,
            IReadOnlyDictionary<string, string> same)
        {
            lock (sync)
            {
                shownRoom = null;

                if (!mentionedExits.TryGetValue(room.Id, out HashSet<string>? known))
                {
                    known = [];
                    mentionedExits[room.Id] = known;
                }

                // the player still knows of those that aren't mentioned any more, as in the dark
                known.ExceptWith(mentioned);

                if (lookalikes.Contains(DrawnAs(room.Id)))
                {
                    known.UnionWith(working);
                    sameWays.Remove(room.Id);

                    return;
                }

                // also those that were mentioned before
                known.ExceptWith(same.Keys);
                known.UnionWith(working.Select(way => same.GetValueOrDefault(way, way)));

                // without any, as in the dark, there's no telling
                if (working.Count > 0)
                {
                    NoteSameWays(room.Id, mentioned, same);
                }
            }
        }

        private void NoteSameWays(ushort room, IReadOnlyCollection<string> mentioned, IReadOnlyDictionary<string, string> same)
        {
            Dictionary<string, string> known = new(same);

            // what isn't mentioned this time, such as where the sun is, is still as it was
            foreach ((string way, string direction) in sameWays.GetValueOrDefault(room, []))
            {
                string counting = same.GetValueOrDefault(direction, direction);

                if (!mentioned.Contains(way) && way != counting)
                {
                    known.TryAdd(way, counting);
                }
            }

            sameWays[room] = known;

            Dictionary<string, Exit> ways = ExitsOf(room);
            bool hasChanged = false;

            // the player may have gone one of the other ways before this was known
            foreach ((string way, string direction) in known)
            {
                if (!ways.TryGetValue(way, out Exit? exit))
                {
                    continue;
                }

                if (!ways.TryGetValue(direction, out Exit? other) || (other.Inferred && !exit.Inferred))
                {
                    ways[direction] = exit;
                }
                else if (other.Destination != exit.Destination)
                {
                    // it has led somewhere else before
                    continue;
                }

                ways.Remove(way);

                hasChanged |= !exit.Inferred;
            }

            if (hasChanged)
            {
                grid.Tidy(FindPaths());
            }
        }

        /// <summary>
        /// The rooms the player has been in and the ways they've taken, as they are now. Guessed ways back aren't included.
        /// Can be called from any thread, as can <see cref="MoveRoom"/> and <see cref="UnpinRoom"/>.
        /// </summary>
        public MapSnapshot Snapshot(ZLocation? current)
        {
            lock (sync)
            {
                return TakeSnapshot(current);
            }
        }

        /// <summary>
        /// Puts a room somewhere else on the grid, for the player, with the rooms that come along
        /// (<see cref="MapSnapshot.MovesWith"/>), and pins it there. Nothing else moves, but for a room in its way.
        /// </summary>
        public void MoveRoom(ushort room, int dx, int dy)
        {
            lock (sync)
            {
                if (!names.ContainsKey(room))
                {
                    return;
                }

                MapSnapshot now = TakeSnapshot(null);

                grid.Pin(room, dx, dy, now.MovesWith(room), now.NeighborsOf(room));
            }
        }

        /// <summary>Goes back to placing a pinned room automatically, and tidies the map.</summary>
        public void UnpinRoom(ushort room)
        {
            lock (sync)
            {
                grid.Unpin(room);
                grid.Tidy(FindPaths());
            }
        }

        private MapSnapshot TakeSnapshot(ZLocation? current)
        {
            List<MapRoom> rooms = [];

            foreach ((ushort room, string name) in names)
            {
                if (DrawnAs(room) != room)
                {
                    continue;
                }

                (int x, int y) = grid[room];

                rooms.Add(new MapRoom(room, name, x, y, grid.IsPinned(room), lookalikes.Contains(room), ThingsIn(room)));
            }

            // a location the map hasn't seen yet isn't on it
            ushort? currentRoom = (current != null && names.ContainsKey(current.Id)) ? DrawnAs(current.Id) : null;

            return new MapSnapshot(currentRoom, rooms, FindPaths(), FindOpenExits());
        }

        /// <summary>
        /// The mentioned exits that the player hasn't taken. One that leads to a room that looks the same counts as not taken: there's
        /// no path for it.
        /// </summary>
        private List<MapExit> FindOpenExits()
        {
            List<MapExit> open = [];

            foreach (IGrouping<ushort, ushort> drawn in mentionedExits.Keys.GroupBy(DrawnAs))
            {
                ushort room = drawn.Key;

                HashSet<string> taken = [.. exits.Where(other => DrawnAs(other.Key) == room)
                                                 .SelectMany(other => other.Value)
                                                 .Where(way => !way.Value.Inferred && DrawnAs(way.Value.Destination) != room)
                                                 .Select(way => way.Key)];

                foreach (string way in drawn.SelectMany(member => mentionedExits[member]).Distinct().Where(way => !taken.Contains(way)))
                {
                    open.Add(new MapExit(room, SideOf(way), IsUp: way == "up"));
                }
            }

            return open;
        }

        /// <summary>
        /// The ways taken, one for each two rooms: the first way found, and a way back. Games often take several
        /// directions for one path (Enchanter's Fork has both northeast and east), which would only be drawn as a tangle.
        /// Lookalikes count as one room.
        /// </summary>
        private List<MapPath> FindPaths()
        {
            List<MapPath> paths = [];

            foreach (IGrouping<ushort, ushort> drawn in exits.Keys.GroupBy(DrawnAs))
            {
                ushort room = drawn.Key;

                IEnumerable<ushort> others = drawn.SelectMany(member => exits[member].Values)
                                                  .Select(exit => DrawnAs(exit.Destination))
                                                  .Where(other => other != room)
                                                  .Distinct();

                foreach (ushort other in others)
                {
                    List<string> there = WaysTaken(room, other);
                    List<string> back = WaysTaken(other, room);

                    // seen from the other room, unless nothing leads back
                    if (there.Count == 0 || (room > other && back.Count > 0))
                    {
                        continue;
                    }

                    // a compass direction says more than another way between the same rooms, such as "down"
                    MapStep? from = SidesOf(there).FirstOrDefault();
                    MapStep? to = from?.Opposite();

                    // the way back that mirrors the way there, if it was taken
                    if (back.Count > 0 && !SidesOf(back).Contains(to))
                    {
                        to = SidesOf(back).FirstOrDefault();
                    }

                    MapPath path = new(room, from, other, to);

                    paths.Add(path with { Level = LevelBetween(path, there, back) });
                }
            }

            return paths;
        }

        /// <summary>The ways the player has taken from one drawn room to another: directions, or commands.</summary>
        private List<string> WaysTaken(ushort from, ushort to)
        {
            return exits.Where(room => DrawnAs(room.Key) == from)
                        .SelectMany(room => room.Value)
                        .Where(way => DrawnAs(way.Value.Destination) == to && !way.Value.Inferred)
                        .Select(way => way.Key)
                        .Distinct()
                        .ToList();
        }

        /// <summary>Whether a path is stairs, and which way they go (<see cref="MapPath.Level"/>).</summary>
        /// <param name="there">The ways from the first room to the second.</param>
        /// <param name="back">The ways back.</param>
        private static int LevelBetween(MapPath path, List<string> there, List<string> back)
        {
            int level = there.Select(LevelOf).Concat(back.Select(way => -LevelOf(way))).FirstOrDefault(level => level != 0);

            // "south" can be another word for "down". Then only "up" leads back, and north can be somewhere else (Enchanter's Dungeon)
            bool isOtherWord = path.Heading() == new MapStep(0, level) && (path.FromSide == null || path.ToSide == null);

            return path.Heading() == null || isOtherWord ? level : 0;
        }

        /// <summary>The compass directions among some ways.</summary>
        private static List<MapStep?> SidesOf(List<string> ways) => [.. ways.Select(SideOf).Where(side => side != null)];

        /// <summary>The room that's drawn for a room: itself, or the first one found that looks like it.</summary>
        private ushort DrawnAs(ushort room) => drawnAs.GetValueOrDefault(room, room);

        /// <summary>The way that counts for one out of a room, if several lead to the same place.</summary>
        private string CountingWay(ushort room, string way) =>
            sameWays.TryGetValue(room, out Dictionary<string, string>? same) ? same.GetValueOrDefault(way, way) : way;

        private static MapStep? SideOf(string? direction) =>
            direction != null && Compass.TryGetValue(direction, out MapStep side) ? side : null;

        /// <summary>1 for down, -1 for up, and 0 for anything else.</summary>
        private static int LevelOf(string? direction) => direction switch
        {
            "down" => 1,
            "up" => -1,
            _ => 0,
        };

        /// <summary>
        /// Describes the current room, for the model. Other known rooms aren't listed: given their names, the model
        /// paired them with the description's directions and invented exits.
        /// </summary>
        public string Describe(ZLocation? current)
        {
            if (current == null)
            {
                return "";
            }

            StringBuilder text = new();

            text.AppendLine($"You are in: {Label(current.Id)}");

            if (descriptions.TryGetValue(current.Id, out string? description))
            {
                text.AppendLine("The current room's most recent description:");
                text.AppendLine(description);
            }

            return text.ToString().Trim();
        }

        /// <summary>
        /// The rooms on the map with a name, or if there are none, with those words in their name. Without regard to "the", capitals or
        /// punctuation.
        /// </summary>
        public IReadOnlyList<ZLocation> FindRooms(string name)
        {
            string wanted = PlainName(name);

            if (wanted.Length == 0)
            {
                return [];
            }

            lock (sync)
            {
                List<ZLocation> rooms = [.. names.Select(room => new ZLocation(room.Key, room.Value))];
                List<ZLocation> exact = rooms.FindAll(room => PlainName(room.Name) == wanted);

                // "north" isn't the North Road
                if (exact.Count > 0 || Directions.ContainsKey(wanted))
                {
                    return exact;
                }

                return rooms.FindAll(room => $" {PlainName(room.Name)} ".Contains($" {wanted} "));
            }
        }

        /// <summary>Whether a room looks like another one, or seems to, so that the player can't tell them apart.</summary>
        public bool IsLookalike(ushort room)
        {
            lock (sync)
            {
                return lookalikes.Contains(DrawnAs(room));
            }
        }

        /// <summary>
        /// The shortest route from a room to another one, by the ways that the player has taken. In directions if possible, and with
        /// guesses at ways back only if there's no other. Never by rooms that look alike: it would tell them apart for the player. Null
        /// if there's none.
        /// </summary>
        public List<RouteStep>? FindRoute(ushort start, ushort destination)
        {
            lock (sync)
            {
                return FindRoute(start, destination, (way, exit) => !exit.Inferred && Directions.ContainsKey(way))
                    ?? FindRoute(start, destination, (way, exit) => !exit.Inferred && (Directions.ContainsKey(way) || MeansMoving(way)))
                    ?? FindRoute(start, destination, (way, exit) => Directions.ContainsKey(way) || MeansMoving(way));
            }
        }

        private List<RouteStep>? FindRoute(ushort start, ushort destination, Func<string, Exit, bool> isUsable)
        {
            // room -> the room it was reached from, and how
            Dictionary<ushort, (ushort From, RouteStep Step)> reached = [];
            Queue<ushort> queue = new([start]);

            while (queue.TryDequeue(out ushort room) && room != destination)
            {
                if (lookalikes.Contains(DrawnAs(room)) || !exits.TryGetValue(room, out Dictionary<string, Exit>? ways))
                {
                    continue;
                }

                foreach ((string way, Exit exit) in ways)
                {
                    if (exit.Destination == start || reached.ContainsKey(exit.Destination) || !isUsable(way, exit))
                    {
                        continue;
                    }

                    reached[exit.Destination] = (room, new RouteStep(exit.Command, exit.Destination));
                    queue.Enqueue(exit.Destination);
                }
            }

            if (!reached.ContainsKey(destination))
            {
                return null;
            }

            List<RouteStep> steps = [];

            for (ushort at = destination; at != start; at = reached[at].From)
            {
                steps.Insert(0, reached[at].Step);
            }

            return steps;
        }

        // "The Wizard's Cell" is "wizards cell"
        private static string PlainName(string name)
        {
            string letters = string.Concat(name.ToLowerInvariant().Where(c => c is not ('\'' or '’'))
                                                                  .Select(c => char.IsLetterOrDigit(c) ? c : ' '));

            string[] words = letters.Split(' ', StringSplitOptions.RemoveEmptyEntries);

            return string.Join(' ', words.Length > 1 && words[0] == "the" ? words[1..] : words);
        }

        /// <summary>
        /// A room's name, with its object number added when another known room has the same name. Not for lookalikes: the
        /// model could pass on to the player which one they're in.
        /// </summary>
        private string Label(ushort room)
        {
            string name = names.GetValueOrDefault(room, $"room #{room}");
            bool shared = !lookalikes.Contains(DrawnAs(room)) &&
                          names.Any(other => other.Key != room && other.Value == name);

            return shared ? $"{name} (#{room})" : name;
        }

        /// <summary>
        /// Remembers a room's description, when the game's reply is one: the room's name on its own line,
        /// followed by more text. (A bare name, as games print on revisits, isn't kept.)
        /// </summary>
        private void RecordDescription(ushort room, string name, string gameReply)
        {
            string[] lines = gameReply.Split('\n');
            int nameLine = HeadingLine(name, lines);

            if (nameLine < 0 || nameLine == lines.Length - 1)
            {
                return;
            }

            descriptions[room] = string.Join('\n', lines[nameLine..]).Trim();

            string opening = lines[nameLine + 1].Trim();

            // only as first seen: a room can change, but that doesn't make the player forget which it is
            if (opening.Length > 0 && openings.TryAdd(room, opening))
            {
                FindLookalike(room);
            }
        }

        /// <summary>Whether the player can't tell two rooms apart by what the game says there.</summary>
        private bool LookAlike(ushort room, ushort other)
        {
            if (names[room] != names[other] || !openings.TryGetValue(room, out string? opening) ||
                !openings.TryGetValue(other, out string? otherOpening))
            {
                return false;
            }

            string? line = TellingLine(room);
            string? otherLine = TellingLine(other);

            // nothing of its own in either: then what they have in common is all that there is
            return line == otherLine && (line != null || opening == otherOpening);
        }

        /// <summary>
        /// The first line of a room's description that the game hasn't also printed in a room with another name: that's about the
        /// weather, say, and not about the room. Null if there's none.
        /// </summary>
        private string? TellingLine(ushort room)
        {
            string name = names[room];

            // as first seen, if that will do
            IEnumerable<string> lines = LinesOf(descriptions.GetValueOrDefault(room, "")).Skip(1).Prepend(openings[room]);

            return lines.FirstOrDefault(line => !IsSaidElsewhere(line, name));
        }

        private bool IsSaidElsewhere(string line, string name) =>
            knownLines.Any(room => room.Value.Contains(line) && names[room.Key] != name);

        /// <summary>
        /// Gives rooms that are drawn as another one a place of their own, if it turns out that they don't look like it. The map is
        /// laid out again then: what was found from there is in the wrong place too.
        /// </summary>
        private void SeparateLookalikes()
        {
            List<ushort> apart = [.. drawnAs.Where(pair => !LookAlike(pair.Key, pair.Value)).Select(pair => pair.Key)];

            if (apart.Count == 0)
            {
                return;
            }

            List<ushort> stoodFor = [.. apart.Select(DrawnAs).Distinct()];

            foreach (ushort room in apart)
            {
                drawnAs.Remove(room);
            }

            lookalikes.ExceptWith(stoodFor.Where(room => !drawnAs.ContainsValue(room)));

            // they can still look like each other
            foreach (ushort room in apart)
            {
                FindLookalike(room);
            }

            LayOutAgain();
        }

        /// <summary>
        /// Places all rooms anew by the ways between them, but for the pinned ones and those that keep their distance from them.
        /// </summary>
        private void LayOutAgain()
        {
            grid.RemoveUnpinned();

            List<MapPath> paths = FindPaths();
            List<ushort> waiting = [.. names.Keys.Where(room => DrawnAs(room) == room && !grid.Contains(room))];

            while (waiting.Count > 0)
            {
                // in the order they were found, but not before there's a way to them, if there will be one
                int next = Math.Max(waiting.FindIndex(room => FindWayTo(room, paths) != null), 0);
                ushort room = waiting[next];

                if (FindWayTo(room, paths) is { } way)
                {
                    grid.Place(room, way.From, way.Side, way.Level);
                }
                else
                {
                    grid.Place(room);
                }

                waiting.RemoveAt(next);

                grid.Tidy(paths.Where(path => grid.Contains(path.From) && grid.Contains(path.To)));
            }
        }

        /// <summary>A way to a room from one that has a place: by a compass direction if possible, or else up or down.</summary>
        private (ushort From, MapStep? Side, int Level)? FindWayTo(ushort room, List<MapPath> paths)
        {
            (ushort From, MapStep? Side, int Level)? found = null;

            foreach (MapPath path in paths)
            {
                ushort other = path.From == room ? path.To : path.From;

                if ((path.From != room && path.To != room) || !grid.Contains(other))
                {
                    continue;
                }

                MapStep? side = path.To == room ? path.Heading() : path.Heading()?.Opposite();

                if (side != null && path.Level == 0)
                {
                    return (other, side, 0);
                }

                if (found is null or { Level: 0 })
                {
                    found = (other, null, path.To == room ? path.Level : -path.Level);
                }
            }

            return found;
        }

        /// <summary>Has a room drawn as one found earlier, if there's one that looks the same.</summary>
        private void FindLookalike(ushort room)
        {
            foreach (ushort other in openings.Keys)
            {
                if (other == room || !LookAlike(room, other))
                {
                    continue;
                }

                drawnAs[room] = DrawnAs(other);
                lookalikes.Remove(room);
                lookalikes.Add(DrawnAs(other));

                // it has a place already if the player couldn't see it at first, as in the dark
                grid.Remove(room);

                return;
            }
        }

        /// <summary>Which line of the game's reply is the room's name on its own, or -1.</summary>
        private static int HeadingLine(string name, string[] lines) => Array.FindIndex(lines, line => line.Trim() == name);

        private Dictionary<string, Exit> ExitsOf(ushort room)
        {
            if (!exits.TryGetValue(room, out Dictionary<string, Exit>? ways))
            {
                ways = [];
                exits[room] = ways;
            }

            return ways;
        }

        private static bool IsLook(string command) =>
            command.Trim().ToLowerInvariant() is "l" or "look" or "look around";

        /// <summary>
        /// Whether a command is about going somewhere.
        /// </summary>
        private static bool MeansMoving(string command)
        {
            string typed = Bare(command);

            return ParseDirection(typed) != null ||
                   MovementWords.Any(word => typed == word || typed.StartsWith(word + " "));
        }

        private static bool HasSeveralCommands(string command) =>
            Bare(command).Contains('.') || Bare(command).Contains(" then ");

        private static string Bare(string command) => command.Trim().TrimEnd('.', '!').ToLowerInvariant();

        private static string? ParseDirection(string command) =>
            Directions.GetValueOrDefault(StripMovementVerb(command.Trim().ToLowerInvariant()));

        private static string StripMovementVerb(string command)
        {
            foreach (string verb in MovementVerbs)
            {
                if (command.StartsWith(verb))
                {
                    return command[verb.Length..].Trim();
                }
            }

            return command;
        }

        /// <summary>
        /// The short form of a direction ("southwest" → "sw"), or the direction itself if it has none ("in").
        /// </summary>
        internal static string Abbreviate(string direction) =>
            Directions.FirstOrDefault(entry => entry.Value == direction && entry.Key.Length < direction.Length).Key
            ?? direction;
    }
}
