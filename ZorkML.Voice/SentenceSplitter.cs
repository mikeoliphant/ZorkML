using System.Text.RegularExpressions;

namespace ZorkML.Voice
{
    /// <param name="IsHeading">Whether it's a line with an empty one after it, such as a room's name.</param>
    public record SpokenPart(string Text, bool IsHeading);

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
                }

                isFirst = isFirst && part.IsHeading;
            }

            if (joined.Length > 0)
            {
                yield return new SpokenPart(joined, false);
            }
        }

        private static IEnumerable<SpokenPart> SplitSentences(string text)
        {
            string[] lines = text.Trim().Split('\n', StringSplitOptions.TrimEntries);

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];

                if (line.Length == 0)
                {
                    continue;
                }

                if (i + 1 < lines.Length && lines[i + 1].Length == 0)
                {
                    yield return new SpokenPart(line, true);

                    continue;
                }

                foreach (string sentence in Join(SentenceEnd.Split(line), MinLength))
                {
                    if (sentence.Length <= MaxLength)
                    {
                        yield return new SpokenPart(sentence, false);

                        continue;
                    }

                    foreach (string part in Join(ClauseEnd.Split(sentence), MaxLength / 2))
                    {
                        yield return new SpokenPart(part, false);
                    }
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
