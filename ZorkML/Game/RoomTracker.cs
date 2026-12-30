using System.Text.RegularExpressions;

namespace ZorkML
{
    /// <summary>What a <see cref="RoomTracker"/> has learned, to go on from in another run of the game.</summary>
    /// <param name="Heading">The last room heading that the game printed. Null if none was recognized.</param>
    /// <param name="Names">What the game calls the rooms whose objects have no name.</param>
    /// <param name="Votes">How often each object moved as the player would have. Null in older files.</param>
    public record KeptRooms(ushort Player, int RoomDepth, ushort NamedRoom, string? Heading = null,
        Dictionary<ushort, string>? Names = null, Dictionary<ushort, int>? Votes = null);

    /// <summary>
    /// Works out which room the player is in from the object tree, for games of any version: V1-3 games keep the
    /// location in global 0, but later ones keep it wherever they like. Every game keeps the player inside the room
    /// object, though, so it's found by learning which object is the player and how deep rooms sit in the tree.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The player is the object that moves into the room whose name the game then prints as a heading: after each
    /// command, every object whose parent changed to somewhere inside a room named by a line of the output gets a
    /// vote. Other objects move too (an item taken, a companion that follows), but only the player moves with
    /// every room change.
    /// </para>
    /// <para>
    /// In some games the objects have no names (all of Dialog's, for example): their code prints the name. Then the heading is
    /// recognized by its looks instead, and when it's another one than before, the room is taken to be where most of the
    /// objects that moved went. A room's name is the heading that was printed in it.
    /// </para>
    /// <para>
    /// Rooms are at the top of the tree in Inform games, but under a container object in Infocom's. The first time
    /// the player is inside a room named by a heading, its depth from the top is noted, and from then on the
    /// player's ancestor at that depth is the room: dark rooms (with no heading) and vehicles (the player's parent
    /// being the boat, not the room) included.
    /// </para>
    /// </remarks>
    internal partial class RoomTracker
    {
        private const int MaxHeadingLength = 80;

        private readonly IObjectTree tree;

        private readonly Dictionary<ushort, int> votes = [];
        private ushort player;
        private int roomDepth = -1;

        // before the player is known: the room the output last named (when exactly one object has that name)
        private ushort namedRoom;

        // the last room heading printed, and the headings of the rooms whose objects have no name
        private string? heading;
        private readonly Dictionary<ushort, string> headings = [];

        // every object's parent before the last command. Null if that was in another time.
        private ushort[]? lastParents;

        public RoomTracker(IObjectTree tree)
        {
            this.tree = tree;
        }

        private int ObjectCount => tree.Count;

        /// <summary>The player object, once it has been learned; 0 before.</summary>
        public ushort Player => player;

        /// <summary>The player's room, or 0 if it isn't known yet.</summary>
        public ushort Room => RoomIn(Parent) is ushort room and not 0 ? room : namedRoom;

        /// <summary>
        /// The room that the player was in before the last command, as far as is known now: the command may have been what showed
        /// which object is the player. 0 if it isn't known.
        /// </summary>
        public ushort RoomBefore { get; private set; }

        /// <summary>What the game calls a room. Empty if that isn't known (yet).</summary>
        public string NameOf(ushort room)
        {
            string name = ObjectName(room);

            return name.Length > 0 ? name : headings.GetValueOrDefault(room, "");
        }

        public KeptRooms Keep() =>
            new(player, roomDepth, namedRoom, heading, new Dictionary<ushort, string>(headings), new Dictionary<ushort, int>(votes));

        public void Restore(KeptRooms kept)
        {
            player = kept.Player;
            roomDepth = kept.RoomDepth;
            namedRoom = kept.NamedRoom;
            heading = kept.Heading;

            RoomBefore = 0;
            lastParents = null;

            headings.Clear();

            foreach ((ushort room, string name) in kept.Names ?? [])
            {
                headings[room] = name;
            }

            votes.Clear();

            foreach ((ushort obj, int count) in kept.Votes ?? [])
            {
                votes[obj] = count;
            }

            if (player != 0)
            {
                votes.TryAdd(player, 1);
            }
        }

        /// <summary>The objects that were in the player before the last command, and aren't now.</summary>
        public List<ushort> FindThingsLetGo()
        {
            List<ushort> found = [];

            if (player == 0 || lastParents is not ushort[] before)
            {
                return found;
            }

            for (ushort obj = 1; obj <= ObjectCount; obj++)
            {
                if (obj != player && Chain(obj, o => before[o]).Contains(player) && !Chain(obj, Parent).Contains(player))
                {
                    found.Add(obj);
                }
            }

            return found;
        }

        public ThingPlace FindThing(ushort thing)
        {
            List<ushort> chain = Chain(thing, Parent);

            // the last one is the thing itself
            List<ushort> around = chain[..Math.Max(chain.Count - 1, 0)];
            ushort holder = Parent(thing);

            return new ThingPlace(ThingName(thing), around, player != 0 && around.Contains(player), holder, ThingName(holder));
        }

