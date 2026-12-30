namespace ZorkML
{
    /// <summary>A step on the map's grid: X grows to the east and Y to the south.</summary>
    public readonly record struct MapStep(int X, int Y)
    {
        public MapStep Opposite() => new(-X, -Y);

        public bool IsDiagonal() => X != 0 && Y != 0;
    }

    /// <summary>A room the player has been in, and its place on the map's grid.</summary>
    /// <param name="IsPinned">The player has put it there (<c>GameMap.MoveRoom</c>).</param>
    /// <param name="HasLookalikes">It stands for every place that looks like this, or for one that seems to go on: the game
    /// doesn't tell the player which, so nor does the map.</param>
    /// <param name="Things">What the player left there, as they last saw it. Null if there's nothing.</param>
    public record MapRoom(ushort Id, string Name, int X, int Y, bool IsPinned = false, bool HasLookalikes = false,
        IReadOnlyList<string>? Things = null);

    /// <summary>
    /// A way between two rooms that the player has taken, in one direction or both.
    /// </summary>
    /// <param name="FromSide">The compass direction it leaves the first room by. Null if it isn't one, as for "up" or
    /// "enter shack".</param>
    /// <param name="ToSide">The same for the other room, going back. If the player hasn't gone back, the opposite of
    /// <paramref name="FromSide"/>.</param>
    /// <param name="Level">For stairs: 1 if they go down to the second room, and -1 if they go up. 0 if it's something else, or if a
    /// compass direction says where the room is. Only for the layout, so a map from another PC doesn't have it.</param>
    public record MapPath(ushort From, MapStep? FromSide, ushort To, MapStep? ToSide, int Level = 0)
    {
        /// <summary>
        /// Which way the second room lies from the first. Null if there's no telling. The way there and the way back can
        /// disagree. When north leads to a room and west leads back, the room is to the northeast. When only one of them is a
        /// diagonal, as when northeast leads there and west leads back, the diagonal counts for more, as it says
        /// more about where the room is.
        /// </summary>
        public MapStep? Heading()
        {
            MapStep? back = ToSide?.Opposite();

            if (FromSide is not MapStep there)
            {
                return back;
            }

            if (there.IsDiagonal() || back is not MapStep other)
            {
                return there;
            }

            if (other.IsDiagonal())
            {
                return other;
            }

            // around a corner, it's between the two
            MapStep between = new(there.X + other.X, there.Y + other.Y);

            return between.IsDiagonal() ? between : there;
        }
    }

    /// <summary>A way out of a room that its description mentions, and that the player hasn't taken. The map doesn't say where it leads.</summary>
    /// <param name="Side">The compass direction. Null for up or down.</param>
    /// <param name="IsUp">Without a compass direction, whether it's up, and not down.</param>
    public record MapExit(ushort Room, MapStep? Side, bool IsUp = false);

    /// <summary>
    /// What a <c>GameMap</c> knows at one moment, for a front end to draw. It doesn't change, so it can be handed to
    /// another thread.
    /// </summary>
    /// <param name="Current">The player's room, or null if it isn't known.</param>
    public record MapSnapshot(ushort? Current, IReadOnlyList<MapRoom> Rooms, IReadOnlyList<MapPath> Paths, IReadOnlyList<MapExit> Exits)
    {
        public static readonly MapSnapshot Empty = new(null, [], [], []);

        /// <summary>
        /// The rooms that move when the player moves one: itself, and those connected to the rest of the map only through
        /// it. Rooms beyond a pinned one, or in the largest group it connects to, stay.
        /// </summary>
        public HashSet<ushort> MovesWith(ushort room)
        {
            HashSet<ushort> moving = [room];
            HashSet<ushort> seen = [room];
            HashSet<ushort> pinned = [.. Rooms.Where(other => other.IsPinned).Select(other => other.Id)];

            // what the map falls apart into without the room
            List<HashSet<ushort>> groups = [];

            foreach (ushort neighbor in NeighborsOf(room))
            {
                if (seen.Contains(neighbor))
                {
                    continue;
                }

                HashSet<ushort> group = [neighbor];
                Queue<ushort> queue = new([neighbor]);

                while (queue.Count > 0)
                {
                    foreach (ushort next in NeighborsOf(queue.Dequeue()))
                    {
                        if (next != room && group.Add(next))
                        {
                            queue.Enqueue(next);
                        }
                    }
                }

                seen.UnionWith(group);
                groups.Add(group);
            }

            HashSet<ushort>? largest = groups.MaxBy(group => group.Count);

            foreach (HashSet<ushort> group in groups)
            {
                if (group != largest && !group.Overlaps(pinned))
                {
                    moving.UnionWith(group);
                }
            }

            return moving;
        }

        /// <summary>The rooms with a path to or from a room.</summary>
        public IEnumerable<ushort> NeighborsOf(ushort room) =>
            Paths.Where(path => path.From == room || path.To == room)
                 .Select(path => path.From == room ? path.To : path.From);
    }
}
