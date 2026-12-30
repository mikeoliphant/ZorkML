using System.Numerics;

namespace ZorkML
{
    /// <summary>
    /// Closes gaps in a map's layout, and opens them where a direction needs it. It moves groups of rooms, one move at a time,
    /// as long as that makes the map better: everything beyond a row or a column, a branch that hangs on a single path, a part
    /// that isn't connected to the rest, or a room on the wrong side of another with all that has to move along.
    /// </summary>
    /// <remarks>
    /// A move never puts two rooms on one place, or turns a path that runs in the direction the player took into one that
    /// doesn't. Better means, in this order: fewer faults (lines that pass behind rooms or cross each other, and paths that
    /// run the wrong way, or up to a room that isn't above), shorter paths, a smaller map, and rooms closer to the top left (which is what brings separate
    /// parts together). Rooms the player has pinned limit which groups can move.
    /// </remarks>
    public class MapTidier
    {
        // half a room's box, as a part of the distance between places, for telling what a line passes. A front end that draws
        // boxes with other proportions still gets a proper map, only not one checked for its own lines
        private const float HalfBoxX = 0.37f;
        private const float HalfBoxY = 0.27f;

        // how bad each fault is. A line behind a room looks like a way into it, so that's the worst
        private const int BehindCost = 4;
        private const int WrongWayCost = 2;
        private const int WrongLevelCost = 1;
        private const int CrossingCost = 1;

        // a step across takes more room on the screen than one down
        private const int StepCostX = 9;
        private const int StepCostY = 5;

        /// <summary>How far from where its path wants it a branch may be put.</summary>
        private const int MaxOff = 5;

        // the places around one, itself included, nearest first
        private static readonly (int X, int Y)[] Nearby =
        [
            .. from x in Enumerable.Range(-MaxOff, MaxOff * 2 + 1)
               from y in Enumerable.Range(-MaxOff, MaxOff * 2 + 1)
               orderby Math.Abs(x) * StepCostX + Math.Abs(y) * StepCostY
               select (x, y),
        ];

        private readonly ushort[] rooms;
        private readonly Dictionary<ushort, int> indexes = [];
        private readonly Func<Func<ushort, bool>, bool> canMove;
        private readonly (int X, int Y)[] places;
        private readonly (int From, int To, MapPath Path, Heading? Heading)[] paths;

        /// <summary>On which side of the first room of a path the second one should be.</summary>
        /// <param name="IsLevel">For up and down: only above or below counts, and not how far to the side.</param>
        private readonly record struct Heading(int X, int Y, bool IsLevel);

        private readonly record struct Cost(int Faults, int Length, int Size, int Spread) : IComparable<Cost>
        {
            public int CompareTo(Cost other) =>
                (Faults, Length, Size, Spread).CompareTo((other.Faults, other.Length, other.Size, other.Spread));
        }

        private MapTidier(Dictionary<ushort, (int X, int Y)> layout, IEnumerable<MapPath> layoutPaths,
            Func<Func<ushort, bool>, bool> canMove)
        {
            this.canMove = canMove;

            rooms = [.. layout.Keys];
            places = [.. layout.Values];

            for (int i = 0; i < rooms.Length; i++)
            {
                indexes[rooms[i]] = i;
            }

            paths = [.. layoutPaths.Select(path => (indexes[path.From], indexes[path.To], path,
                HeadingOf(path)))];
        }

        private static Heading? HeadingOf(MapPath path)
        {
            if (path.Level != 0)
            {
                return new Heading(0, path.Level, IsLevel: true);
            }

            return path.Heading() is MapStep side ? new Heading(side.X, side.Y, IsLevel: false) : null;
        }

        /// <summary>Tidies a layout: the rooms' places are changed in the dictionary.</summary>
        /// <param name="canMove">Says whether a group may move from the other rooms, given what tells if a room is in it.</param>
        public static void Tidy(Dictionary<ushort, (int X, int Y)> layout, IEnumerable<MapPath> paths,
            Func<Func<ushort, bool>, bool> canMove)
        {
            MapTidier tidier = new(layout, paths, canMove);

            tidier.Run();

            for (int i = 0; i < tidier.rooms.Length; i++)
            {
                layout[tidier.rooms[i]] = tidier.places[i];
            }
        }

        private void Run()
        {
            Cost cost = CostNow();

            // each move lowers the cost, so this ends
            while (MoveOne(ref cost))
            {
            }
        }

        /// <summary>Makes the first move found that's an improvement. False if there's none left.</summary>
        private bool MoveOne(ref Cost cost)
        {
            foreach ((bool[] group, int dx, int dy) in Moves())
            {
                if (!canMove(room => group[indexes[room]]) || !FitsMoved(group, dx, dy) || TurnsPath(group, dx, dy))
                {
                    continue;
                }

                Move(group, dx, dy);

                Cost newCost = CostNow();

                if (newCost.CompareTo(cost) < 0)
                {
                    cost = newCost;

                    return true;
                }

                Move(group, -dx, -dy);
            }

            return false;
        }

