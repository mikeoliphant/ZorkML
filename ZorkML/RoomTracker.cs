namespace ZorkML
{
    /// <summary>What a <see cref="RoomTracker"/> has learned, to go on from in another run of the game.</summary>
    public record KeptRooms(ushort Player, int RoomDepth, ushort NamedRoom);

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
    /// Rooms are at the top of the tree in Inform games, but under a container object in Infocom's. The first time
    /// the player is inside a room named by a heading, its depth from the top is noted, and from then on the
    /// player's ancestor at that depth is the room: dark rooms (with no heading) and vehicles (the player's parent
    /// being the boat, not the room) included.
    /// </para>
    /// </remarks>
    internal class RoomTracker
    {
        private readonly ZGame game;
        private readonly int entriesAddress;
        private readonly int entrySize;

        private readonly Dictionary<ushort, int> votes = [];
        private ushort player;
        private int roomDepth = -1;

        // before the player is known: the room the output last named (when exactly one object has that name)
        private ushort namedRoom;

        public RoomTracker(ZGame game)
        {
            this.game = game;

            // the object table starts with default property values (31 words in V1-3, 63 later), then the entries
            int table = game.ReadWord(0x0A);
            bool small = game.Version <= 3;

            entriesAddress = table + (small ? 31 : 63) * 2;
            entrySize = small ? 9 : 14;

            ObjectCount = CountObjects();
        }

        public int ObjectCount { get; }

        /// <summary>The player object, once it has been learned; 0 before.</summary>
        public ushort Player => player;

        /// <summary>The player's room, or 0 if it isn't known yet.</summary>
        public ushort Room
        {
            get
            {
                if (player == 0 || roomDepth < 0)
                {
                    return namedRoom;
                }

                List<ushort> chain = Chain(player, Parent);

                return roomDepth < chain.Count ? chain[roomDepth] : namedRoom;
            }
        }

        public KeptRooms Keep() => new(player, roomDepth, namedRoom);

        public void Restore(KeptRooms kept)
        {
            player = kept.Player;
            roomDepth = kept.RoomDepth;
            namedRoom = kept.NamedRoom;

            votes.Clear();

            if (player != 0)
            {
                votes[player] = 1;
            }
        }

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
        /// for the game's opening text).
        /// </summary>
        public void Update(ushort[]? before, string output)
        {
            HashSet<string> lines = HeadingCandidates(output);

            if (lines.Count == 0)
            {
                return;
            }

            ushort named = FindNamedRoom(lines);

            if (named != 0)
            {
                namedRoom = named;
            }

            if (before != null)
            {
                Vote(before, lines);
            }

            if (player != 0 && roomDepth < 0)
            {
                LearnRoomDepth(lines);
            }
        }

        /// <summary>
        /// Votes for each object that moved into a room named in the output, from outside it.
        /// </summary>
        private void Vote(ushort[] before, HashSet<string> lines)
        {
            bool voted = false;

            for (ushort obj = 1; obj <= ObjectCount; obj++)
            {
                if (Parent(obj) == before[obj])
                {
                    continue;
                }

                List<ushort> now = Chain(obj, Parent);
                List<ushort> then = Chain(obj, o => before[o]);

                // the chain ends with the object itself; what's above it is where it is
                bool arrived = now.Take(now.Count - 1).Any(room => !then.Contains(room) && IsNamed(room, lines));

                if (arrived)
                {
                    votes[obj] = votes.GetValueOrDefault(obj) + 1;
                    voted = true;
                }
            }

            if (!voted)
            {
                return;
            }

            // the most votes wins, and the current choice stays while it's one of them. Objects that follow the
            // player about (a companion, or a game's helper object) tie with it, but are in the same room anyway;
            // between new equals, one carrying something, as the player usually is.
            int best = votes.Values.Max();

            if (votes.GetValueOrDefault(player) == best)
            {
                return;
            }

            HashSet<ushort> holders = [.. Snapshot()];
            ushort choice = votes.Where(vote => vote.Value == best)
                .OrderByDescending(vote => holders.Contains(vote.Key))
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
            string name = game.GetObjectName(obj).Trim();

            return name.Length > 0 && lines.Contains(name);
        }

        /// <summary>
        /// The output's lines that could be room headings: each line, and the part before ", " or " (" as in
        /// "Reservoir, in the magic boat" or "Kitchen (on the chair)".
        /// </summary>
        private static HashSet<string> HeadingCandidates(string output)
        {
            HashSet<string> lines = [];

            foreach (string raw in output.Split('\n'))
            {
                string line = raw.Trim();

                if (line.Length == 0 || line.Length > 80)
                {
                    continue;
                }

                lines.Add(line);

                int cut = line.IndexOfAny([',', '(']);

                if (cut > 0)
                {
                    lines.Add(line[..cut].Trim());
                }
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

        private ushort Parent(ushort obj)
        {
            if (obj == 0 || obj > ObjectCount)
            {
                return 0;
            }

            int entry = entriesAddress + (obj - 1) * entrySize;

            return game.Version <= 3 ? game.ReadByte(entry + 4) : game.ReadWord(entry + 6);
        }

        /// <summary>
        /// The number of objects: the table has no count, but entries end where the first property table starts.
        /// </summary>
        private int CountObjects()
        {
            int firstProperties = int.MaxValue;
            int count = 0;

            while (entriesAddress + count * entrySize < firstProperties && count < 65535)
            {
                int entry = entriesAddress + count * entrySize;

                firstProperties = Math.Min(firstProperties, game.ReadWord(entry + entrySize - 2));
                count++;
            }

            return count;
        }
    }
}
