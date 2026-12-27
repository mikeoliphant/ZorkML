using System.Text.RegularExpressions;

namespace ZorkML.Voice
{
    /// <summary>Makes text for reading aloud out of text to look at.</summary>
    public class SpeechText
    {
        internal const string OfferEnd = "(y for yes)";

        /// <summary>At the end of a paragraph's last line: Unicode's paragraph separator, as an empty line means a heading.</summary>
        internal const char ParagraphEnd = '\u2029';

        // the rooms seen, whose names are read as headings
        private readonly HashSet<string> roomNames = [];

        public void AddRoom(string name) => roomNames.Add(name);

        /// <summary>
        /// A text as it should be read: each line ends a sentence, a room's name has an empty line after it, which makes it a
        /// heading, a paragraph ends with <see cref="ParagraphEnd"/>, and there are no keys to press.
        /// </summary>
        public string Format(string text)
        {
            text = Regex.Replace(text, @"\s*" + Regex.Escape(OfferEnd), "");

            List<string> lines = [];
            bool isAfterHeading = false;

            foreach (string line in text.Split('\n').Select(line => line.Trim(' ', '\r', '*', '>')))
            {
                if (!line.Any(char.IsLetterOrDigit))
                {
                    // the pause after a heading is longer already
                    if (lines.Count > 0 && !isAfterHeading && !lines[^1].EndsWith(ParagraphEnd))
                    {
                        lines[^1] += ParagraphEnd;
                    }

                    continue;
                }

                isAfterHeading = roomNames.Contains(line);

                lines.Add(isAfterHeading ? line + ".\n"
                        : char.IsLetterOrDigit(line[^1]) ? line + "."
                        : line);
            }

            return string.Join("\n", lines);
        }
    }
}
