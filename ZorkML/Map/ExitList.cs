using System.Text.RegularExpressions;

namespace ZorkML
{
    /// <summary>
    /// "exits": tells the player the ways out of their room, in games that don't have a command for it. It takes no time in the game.
    /// </summary>
    /// <remarks>
    /// Only what the player can know: the exits that the game mentions, and the ways they've taken. Those that don't lead anywhere now are
    /// left out.
    /// </remarks>
    public partial class ExitList(IGame game, GameMap map, IShadowGame shadow)
    {
        // "obvious", as there can be others that the game hasn't mentioned
        private const string NoneKnown = "There are no obvious exits.";

        private static readonly string[] Order = [.. ExitWords.Compass, "up", "down", "in", "out"];

        /// <summary>Whether a line asks for the exits.</summary>
        public static bool IsRequest(string line) => Request().IsMatch(line);

        /// <summary>What to tell the player. It can be read aloud, so it's short.</summary>
        public async Task<string> DescribeAsync()
        {
            // a door can have been opened since the game described the room
            await shadow.FindExitsAsync(game, map);

            if (game.Location is not ZLocation room)
            {
                return NoneKnown;
            }

            IReadOnlyCollection<string> known = map.KnownExits(room, out bool hasLookalikes);

            // which of them work here would tell one room of a maze from another
            IReadOnlyCollection<string> ways = hasLookalikes ? known : await shadow.FindWorkingAsync(game, known);

            if (ways.Count == 0)
            {
                return NoneKnown;
            }

            List<string> list = [.. ways.OrderBy(way => Array.IndexOf(Order, way))];
            string where = hasLookalikes ? " in rooms like this" : "";

            return list.Count == 1
                ? $"The only obvious exit{where} is {list[0]}."
                : $"Obvious exits{where} are {string.Join(", ", list.SkipLast(1))} and {list[^1]}.";
        }

        [GeneratedRegex(@"^\s*exits[\s.!,]*$", RegexOptions.IgnoreCase)]
        private static partial Regex Request();
    }
}
