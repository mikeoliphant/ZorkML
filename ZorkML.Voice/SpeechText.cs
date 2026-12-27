using System.Text.RegularExpressions;

namespace ZorkML.Voice
{
    /// <summary>Makes text for reading aloud out of text to look at.</summary>
    public class SpeechText
    {
        internal const string OfferEnd = "(y for yes)";

        // the rooms seen, whose names are read as headings
        private readonly HashSet<string> roomNames = [];

        public void AddRoom(string name) => roomNames.Add(name);

        /// <summary>
        /// A text as it should be read: each line ends a sentence, a room's name has an empty line after it, which makes it a
        /// heading, and there are no keys to press.
        /// </summary>
        public string Format(string text)
        {
            text = Regex.Replace(text, @"\s*" + Regex.Escape(OfferEnd), "");

            IEnumerable<string> lines = text.Split('\n')
                                            .Select(line => line.Trim(' ', '\r', '*', '>'))
                                            .Where(line => line.Any(char.IsLetterOrDigit))
                                            .Select(line => roomNames.Contains(line) ? line + ".\n"
                                                          : char.IsLetterOrDigit(line[^1]) ? line + "."
                                                          : line);

            return string.Join("\n", lines);
        }
    }
}
