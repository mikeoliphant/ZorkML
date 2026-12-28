using System.Text.RegularExpressions;

namespace ZorkML.Speech
{
    /// <param name="IsHeading">Whether it's a line with an empty one after it, such as a room's name.</param>
    /// <param name="EndsParagraph">Whether it's the last of a paragraph.</param>
    public record SpokenPart(string Text, bool IsHeading, bool EndsParagraph = false);

    /// <summary>Cuts a text into what's spoken in one go, so that the first part can be heard while the next is made.</summary>
    public static class SentenceSplitter
    {
        // on its own, something as short as "Hi!" doesn't sound right
        private const int MinLength = 20;

        // voices get worse with longer ones
        private const int MaxLength = 200;

        // The end of a sentence, with its quotes, before something that can start the next one. "Halt!" he says goes on in
        // lower case, and isn't cut.
        private static readonly Regex SentenceEnd = new(@"(?<=[.!?][""'\u2019\u201D)]*)(?<!\b(?:Mr|Mrs|Ms|Dr|St)\.)\s+(?=[""'\u2018\u201C(]*[\p{Lu}\d])");

        private static readonly Regex ClauseEnd = new(@"(?<=[,;:\u2014])\s+");

        /// <summary>The sentences, in order. A line always ends one.</summary>
        /// <param name="isJoined">Whether to put sentences together, up to a length that can still be spoken well. Not the first,
        /// which has to be heard soon, and not headings.</param>
        public static IEnumerable<SpokenPart> Split(string text, bool isJoined)
        {
            string joined = "";
            bool isFirst = true;

            foreach (SpokenPart part in SplitSentences(text))
            {
                bool isAlone = !isJoined || part.IsHeading || isFirst;

                if (joined.Length > 0 && (isAlone || joined.Length + 1 + part.Text.Length > MaxLength))
                {
                    yield return new SpokenPart(joined, false);

                    joined = "";
                }

                if (isAlone)
                {
                    yield return part;
                }
                else
                {
                    joined = joined.Length == 0 ? part.Text : $"{joined} {part.Text}";

                    if (part.EndsParagraph)
                    {
                        yield return new SpokenPart(joined, false, true);

                        joined = "";
                    }
                }

                isFirst = isFirst && part.IsHeading;
            }

            if (joined.Length > 0)
            {
                yield return new SpokenPart(joined, false);
            }
        }

        /// <summary>Cuts a sentence between two clauses, for a first part of at most a length if there's one like that, or else the
        /// shortest that sounds right. The rest is empty if it can't be cut.</summary>
        public static (string First, string Remainder) Cut(string sentence, int length)
        {
            int cut = -1;

            foreach (Match space in ClauseEnd.Matches(sentence))
            {
                bool isLongEnough = space.Index >= MinLength && sentence.Length - space.Index > MinLength;

                if (isLongEnough && (cut < 0 || space.Index <= length))
                {
                    cut = space.Index;
                }
            }

            return cut < 0 ? (sentence, "") : (sentence[..cut], sentence[cut..].TrimStart());
        }

        private static IEnumerable<SpokenPart> SplitSentences(string text)
        {
            string[] lines = text.Trim().Split('\n');

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                bool endsParagraph = lines[i].EndsWith(SpeechText.ParagraphEnd);

                if (line.Length == 0)
                {
                    continue;
                }

                if (i + 1 < lines.Length && string.IsNullOrWhiteSpace(lines[i + 1]))
                {
                    yield return new SpokenPart(line, true);

                    continue;
                }

                List<string> parts = [.. Join(SentenceEnd.Split(line), MinLength)
                    .SelectMany(sentence => sentence.Length <= MaxLength ? [sentence] : Join(ClauseEnd.Split(sentence), MaxLength / 2))];

                for (int part = 0; part < parts.Count; part++)
                {
                    yield return new SpokenPart(parts[part], false, endsParagraph && part == parts.Count - 1);
                }
            }
        }

        /// <summary>Puts parts together until they have a length. What's left at the end can be shorter.</summary>
        private static IEnumerable<string> Join(IEnumerable<string> parts, int minLength)
        {
            string joined = "";

            foreach (string part in parts)
            {
                joined = joined.Length == 0 ? part : $"{joined} {part}";

                if (joined.Length >= minLength)
                {
                    yield return joined;

                    joined = "";
                }
            }

            if (joined.Length > 0)
            {
                yield return joined;
            }
        }
    }
}