        private IEnumerable<(bool[] Group, int Dx, int Dy)> Moves()
        {
            // everything from a row or a column on, one back
            foreach (int row in places.Select(place => place.Y).Distinct().Order().Skip(1).ToList())
            {
                yield return ([.. places.Select(place => place.Y >= row)], 0, -1);
            }

            foreach (int column in places.Select(place => place.X).Distinct().Order().Skip(1).ToList())
            {
                yield return ([.. places.Select(place => place.X >= column)], -1, 0);
            }

            // a branch, straight to where its path wants it or as near to that as it fits, or a step closer
            for (int i = 0; i < paths.Length; i++)
            {
                (int from, int to, _, Heading? heading) = paths[i];

                bool[] branch = Connected(to, i);

                // it's no branch if it's connected in another way too
                if (branch[from])
                {
                    continue;
                }

                int dx = places[to].X - places[from].X;
                int dy = places[to].Y - places[from].Y;

                bool isLong = Math.Max(Math.Abs(dx), Math.Abs(dy)) > 1;

                // without a direction, any place next to the other room will do
                Heading side = heading ?? default;

                bool isAside = side.IsLevel && dx != 0;

                if (isLong || isAside || (heading != null && !Runs(dx, dy, side)))
                {
                    foreach ((int x, int y) in Nearby)
                    {
                        yield return (branch, side.X - dx + x, side.Y - dy + y);
                    }
                }

                if (isLong)
                {
                    yield return (branch, -Math.Sign(dx), -Math.Sign(dy));
                    yield return (branch, -Math.Sign(dx), 0);
                    yield return (branch, 0, -Math.Sign(dy));
                }
            }

            // a part of its own, up or to the left
            bool[] seen = new bool[rooms.Length];

            for (int i = 0; i < rooms.Length; i++)
            {
                if (seen[i])
                {
                    continue;
                }

                bool[] part = Connected(i, -1);

                for (int j = 0; j < rooms.Length; j++)
                {
                    seen[j] |= part[j];
                }

                yield return (part, 0, -1);
                yield return (part, -1, 0);
            }

            foreach ((bool[] Group, int Dx, int Dy) push in Pushes())
            {
                yield return push;
            }
        }

        /// <summary>
        /// The moves that would put the rooms of each path that runs the wrong way right, across, down or both, by moving
        /// one of them and what it pushes along. This opens gaps: a room that lies southwest of one room and northwest of
        /// another needs a row between them.
        /// </summary>
        private IEnumerable<(bool[] Group, int Dx, int Dy)> Pushes()
        {
            foreach ((int from, int to, _, Heading? heading) in paths)
            {
                int x = places[to].X - places[from].X;
                int y = places[to].Y - places[from].Y;

                if (heading is not Heading side || Runs(x, y, side))
                {
                    continue;
                }

                // no more than it takes to be on the right side
                int dx = side.IsLevel || Math.Sign(x) == side.X ? 0 : side.X - x;
                int dy = Math.Sign(y) == side.Y ? 0 : side.Y - y;

                (int, int)[] steps = dx != 0 && dy != 0 ? [(dx, dy), (dx, 0), (0, dy)] : [(dx, dy)];

                foreach ((int stepX, int stepY) in steps)
                {
                    if (Pushed(to, from, stepX, stepY) is bool[] ahead)
                    {
                        yield return (ahead, stepX, stepY);
                    }

                    if (Pushed(from, to, -stepX, -stepY) is bool[] behind)
                    {
                        yield return (behind, -stepX, -stepY);
                    }
                }
            }
        }

        /// <summary>
        /// The rooms that have to move along with one: those in the way, and those that would otherwise end up on the wrong
        /// side of a room that moves. Null if that includes the one that's to stay.
        /// </summary>
        private bool[]? Pushed(int room, int staying, int dx, int dy)
        {
            bool[] group = new bool[rooms.Length];
            Queue<int> queue = new([room]);

            Dictionary<(int, int), int> roomAt = [];

            for (int i = 0; i < places.Length; i++)
            {
                roomAt[places[i]] = i;
            }

            group[room] = true;

            while (queue.Count > 0)
            {
                int moved = queue.Dequeue();

                if (moved == staying)
                {
                    return null;
                }

                (int X, int Y) place = (places[moved].X + dx, places[moved].Y + dy);

                if (roomAt.TryGetValue(place, out int inTheWay) && !group[inTheWay])
                {
                    group[inTheWay] = true;
                    queue.Enqueue(inTheWay);
                }

                foreach ((int from, int to, _, Heading? heading) in paths)
                {
                    int other = from == moved ? to : from;

                    if ((from != moved && to != moved) || group[other] || heading is not Heading side)
                    {
                        continue;
                    }

                    int x = places[to].X - places[from].X;
                    int y = places[to].Y - places[from].Y;
                    int sign = to == moved ? 1 : -1;

                    if (Runs(x, y, side) && !Runs(x + dx * sign, y + dy * sign, side))
                    {
                        group[other] = true;
                        queue.Enqueue(other);
                    }
                }
            }

            return group;
        }

