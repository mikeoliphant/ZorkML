using System.Text;

namespace ZorkML
{
    /// <summary>
    /// A map of the game built from watching play: which command leads from which room to which, and the most
    /// recent description of each room. Rooms are identified by their object number, read from memory, so rooms
    /// that share a name stay apart.
    /// </summary>
    public class GameMap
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

        private static readonly string[] MovementVerbs = ["go ", "walk ", "run ", "head "];

        // room -> way out (a direction, or the command used) -> exit, in the order rooms were found
        private readonly Dictionary<ushort, Dictionary<string, Exit>> exits = [];
        private readonly Dictionary<ushort, string> names = [];
        private readonly Dictionary<ushort, string> descriptions = [];

        /// <param name="Command">What to send to the game to take this exit.</param>
        private record Exit(ushort Destination, bool Inferred, string Command);

        /// <summary>One step of a route: the command to send, and the room it should lead to.</summary>
        public record RouteStep(string Command, ushort Room);

        public record Route(ushort Destination, string Label, List<RouteStep> Steps, bool Guessed);

        /// <summary>
        /// Updates the map after a command, given the status before and after it, and the game's reply.
        /// </summary>
        public void Record(ZStatusLine? before, string command, ZStatusLine? after, string gameReply)
        {
            if (after == null)
            {
                return;
            }

            names[after.LocationId] = after.Location;

            // games often describe a room briefly on later visits, so only an explicit look replaces a description
            if (IsLook(command) || !descriptions.ContainsKey(after.LocationId))
            {
                RecordDescription(after.LocationId, after.Location, gameReply);
            }

            if (before == null)
            {
                return;
            }

            names[before.LocationId] = before.Location;

            string? direction = ParseDirection(command);

            if (before.LocationId == after.LocationId)
            {
                // the move failed, so a guessed exit this way was wrong
                if (direction != null && exits.TryGetValue(before.LocationId, out Dictionary<string, Exit>? from) &&
                    from.TryGetValue(direction, out Exit? guess) && guess.Inferred)
                {
                    from.Remove(direction);
                }

                return;
            }

            // Any command that changed the location is a way between the two rooms. It's keyed by direction when it
            // is one, but replayed exactly as typed: games differ in which direction words they accept (Enchanter
            // knows "sw" but not "southwest").
            string typed = command.Trim().ToLowerInvariant();
            string way = direction ?? typed;

            ExitsOf(before.LocationId)[way] = new Exit(after.LocationId, Inferred: false, Command: typed);

            // guess that the opposite direction leads back, unless that's already known, written the same way as
            // the command that was typed (abbreviated or not)
            if (direction != null && Opposites.TryGetValue(direction, out string? back) &&
                !ExitsOf(after.LocationId).ContainsKey(back))
            {
                bool abbreviated = StripMovementVerb(typed).Length < direction.Length;
                string backCommand = abbreviated ? Abbreviate(back) : back;

                ExitsOf(after.LocationId)[back] = new Exit(before.LocationId, Inferred: true, Command: backCommand);
            }
        }

        /// <summary>
        /// Describes the map and the current room, for the model.
        /// </summary>
        public string Describe(ZStatusLine? current)
        {
            if (current == null)
            {
                return "";
            }

            StringBuilder text = new();

            text.AppendLine($"You are in: {Label(current.LocationId)}");

            List<Route> routes = FindRoutes(current.LocationId);

            if (routes.Count > 0)
            {
                text.AppendLine("Known rooms you can goto, with the route (\"probably\" means part of it is untried):");

                foreach (Route route in routes)
                {
                    string steps = string.Join(", ", route.Steps.Select(step => step.Command));

                    text.AppendLine($"- {route.Label}: {steps}{(route.Guessed ? " (probably)" : "")}");
                }
            }

            if (descriptions.TryGetValue(current.LocationId, out string? description))
            {
                text.AppendLine("The current room's most recent description:");
                text.AppendLine(description);
            }

            return text.ToString().Trim();
        }

        /// <summary>
        /// The shortest known route from a room to the room with the given label (or name, if that's unique).
        /// </summary>
        public Route? FindRoute(ushort start, string destination)
        {
            List<Route> routes = FindRoutes(start);

            Route? exact = routes.FirstOrDefault(route =>
                string.Equals(route.Label, destination.Trim(), StringComparison.OrdinalIgnoreCase));

            if (exact != null)
            {
                return exact;
            }

            List<Route> byName = routes.Where(route =>
                string.Equals(names[route.Destination], destination.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

            return byName.Count == 1 ? byName[0] : null;
        }

        /// <summary>
        /// The shortest known route from a room to each room reachable from it, found breadth-first.
        /// </summary>
        public List<Route> FindRoutes(ushort start)
        {
            // room -> (previous room, way taken from it, whether any step so far was a guess)
            Dictionary<ushort, (ushort From, string Way, bool Guessed)> reached = new() { [start] = (start, "", false) };
            Queue<ushort> queue = new([start]);

            while (queue.Count > 0)
            {
                ushort room = queue.Dequeue();

                if (!exits.TryGetValue(room, out Dictionary<string, Exit>? ways))
                {
                    continue;
                }

                foreach ((string way, Exit exit) in ways)
                {
                    if (reached.ContainsKey(exit.Destination))
                    {
                        continue;
                    }

                    reached[exit.Destination] = (room, way, reached[room].Guessed || exit.Inferred);
                    queue.Enqueue(exit.Destination);
                }
            }

            List<Route> routes = [];

            foreach ((ushort room, (_, _, bool guessed)) in reached)
            {
                if (room == start)
                {
                    continue;
                }

                List<RouteStep> steps = [];

                for (ushort at = room; at != start; at = reached[at].From)
                {
                    (ushort from, string way, _) = reached[at];

                    steps.Insert(0, new RouteStep(exits[from][way].Command, at));
                }

                routes.Add(new Route(room, Label(room), steps, guessed));
            }

            return routes;
        }

        /// <summary>
        /// A room's name, with its object number added when another known room has the same name.
        /// </summary>
        private string Label(ushort room)
        {
            string name = names.GetValueOrDefault(room, $"room #{room}");
            bool shared = names.Any(other => other.Key != room && other.Value == name);

            return shared ? $"{name} (#{room})" : name;
        }

        /// <summary>
        /// Remembers a room's description, when the game's reply is one: the room's name on its own line,
        /// followed by more text. (A bare name, as games print on revisits, isn't kept.)
        /// </summary>
        private void RecordDescription(ushort room, string name, string gameReply)
        {
            string[] lines = gameReply.Split('\n');
            int nameLine = Array.FindIndex(lines, line => line.Trim() == name);

            if (nameLine < 0 || nameLine == lines.Length - 1)
            {
                return;
            }

            descriptions[room] = string.Join('\n', lines[nameLine..]).Trim();
        }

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
        private static string Abbreviate(string direction) =>
            Directions.FirstOrDefault(entry => entry.Value == direction && entry.Key.Length < direction.Length).Key
            ?? direction;
    }
}
