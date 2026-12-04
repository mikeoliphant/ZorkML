namespace ZorkML
{
    /// <summary>
    /// Word substitutions learned during play. When a player's command fails and the model's rephrasing of it
    /// succeeds, and the two differ in exactly one word, that word is learned ("x lantern" → "examine lantern"
    /// teaches x → examine) and applied to the player's later input directly, without asking the model.
    /// </summary>
    public class LearnedWords
    {
        private readonly Dictionary<string, string> substitutions = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyDictionary<string, string> Substitutions => substitutions;

        /// <summary>
        /// Applies the learned substitutions to each word of the input.
        /// </summary>
        public string Apply(string input)
        {
            if (substitutions.Count == 0)
            {
                return input;
            }

            IEnumerable<string> words = Words(input).Select(word => substitutions.GetValueOrDefault(word, word));

            return string.Join(' ', words);
        }

        /// <summary>
        /// Learns from a failed command and the rephrasing that worked, if they differ in exactly one word.
        /// Returns the learned pair, if any.
        /// </summary>
        public (string Word, string Replacement)? Learn(string failed, string worked)
        {
            string[] before = Words(failed);
            string[] after = Words(worked);

            if (before.Length != after.Length)
            {
                return null;
            }

            int[] differences = Enumerable.Range(0, before.Length)
                .Where(i => !string.Equals(before[i], after[i], StringComparison.OrdinalIgnoreCase))
                .ToArray();

            if (differences.Length != 1)
            {
                return null;
            }

            string word = before[differences[0]].ToLowerInvariant();
            string replacement = after[differences[0]].ToLowerInvariant();

            substitutions[word] = replacement;

            return (word, replacement);
        }

        private static string[] Words(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }
}