        /// <summary>The rooms connected to one, without using one of the paths.</summary>
        private bool[] Connected(int room, int withoutPath)
        {
            bool[] connected = new bool[rooms.Length];
            connected[room] = true;

            bool grew = true;

            while (grew)
            {
                grew = false;

                for (int i = 0; i < paths.Length; i++)
                {
                    (int from, int to, _, _) = paths[i];

                    if (i != withoutPath && connected[from] != connected[to])
                    {
                        connected[from] = true;
                        connected[to] = true;
                        grew = true;
                    }
                }
            }

            return connected;
        }

        private void Move(bool[] group, int dx, int dy)
        {
            for (int i = 0; i < places.Length; i++)
            {
                if (group[i])
                {
                    places[i] = (places[i].X + dx, places[i].Y + dy);
                }
            }
        }

        private bool FitsMoved(bool[] group, int dx, int dy)
        {
            HashSet<(int, int)> taken = [];

            for (int i = 0; i < places.Length; i++)
            {
                if (!taken.Add(group[i] ? (places[i].X + dx, places[i].Y + dy) : places[i]))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Whether a move would have a path that runs the right way run another. Up and down may, if that's better for the
        /// rest.</summary>
        private bool TurnsPath(bool[] group, int dx, int dy)
        {
            foreach ((int from, int to, _, Heading? heading) in paths)
            {
                if (group[from] == group[to] || heading is not { IsLevel: false } side)
                {
                    continue;
                }

                int sign = group[to] ? 1 : -1;
                int x = places[to].X - places[from].X;
                int y = places[to].Y - places[from].Y;

                if (Runs(x, y, side) && !Runs(x + dx * sign, y + dy * sign, side))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool Runs(int x, int y, Heading side) =>
            Math.Sign(y) == side.Y && (side.IsLevel || Math.Sign(x) == side.X);

        private Cost CostNow()
        {
            int faults = Overlaps();
            int length = 0;

            foreach ((int from, int to, _, Heading? heading) in paths)
            {
                int x = places[to].X - places[from].X;
                int y = places[to].Y - places[from].Y;

                length += Math.Abs(x) * StepCostX + Math.Abs(y) * StepCostY;

                if (heading is Heading side && !Runs(x, y, side))
                {
                    faults += side.IsLevel ? WrongLevelCost : WrongWayCost;
                }
            }

            int left = places.Min(place => place.X);
            int top = places.Min(place => place.Y);

            int size = (places.Max(place => place.X) - left) * StepCostX + (places.Max(place => place.Y) - top) * StepCostY;
            int spread = places.Sum(place => (place.X - left) * StepCostX + (place.Y - top) * StepCostY);

            return new Cost(faults, length, size, spread);
        }

        /// <summary>What lines that pass behind rooms they don't lead to, or cross each other, add to the faults.</summary>
        private int Overlaps()
        {
            (Vector2 From, Vector2 To)[] lines = [.. paths.Select(path => (End(path.From, path.Path.FromSide),
                End(path.To, path.Path.ToSide)))];

            int overlaps = 0;

            for (int i = 0; i < lines.Length; i++)
            {
                for (int room = 0; room < places.Length; room++)
                {
                    if (room != paths[i].From && room != paths[i].To && PassesBehind(lines[i].From, lines[i].To, places[room]))
                    {
                        overlaps += BehindCost;
                    }
                }

                for (int j = 0; j < i; j++)
                {
                    if (Cross(lines[i].From, lines[i].To, lines[j].From, lines[j].To))
                    {
                        overlaps += CrossingCost;
                    }
                }
            }

            return overlaps;
        }

        private Vector2 End(int room, MapStep? side)
        {
            Vector2 middle = new(places[room].X, places[room].Y);

            return side is MapStep step ? middle + new Vector2(step.X * HalfBoxX, step.Y * HalfBoxY) : middle;
        }

        private static bool PassesBehind(Vector2 from, Vector2 to, (int X, int Y) place)
        {
            float first = 0;
            float last = 1;

            return Clip(from.X, to.X - from.X, place.X, HalfBoxX, ref first, ref last) &&
                   Clip(from.Y, to.Y - from.Y, place.Y, HalfBoxY, ref first, ref last) &&
                   last - first > 0.0001f;
        }

        // cuts the part of a line from first to last to what's within a box, along one axis. False if nothing is
        private static bool Clip(float start, float delta, float middle, float half, ref float first, ref float last)
        {
            if (Math.Abs(delta) < 0.0001f)
            {
                return Math.Abs(start - middle) < half - 0.0001f;
            }

            float enter = (middle - half - start) / delta;
            float leave = (middle + half - start) / delta;

            first = Math.Max(first, Math.Min(enter, leave));
            last = Math.Min(last, Math.Max(enter, leave));

            return first < last;
        }

        private static bool Cross(Vector2 a, Vector2 b, Vector2 c, Vector2 d) =>
            Turn(a, b, c) * Turn(a, b, d) < 0 && Turn(c, d, a) * Turn(c, d, b) < 0;

        private static float Turn(Vector2 a, Vector2 b, Vector2 c) =>
            (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
    }
}
