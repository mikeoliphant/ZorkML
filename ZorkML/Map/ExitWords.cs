using System.Text.RegularExpressions;

namespace ZorkML
{
    /// <summary>
    /// Finds the directions that a room's description mentions, in English: "north", "northern", "a north-south corridor", "in all
    /// directions". Whether there's an exit that way is another matter.
    /// </summary>
    public static partial class ExitWords
    {
        public static readonly string[] Compass =
            ["north", "south", "east", "west", "northeast", "northwest", "southeast", "southwest"];

        public static bool IsDiagonal(string direction) => direction.Length > "north".Length;

        /// <summary>The directions as whole words, such as "northeast", and "up" and "down".</summary>
        public static HashSet<string> FindIn(string description)
        {
            HashSet<string> found = [];

            foreach (Match letter in Letters().Matches(description))
            {
                found.Add(Compass.First(direction => direction[0] == char.ToLowerInvariant(letter.Value[0])));
            }

            // "north-east" is one direction
            string text = TwoWords().Replace(description.ToLowerInvariant(), "$1");

            foreach (Match word in Directions().Matches(text))
            {
                found.Add(word.Groups[1].Value);
            }

            if (AllDirections().IsMatch(text))
            {
                found.UnionWith(Compass);
            }

            return found;
        }

        // as in "E/W Canyon"
        [GeneratedRegex(@"\b[NSEW](?=/[NSEW]\b)|(?<=\b[NSEW]/)[NSEW]\b")]
        private static partial Regex Letters();

        [GeneratedRegex(@"\b(north|south)[- ](?=(east|west))")]
        private static partial Regex TwoWords();

        [GeneratedRegex(@"\b(northeast|northwest|southeast|southwest|north|south|east|west|up|down)(?:ern|erly|wards?|ernmost|stairs)?\b")]
        private static partial Regex Directions();

        [GeneratedRegex(@"\b(all|every|any) directions?\b")]
        private static partial Regex AllDirections();
    }
}
