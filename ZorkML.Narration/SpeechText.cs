namespace ZorkML.Narration
{
    /// <summary>Makes text for reading aloud out of text to look at.</summary>
    public class SpeechText
    {
        /// <summary>At the end of a paragraph's last line: Unicode's paragraph separator, as an empty line means a heading.</summary>
        public const char ParagraphEnd = '\u2029';

        // lines to be read as headings
        private readonly HashSet<string> headings = [];

        public void AddHeading(string line) => headings.Add(line);

        /// <summary>
        /// A text as it should be read: each line ends a sentence, a heading has an empty line after it, which makes it one,
        /// and a paragraph ends with <see cref="ParagraphEnd"/>.
        /// </summary>
        public string Format(string text)
        {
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

                isAfterHeading = headings.Contains(line);

                lines.Add(isAfterHeading ? line + ".\n"
                        : char.IsLetterOrDigit(line[^1]) ? line + "."
                        : line);
            }

            return string.Join("\n", lines);
        }
    }
}
