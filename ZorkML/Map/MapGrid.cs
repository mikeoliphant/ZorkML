namespace ZorkML
{
    /// <summary>
    /// Gives each room of a map a place on a grid, in the order rooms are found: a room is put next to the one the player
    /// came from, on the side they left by. If that place is taken, the rooms from there on move over by one to make room,
    /// so rooms already placed keep their directions from each other. <see cref="Tidy"/> then closes the gaps this leaves.
    /// </summary>
    /// <remarks>
    /// The player can put a room somewhere else, which pins it. Pinned rooms never move from each other, and nor do a pinned
    /// room and the ones it was connected to when it was put there: the player chose that distance.
    /// </remarks>
    public class MapGrid
    {
        /// <summary>How far apart parts of the map are that aren't known to connect.</summary>
        private const int PartGap = 2;

        private readonly Dictionary<ushort, (int X, int Y)> places = [];

        // each pinned room, with the rooms that keep their distance from it
        private readonly Dictionary<ushort, HashSet<ushort>> pins = [];

        public (int X, int Y) this[ushort room] => places[room];

        public bool Contains(ushort room) => places.ContainsKey(room);

        public bool IsPinned(ushort room) => pins.ContainsKey(room);

        /// <summary>The rooms that keep their distance from a pinned one. Null if it isn't pinned.</summary>
        public IReadOnlySet<ushort>? PinnedTo(ushort room) => pins.GetValueOrDefault(room);

        /// <summary>Puts a room exactly where it was before, when a map is loaded.</summary>
        /// <param name="pinnedTo">See <see cref="PinnedTo"/>.</param>
        public void Restore(ushort room, int x, int y, IEnumerable<ushort>? pinnedTo)
        {
            places[room] = (x, y);

            if (pinnedTo != null)
            {
                pins[room] = [.. pinnedTo];
            }
        }

        public void Clear()
        {
            places.Clear();
            pins.Clear();
        }

        /// <summary>
        /// Moves a room, with others that come along, and pins it. If its new place is taken by a pinned room, it goes to the
        /// nearest free one; any other room there makes way.
        /// </summary>
        /// <param name="moving">The rooms to move, the room itself included.</param>
        /// <param name="neighbors">The rooms it's connected to.</param>
        public void Pin(ushort room, int dx, int dy, IReadOnlySet<ushort> moving, IEnumerable<ushort> neighbors)
        {
            Dictionary<ushort, (int X, int Y)> wanted = moving.ToDictionary(id => id,
                id => (places[id].X + dx, places[id].Y + dy));

            foreach (ushort id in moving)
            {
                places.Remove(id);
            }

            (int x, int y) = wanted[room];

            if (places.Any(place => place.Value == (x, y) && IsPinned(place.Key)))
            {
                (x, y) = NearestFree(x, y);
            }

            // the rooms in the way (at most one: no two share a place)
            List<ushort> inTheWay = [.. places.Where(place => place.Value == (x, y)).Select(place => place.Key)];

            foreach (ushort id in inTheWay)
            {
                places.Remove(id);
            }

            places[room] = (x, y);

            foreach (ushort id in moving.Where(id => id != room))
            {
                places[id] = places.ContainsValue(wanted[id]) ? NearestFree(wanted[id].X, wanted[id].Y) : wanted[id];
            }

            foreach (ushort id in inTheWay)
            {
                places[id] = NearestFree(x, y);
            }

            pins[room] = [.. neighbors];
        }

        /// <summary>Takes a room off the grid.</summary>
        public void Remove(ushort room)
        {
            places.Remove(room);
            pins.Remove(room);

            foreach (HashSet<ushort> neighbors in pins.Values)
            {
                neighbors.Remove(room);
            }
        }

        /// <summary>Takes all rooms off the grid but the pinned ones, and those that keep their distance from them.</summary>
        public void RemoveUnpinned()
        {
            HashSet<ushort> staying = [.. pins.Keys, .. pins.Values.SelectMany(neighbors => neighbors)];

            foreach (ushort room in places.Keys.Where(room => !staying.Contains(room)).ToList())
            {
                places.Remove(room);
            }
        }

        /// <summary>Lets a pinned room be moved again when the map is tidied.</summary>
        public void Unpin(ushort room) => pins.Remove(room);

        /// <summary>Whether some rooms can move from the others without moving a pinned room from what it's to stay with.</summary>
        private bool CanMove(Func<ushort, bool> isMoving)
        {
            bool? pinsMove = null;

            foreach ((ushort pinned, HashSet<ushort> neighbors) in pins)
            {
                bool moves = isMoving(pinned);

                if (moves != (pinsMove ?? moves) || neighbors.Any(neighbor => isMoving(neighbor) != moves))
                {
                    return false;
                }

                pinsMove = moves;
            }

            return true;
        }

        /// <summary>
        /// Places a room with no known way to it: the first one, or one the player was moved to. Does nothing if it has a
        /// place already.
        /// </summary>
        public void Place(ushort room)
        {
            if (places.ContainsKey(room))
            {
                return;
            }

            if (places.Count == 0)
            {
                places[room] = (0, 0);

                return;
            }

            int left = places.Values.Min(place => place.X);
            int right = places.Values.Max(place => place.X);
            int top = places.Values.Min(place => place.Y);
            int bottom = places.Values.Max(place => place.Y);

            // below a wide map, and beside a tall one
            places[room] = (right - left >= bottom - top) ? (left, bottom + PartGap) : (right + PartGap, top);
        }

        /// <summary>
        /// Places a room the player went to from another. Does nothing if it has a place already.
        /// </summary>
        /// <param name="side">The compass direction taken, or null if it wasn't one: the room then goes to the nearest free
        /// place.</param>
        /// <param name="level">Without a compass direction, 1 if the way went down, and -1 if it went up: the free place is then below
        /// or above. Otherwise 0.</param>
        public void Place(ushort room, ushort from, MapStep? side, int level = 0)
        {
            if (places.ContainsKey(room))
            {
                return;
            }

            (int x, int y) = places[from];

            if (side is not MapStep step)
            {
                places[room] = NearestFree(x, y, level);

                return;
            }

            (int X, int Y) wanted = (x + step.X, y + step.Y);

            if (places.ContainsValue(wanted) && !MakeRoom(wanted, step))
            {
                wanted = NearestFree(wanted.X, wanted.Y);
            }

            places[room] = wanted;
        }

        /// <summary>
        /// Moves every room at the place or beyond it by one, along one axis. The room being left is on the near side, so
        /// it stays. Does nothing, and returns false, if pinned rooms prevent it.
        /// </summary>
        private bool MakeRoom((int X, int Y) wanted, MapStep step)
        {
            bool isAcross = step.X != 0;

            HashSet<ushort> beyond = [.. places.Where(place => isAcross
                ? (step.X > 0 ? place.Value.X >= wanted.X : place.Value.X <= wanted.X)
                : (step.Y > 0 ? place.Value.Y >= wanted.Y : place.Value.Y <= wanted.Y)).Select(place => place.Key)];

            if (!CanMove(beyond.Contains))
            {
                return false;
            }

            foreach (ushort room in beyond)
            {
                (int x, int y) = places[room];

                places[room] = isAcross ? (x + step.X, y) : (x, y + step.Y);
            }

            return true;
        }

        /// <summary>Closes the gaps that making room leaves, and brings parts together that turned out to connect.</summary>
        public void Tidy(IEnumerable<MapPath> paths) => MapTidier.Tidy(places, paths, CanMove);

        /// <param name="level">1 for a place below, -1 for one above, and 0 for any.</param>
        private (int X, int Y) NearestFree(int x, int y, int level = 0)
        {
            HashSet<(int, int)> taken = [.. places.Values];

            for (int distance = 1; ; distance++)
            {
                (int X, int Y)? best = null;
                int bestLength = int.MaxValue;

                for (int dy = -distance; dy <= distance; dy++)
                {
                    for (int dx = -distance; dx <= distance; dx++)
                    {
                        int length = dx * dx + dy * dy;

                        if (length < bestLength && (level == 0 || Math.Sign(dy) == level) && !taken.Contains((x + dx, y + dy)))
                        {
                            best = (x + dx, y + dy);
                            bestLength = length;
                        }
                    }
                }

                if (best is (int, int) place)
                {
                    return place;
                }
            }
        }
    }
}