        /// <summary>What a thing is called. For rooms, <see cref="NameOf"/> goes by what the game prints instead.</summary>
        private string ThingName(ushort thing) => ObjectName(thing) is { Length: > 0 } name ? name : tree.InformNameOf(thing);

        /// <summary>Every object's parent, indexed by object number (index 0 is unused).</summary>
        public ushort[] Snapshot()
        {
            ushort[] parents = new ushort[ObjectCount + 1];

            for (ushort obj = 1; obj <= ObjectCount; obj++)
            {
                parents[obj] = Parent(obj);
            }

            return parents;
        }

        /// <summary>
        /// Learns from a command's output: <paramref name="before"/> is the snapshot from before the command (null
        /// for the game's opening text, and when the game went to another time, as after a restore).
        /// </summary>
        /// <param name="upperWindow">The upper window's lines, where most games have a status line that starts with the room.</param>
        public void Update(ushort[]? before, ZText output, IReadOnlyList<string> upperWindow)
        {
            lastParents = before;

            if (before == null)
            {
                // the last heading was in another place and time
                heading = null;
            }

            HashSet<string> lines = HeadingCandidates(output.Text);
            string? status = StatusRoom(upperWindow);
            string? newHeading = FindHeading(output, status);

            // the status line first: a room's text can have a line that names another
            ushort named = status == null ? (ushort)0 : FindNamedRoom([status]);

            if (named == 0)
            {
                named = FindNamedRoom(lines);
            }

            if (named != 0)
            {
                namedRoom = named;
            }

            if (before != null && !VoteByName(before, lines) && newHeading != null && heading != null && newHeading != heading)
            {
                VoteByMove(before);
            }

            if (player != 0 && roomDepth < 0)
            {
                LearnRoomDepth(lines);
            }

            RoomBefore = before == null ? (ushort)0 : RoomIn(obj => before[obj]);

            // where the player was when the last heading was printed, if that wasn't known at the time
            if (RoomBefore != 0 && heading != null)
            {
                headings.TryAdd(RoomBefore, heading);
            }

            if (newHeading != null)
            {
                heading = newHeading;

                NameRoom(Room, newHeading, isSure: status != null);
            }
        }

        /// <summary>Notes what the game calls a room.</summary>
        /// <param name="isSure">Whether the name can replace one from before.</param>
        private void NameRoom(ushort room, string name, bool isSure)
        {
            if (room == 0)
            {
                return;
            }

            // A dark room has a heading that says so. Once that's been seen in two rooms, it doesn't replace a name.
            bool isShared = headings.Any(other => other.Key != room && other.Value == name);

            if (!headings.ContainsKey(room) || (isSure && !isShared))
            {
                headings[room] = name;
            }
        }

        /// <summary>The player's room in a tree, or 0 if the player isn't known, or isn't in a room.</summary>
        private ushort RoomIn(Func<ushort, ushort> parentOf)
        {
            if (player == 0 || roomDepth < 0)
            {
                return 0;
            }

            List<ushort> chain = Chain(player, parentOf);

            // the last one is the player
            return roomDepth < chain.Count - 1 ? chain[roomDepth] : (ushort)0;
        }

        /// <summary>
        /// Votes for each object that moved into a room named in the output, from outside it.
        /// </summary>
        /// <returns>Whether there were any.</returns>
        private bool VoteByName(ushort[] before, HashSet<string> lines)
        {
            List<ushort> arrived = [];

            for (ushort obj = 1; obj <= ObjectCount; obj++)
            {
                if (Parent(obj) == before[obj])
                {
                    continue;
                }

                List<ushort> now = Chain(obj, Parent);
                List<ushort> then = Chain(obj, o => before[o]);

                // the chain ends with the object itself; what's above it is where it is
                if (now.Take(now.Count - 1).Any(room => !then.Contains(room) && IsNamed(room, lines)))
                {
                    arrived.Add(obj);
                }
            }

            Vote(arrived);

            return arrived.Count > 0;
        }

        /// <summary>
        /// Votes for each object that moved to the same place as most, for when the player went to another room, but no object has
        /// that room's name.
        /// </summary>
        private void VoteByMove(ushort[] before)
        {
            var places = Enumerable.Range(1, ObjectCount)
                .Select(obj => (ushort)obj)
                .Where(obj => Parent(obj) != before[obj] && Parent(obj) != 0)
                .GroupBy(Parent)
                .OrderByDescending(place => place.Count())
                .Take(2)
                .ToList();

            // with a tie, any of them could be the room
            if (places.Count == 0 || (places.Count == 2 && places[0].Count() == places[1].Count()))
            {
                return;
            }

            ushort room = places[0].Key;

            // also what's inside of what moved, as the player may be
            List<ushort> arrived = [.. Enumerable.Range(1, ObjectCount)
                .Select(obj => (ushort)obj)
                .Where(obj => obj != room && Chain(obj, Parent).Contains(room) && !Chain(obj, o => before[o]).Contains(room))];

            Vote(arrived);

            if (roomDepth < 0 && arrived.Contains(player))
            {
                roomDepth = Chain(room, Parent).Count - 1;
            }
        }

