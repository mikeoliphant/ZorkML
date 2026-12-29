using System.Text.RegularExpressions;

namespace ZorkML
{
    /// <summary>
    /// "goto kitchen": walks to a room that the player has been in, by the ways on the map, with the commands that they would type
    /// themselves. It stops when the player ends up somewhere else, or when the game asks something. Not for the dark, or for
    /// anything new: the player sees what happens on the way, and can undo it.
    /// </summary>
    public class Walker(IGame game, GameMap map, IShadowGame shadow)
    {
        // as heard, it's two words
        private static readonly Regex Goto = new(@"^\s*(?<verb>goto|go\s+to)\b\s*(?<place>.*?)[\s.!,]*$", RegexOptions.IgnoreCase);

        // when it could be any of several
        private const int MaxChoices = 4;

        private const string UnknownStart = "The map doesn't know where you are.";
        private const string AlreadyThere = "You're already there.";

        /// <summary>
        /// The place that a line says to go to, or null if the line is for the game. "goto" never is, but "go to" can mean something to
        /// a game, so that's only taken for a place that's on the map.
        /// </summary>
        public static string? PlaceIn(string line, GameMap map)
        {
            Match match = Goto.Match(line);

            if (!match.Success)
            {
                return null;
            }

            string place = match.Groups["place"].Value;
            bool isOneWord = match.Groups["verb"].Length == "goto".Length;

            return isOneWord || map.FindRooms(place).Count > 0 ? place : null;
        }

        /// <summary>
        /// Goes there. Only to be used while the game waits for a command.
        /// </summary>
        /// <param name="sendAsync">Sends a command to the game as if the player had typed it, and puts it on the map (<see
        /// cref="GameMap.RecordTurn"/>).</param>
        /// <returns>What to tell the player: why they aren't there. Empty if they are. It's short, as it can be read aloud.</returns>
        public async Task<string> WalkAsync(string place, Func<string, Task> sendAsync)
        {
            if (place.Length == 0)
            {
                return "Name a place to go to.";
            }

            if (game.Location is not ZLocation start)
            {
                return UnknownStart;
            }

            if (FindDestination(place, start, out string problem) is not ZLocation destination)
            {
                return problem;
            }

            return await WalkAsync(start, destination, sendAsync);
        }

        /// <summary>Goes to a room that was chosen on the map, which may have the same name as another.</summary>
        public async Task<string> WalkAsync(ZLocation destination, Func<string, Task> sendAsync)
        {
            if (game.Location is not ZLocation start)
            {
                return UnknownStart;
            }

            if (map.IsLookalike(destination.Id))
            {
                return LooksLikeOthers(destination);
            }

            return start.Id == destination.Id ? AlreadyThere : await WalkAsync(start, destination, sendAsync);
        }

        private async Task<string> WalkAsync(ZLocation start, ZLocation destination, Func<string, Task> sendAsync)
        {
            if (map.FindRoute(start.Id, destination.Id) is not List<GameMap.RouteStep> route)
            {
                return map.IsLookalike(start.Id) ? "The map isn't sure where you are." : $"There's no known way to {destination.Name}.";
            }

            foreach (GameMap.RouteStep step in route)
            {
                await sendAsync(step.Command);

                if (game.IsFinished)
                {
                    return "";
                }

                if (game.Location?.Id != step.Room)
                {
                    return "Stopped. That didn't lead there.";
                }

                // also when the player has died there
                if (!await shadow.IsAtCommandPromptAsync(game))
                {
                    return "Stopped.";
                }

                if (step.Room == destination.Id)
                {
                    break;
                }
            }

            return "";
        }

        private static string LooksLikeOthers(ZLocation room) => $"Several places look like {room.Name}.";

        private ZLocation? FindDestination(string place, ZLocation start, out string problem)
        {
            IReadOnlyList<ZLocation> rooms = map.FindRooms(place);

            problem = "";

            if (rooms.Count == 0)
            {
                problem = $"\"{place}\" isn't on the map.";

                return null;
            }

            // saying which would give away what the player has to find out
            if (rooms.FirstOrDefault(room => map.IsLookalike(room.Id)) is ZLocation lookalike)
            {
                problem = LooksLikeOthers(lookalike);

                return null;
            }

            // of several, it isn't the one that they're in
            List<ZLocation> others = [.. rooms.Where(room => room.Id != start.Id)];

            if (others.Count == 0)
            {
                problem = AlreadyThere;

                return null;
            }

            if (others.Count == 1)
            {
                return others[0];
            }

            string[] names = [.. others.Select(room => room.Name).Distinct(StringComparer.OrdinalIgnoreCase)];

            problem = names.Length < others.Count
                ? $"There's more than one {others.GroupBy(room => room.Name, StringComparer.OrdinalIgnoreCase).First(same => same.Count() > 1).Key}."
                : $"It could be {string.Join(", ", names.Take(Math.Min(names.Length, MaxChoices) - 1))} or {(names.Length > MaxChoices ? "others" : names[^1])}.";

            return null;
        }
    }
}
