namespace ZorkML
{
    /// <summary>
    /// Helps the player with a game: answers questions, and suggests a command when the game didn't understand theirs. It never
    /// sends anything to the game itself. <see cref="GameSession"/> decides when it's asked, and tells it what happens.
    /// </summary>
    public interface IGameAssistant : IDisposable
    {
        /// <summary>What it's called; null if it can't help at the moment.</summary>
        string? Name { get; }

        /// <summary>Whether it can help now, which can change during a game. If not, every line goes to the game.</summary>
        bool IsThere { get; }

        /// <summary>Whether the player has just been offered something, and can say yes to it with the next line.</summary>
        bool IsOfferOpen { get; }

        /// <summary>Everything in the game so far, oldest first.</summary>
        IReadOnlyList<string> Texts { get; }

        /// <summary>Raised with a message for the player, such as that something takes a while, or why there's no answer.</summary>
        event Action<string>? Notice;

        /// <summary>Raised with a message for the player when what it remembers can't be saved or restored.</summary>
        event Action<string>? FileProblem;

        /// <summary>A game has started, with this text.</summary>
        void Begin(string introText);

        /// <summary>Goes on with a game from an earlier time, instead of <see cref="Begin"/>.</summary>
        /// <param name="memory">What it remembered then (<see cref="KeepMemory"/>). Null if nothing.</param>
        /// <param name="lastTexts">What the game printed last, for when that's all there is.</param>
        /// <param name="offersRecap">Whether to offer the story so far (<see cref="OfferRecap"/>).</param>
        void Continue(byte[]? memory, string lastTexts, bool offersRecap);

        /// <summary>What it remembers of the game, to be kept for <see cref="Continue"/>.</summary>
        byte[] KeepMemory();

        /// <summary>
        /// Asks the player whether they want to hear the story so far, if they're just back in a game that has one. Returns the
        /// question, or nothing. The answer is the next line.
        /// </summary>
        string OfferRecap();

        /// <summary>Takes a line as the answer to an open offer, which is closed by any line. Null if it isn't an answer.</summary>
        Task<OfferAnswer?> AnswerOfferAsync(string line);

        /// <summary>Forgets an open offer.</summary>
        void DropOffer();

        /// <summary>Sums up the whole game so far.</summary>
        Task<string> TellStoryAsync();

        /// <summary>Whether a common command is likely to be about what the assistant said last: "x it", or a yes or no.</summary>
        bool IsAboutReply(string command, bool isAnswer);

        /// <summary>
        /// Puts the name of the thing in place of a pronoun, if the player may mean something that the assistant said. Returns the
        /// suggestion, or null if the command should go to the game as it is.
        /// </summary>
        Task<string?> ResolvePronounAsync(string line);

        /// <summary>Answers a question that the game hasn't seen.</summary>
        Task<string> AnswerAsync(string question);

        /// <summary>
        /// Helps with a line that the game didn't act on, while the player can go on. Returns what to tell them, which may be nothing,
        /// or null if it was cancelled: then it's as if it had never been asked.
        /// </summary>
        /// <param name="gameReply">What the game said to it, which the player has seen.</param>
        Task<string?> HelpAsync(string line, ZText gameReply, CancellationToken cancellationToken);

        /// <summary>The player went on before they were shown the help that there was: forgets it.</summary>
        void TakeBackHelp();

        /// <summary>The game has replied to a line. Not all of them are to be remembered: see <see cref="Remember"/>.</summary>
        /// <param name="hasMoved">Whether the player is in another room now.</param>
        void NoteCommand(string command, ZText gameReply, bool hasMoved);

        /// <summary>The player pressed a key that the game waited for.</summary>
        void NoteKey(string key, ZText gameReply);

        /// <summary>Remembers a command and the game's reply as a part of the story, after the player has seen it.</summary>
        void Remember(string command, ZText gameReply);

        /// <summary>The game was saved to a file: what's remembered goes with it.</summary>
        void SaveMemory(string savePath);

        /// <summary>The game was restored from a file: goes back to what was remembered then.</summary>
        void RestoreMemory(string savePath);

        /// <summary>The player has undone something: goes back to what was remembered before it.</summary>
        /// <param name="memory">From <see cref="KeepMemory"/>.</param>
        void GoBack(byte[] memory);

        /// <summary>The game starts over.</summary>
        void Forget();
    }

    /// <summary>What comes of the player's answer to an offer.</summary>
    /// <param name="Command">What to send to the game, or null for nothing.</param>
    /// <param name="Reply">What to tell the player.</param>
    public record OfferAnswer(string? Command = null, string Reply = "");

    /// <summary>Tells which lines are for an assistant, by their words.</summary>
    public static class AssistantRequest
    {
        private static readonly string[] SummaryRequests =
            ["summary", "recap", "summarize", "give me a summary", "summarize the story", "the story so far", "story so far"];

        private static readonly string[] QuestionWords =
        [
            "what", "where", "which", "who", "whom", "whose", "why", "how", "when",
            "can", "could", "should", "would", "will", "is", "are", "am", "do", "does", "did", "have", "has",
        ];

        /// <summary>Whether a line asks for a summary of the whole game so far: "summary".</summary>
        public static bool IsSummary(string line) =>
            SummaryRequests.Contains(line.Trim().TrimEnd('.', '!', '?'), StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Whether the player is asking something rather than asking for something to be done: a question mark, or a
        /// question word first ("what directions can I go").
        /// </summary>
        public static bool IsQuestion(string input)
        {
            if (input.Contains('?'))
            {
                return true;
            }

            string first = input.TrimStart().Split(' ', 2)[0].TrimEnd(',');

            // "what's", "where's"
            if (first.EndsWith("'s") || first.EndsWith("’s"))
            {
                first = first[..^2];
            }

            // "do what the frogs said" and "have a look around" are requests, unlike "do I need it" and "have I been here"
            if (first.ToLowerInvariant() is "do" or "have" &&
                WordsOf(input).ElementAtOrDefault(1) is "a" or "an" or "what" or "it" or "that" or "this" or "some")
            {
                return false;
            }

            return QuestionWords.Contains(first, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>The words of a line, in lower case.</summary>
        public static string[] WordsOf(string line) =>
            line.ToLowerInvariant().Split([' ', '.', ',', '!'], StringSplitOptions.RemoveEmptyEntries);
    }
}