        private void Vote(List<ushort> arrived)
        {
            if (arrived.Count == 0)
            {
                return;
            }

            foreach (ushort obj in arrived)
            {
                votes[obj] = votes.GetValueOrDefault(obj) + 1;
            }

            // the most votes wins, and the current choice stays while it's one of them. Objects that follow the
            // player about (a companion, or a game's helper object) tie with it, but are in the same room anyway;
            // between new equals, one carrying something, as the player usually is, rather than what it carries.
            int best = votes.Values.Max();

            if (votes.GetValueOrDefault(player) == best)
            {
                return;
            }

            HashSet<ushort> holders = [.. Snapshot()];
            ushort choice = votes.Where(vote => vote.Value == best)
                .OrderByDescending(vote => holders.Contains(vote.Key))
                .ThenBy(vote => Chain(vote.Key, Parent).Count)
                .First().Key;

            if (choice != player)
            {
                player = choice;
                roomDepth = -1;
            }
        }

        private void LearnRoomDepth(HashSet<string> lines)
        {
            List<ushort> chain = Chain(player, Parent);

            // the deepest named ancestor: a room inside a container (or a vehicle named like its room) still counts
            for (int depth = chain.Count - 2; depth >= 0; depth--)
            {
                if (IsNamed(chain[depth], lines))
                {
                    roomDepth = depth;

                    return;
                }
            }
        }

        /// <summary>The one object with children named by a line of the output, or 0.</summary>
        private ushort FindNamedRoom(HashSet<string> lines)
        {
            HashSet<ushort> parents = [];

            for (ushort obj = 1; obj <= ObjectCount; obj++)
            {
                parents.Add(Parent(obj));
            }

            ushort found = 0;

            foreach (ushort obj in parents)
            {
                if (obj == 0 || !IsNamed(obj, lines))
                {
                    continue;
                }

                if (found != 0)
                {
                    return 0;
                }

                found = obj;
            }

            return found;
        }

        private bool IsNamed(ushort obj, HashSet<string> lines)
        {
            string name = ObjectName(obj);

            return name.Length > 0 && lines.Contains(name);
        }

        /// <summary>
        /// An object's name, if it has one that's meant for the player. Inform 6 gives an object without one its name in the
        /// source code, in parentheses.
        /// </summary>
        private string ObjectName(ushort obj)
        {
            string name = tree.NameOf(obj).Trim();

            return name.StartsWith('(') && name.EndsWith(')') ? "" : name;
        }

        /// <summary>
        /// The room heading in the output, recognized by its looks: a line that the status line starts with too, or without a
        /// status line, the first one that's all in bold (which other text can be too, such as a loud noise). Null if there's none.
        /// </summary>
        private static string? FindHeading(ZText output, string? status)
        {
            string text = output.Text;
            ZTextStyle[] styles = output.CharStyles();
            int start = 0;

            foreach (string line in text.Split('\n'))
            {
                int lineStart = start;

                start += line.Length + 1;

                string name = WithoutDetails(line);

                if (name.Length == 0 || line.Length > MaxHeadingLength)
                {
                    continue;
                }

                bool isHeading = status != null
                    ? name == status
                    : Enumerable.Range(0, line.Length)
                        .All(i => char.IsWhiteSpace(line[i]) || styles[lineStart + i].HasFlag(ZTextStyle.Bold));

                if (isHeading)
                {
                    return name;
                }
            }

            return null;
        }

        /// <summary>
        /// What the status line starts with, up to the first gap: the room, in most games. Null without a status line.
        /// </summary>
        private static string? StatusRoom(IReadOnlyList<string> upperWindow)
        {
            string? line = upperWindow.FirstOrDefault(line => !string.IsNullOrWhiteSpace(line));

            return line == null ? null : WithoutDetails(Gap().Split(line.Trim())[0]);
        }

        [GeneratedRegex(@"\s{2,}")]
        private static partial Regex Gap();

        /// <summary>
        /// A room heading without what can follow the name, as in "Reservoir, in the magic boat" or "Kitchen (on the chair)".
        /// </summary>
        private static string WithoutDetails(string line)
        {
            int cut = line.IndexOfAny([',', '(']);

            return (cut > 0 ? line[..cut] : line).Trim();
        }

        /// <summary>The output's lines that could be room headings: each line, whole and without details.</summary>
        private static HashSet<string> HeadingCandidates(string output)
        {
            HashSet<string> lines = [];

            foreach (string raw in output.Split('\n'))
            {
                string line = raw.Trim();

                if (line.Length == 0 || line.Length > MaxHeadingLength)
                {
                    continue;
                }

                lines.Add(line);
                lines.Add(WithoutDetails(line));
            }

            return lines;
        }

        /// <summary>The object's ancestors from the top of the tree down to the object itself.</summary>
        private static List<ushort> Chain(ushort obj, Func<ushort, ushort> parentOf)
        {
            List<ushort> chain = [];

            // bounded, in case a game's tree is mid-change or corrupt
            for (ushort current = obj; current != 0 && chain.Count < 32; current = parentOf(current))
            {
                chain.Add(current);
            }

            chain.Reverse();

            return chain;
        }

        private ushort Parent(ushort obj) => tree.Parent(obj);
    }
}
