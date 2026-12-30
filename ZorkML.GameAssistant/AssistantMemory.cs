using Microsoft.Extensions.AI;

namespace ZorkML.GameAssistant
{
    /// <summary>
    /// What the model knows of the game so far, which is the start of every prompt. When it gets long, the model summarizes the
    /// oldest half in the background. If it gets too big for the context window all the same, the oldest half is dropped.
    /// </summary>
    /// <remarks>
    /// The model only has to read what's new as long as the start of the prompt stays the same; changing anything there
    /// makes it read the rest again, which can take a minute. So half is taken at once, to make that rare.
    /// A long history that it hasn't read yet, as when a game is picked up again, is read in the background, in pieces. Until that's
    /// done, a question interrupts it (<see cref="PauseReading"/>), and can be asked with only the latest turns
    /// (<see cref="EarlyPrompt"/>).
    /// </remarks>
    public class AssistantMemory
    {
        /// <summary>
        /// Tokens of the context window kept free of history: the system prompt, the current request with the
        /// room's description, and the model's steps.
        /// </summary>
        private const int ReservedTokens = 5000;

        /// <summary>
        /// Characters per token, for estimating the history's size. English text is nearer 4; this is lower to be
        /// safe, since a prompt that doesn't fit gets no answer.
        /// </summary>
        private const int CharsPerToken = 3;

        /// <summary>
        /// Characters per token as measured in play, and the tokens of a prompt that aren't history, for telling how big a
        /// prompt really is.
        /// </summary>
        private const double MeasuredCharsPerToken = 3.7;

        private const int MeasuredOtherTokens = 2000;

        /// <summary>
        /// How much of the history the model reads at once in the background, in characters: about 1000 tokens, which take 2 to 8
        /// seconds on a graphics card. After each piece, it can go on from there.
        /// </summary>
        private const int PieceChars = 3500;

        /// <summary>Less than this isn't worth reading ahead: the next question does it.</summary>
        private const int MinUnreadChars = 1000;

        /// <summary>With more than this unread, a question isn't kept waiting for it, also if nothing is being read.</summary>
        private const int MaxUnreadChars = 12000;

        /// <summary>How much of the latest turns an early question gets.</summary>
        private const int EarlyChars = 4000;

        /// <summary>The start of a prompt, up to some turn.</summary>
        public record Part(string? Summary, IReadOnlyList<List<ChatMessage>> Turns);

        private readonly IChatClient chatClient;
        private readonly string systemPrompt;
        private readonly ChatOptions readAheadOptions;
        private readonly int maxChars;

        // the first turn is the game's opening text, which is never summarized or dropped
        private readonly List<List<ChatMessage>> history = [];

        // the turns that aren't in the history any more, for making better summaries some day, and what stands in for them
        private readonly List<List<ChatMessage>> pastTurns = [];
        private string? summary;

        // the summary being written, of this many turns after the first. Null if none is.
        private readonly HistorySummarizer summarizer;
        private Task<string?>? newSummary;
        private int summarizedTurns;

        // how big the history can get before its oldest half is summarized
        private readonly int summarizeAtChars;
        private int nextSummaryChars;

        // stops the summary being written
        private CancellationTokenSource? background;

        // stops reading ahead
        private CancellationTokenSource? reading;

        // the longest prompt that the model has read, and can go on from. Null if it has read nothing
        private Part? read;

        // it was behind when it began to read, and hasn't finished yet
        private bool isCatchingUp;

        // held to look at or change what's remembered: help in the background can still be ending when the player has gone on
        private readonly object gate = new();

        /// <param name="readAheadOptions">As for a question, so that the model can use what it has read, but for an answer that's
        /// as short as can be.</param>
        /// <param name="contextSize">The model's context window in tokens.</param>
        /// <param name="summarizeAtTokens">How big a prompt can get before the oldest half is summarized. Null for never.</param>
        public AssistantMemory(IChatClient chatClient, string systemPrompt, ChatOptions readAheadOptions, int contextSize,
            int? summarizeAtTokens)
        {
            this.chatClient = chatClient;
            this.systemPrompt = systemPrompt;
            this.readAheadOptions = readAheadOptions;

            maxChars = Math.Max(0, contextSize - ReservedTokens) * CharsPerToken;

            summarizer = new HistorySummarizer(chatClient);
            summarizeAtChars = summarizeAtTokens is int tokens
                ? (int)(Math.Max(0, tokens - MeasuredOtherTokens) * MeasuredCharsPerToken)
                : int.MaxValue;
            nextSummaryChars = summarizeAtChars;
        }

        /// <summary>Whether there's a model now to write a summary.</summary>
        public required Func<bool> CanSummarize { get; init; }

        /// <summary>Adds something to the transcript.</summary>
        public required Action<string> Log { get; init; }

        /// <summary>Tells the player something.</summary>
        public required Action<string> Notify { get; init; }

        /// <summary>Everything in the game so far, oldest first, including what the model only has a summary of.</summary>
        public IReadOnlyList<string> Texts => [.. pastTurns.Concat(history).SelectMany(turn => turn).Select(message => message.Text)];

        /// <summary>The last thing that was added.</summary>
        public string LastText => history[^1][^1].Text;

        /// <summary>How many exchanges the model gets to see.</summary>
        public int Count => history.Count;

        /// <summary>Whether there's more than the game's opening text.</summary>
        public bool HasStory => history.Count > 1 || summary != null;

        /// <summary>All of it, for <see cref="Prompt"/>.</summary>
        public Part Everything()
        {
            lock (gate)
            {
                return new Part(summary, [.. history]);
            }
        }

        /// <summary>The start of every prompt: what the model always gets, and the history.</summary>
        public List<ChatMessage> Prompt(Part part) => PromptWith(part.Summary, part.Turns);

        /// <summary>
        /// The start of a prompt for a question that can't wait until the model has read everything: only the opening text, the
        /// summary if there's one, and the latest turns.
        /// </summary>
        public List<ChatMessage> EarlyPrompt()
        {
            Part all = Everything();

            int first = all.Turns.Count;
            int size = 0;

            while (first > 1 && size < EarlyChars)
            {
                first--;
                size += TurnChars(all.Turns[first]);
            }

            List<ChatMessage> messages = PromptWith(all.Summary, all.Turns.Take(1));

            if (first > 1)
            {
                messages.Add(new ChatMessage(ChatRole.User, "(Many messages are left out here. These are the latest:)"));
            }

            messages.AddRange(all.Turns.Skip(first).SelectMany(turn => turn));

            return messages;
        }

        /// <summary>The model has just read this, for a question: it needn't read it again.</summary>
        public void NoteRead(Part part)
        {
            lock (gate)
            {
                read = part;
                isCatchingUp = false;
            }
        }

        /// <summary>The model has to be loaded again, and has forgotten what it read.</summary>
        public void NoteLoading()
        {
            lock (gate)
            {
                read = null;
            }
        }

        /// <summary>Adds something that happened in the game.</summary>
        public void Add(string text)
        {
            lock (gate)
            {
                AddTurn(text);
            }
        }

        private void AddTurn(string text)
        {
            history.Add([new ChatMessage(ChatRole.User, text)]);

            if (newSummary is { IsCompleted: true })
            {
                TakeNewSummary();
            }

            int size = HistoryChars();

            if (size > maxChars)
            {
                StopBackground();

                int dropped = OldestHalf();

                RemoveOldest(dropped);

                Log($"HISTORY: dropped the oldest {dropped} exchanges");
            }
            else if (size > nextSummaryChars && newSummary == null && CanSummarize())
            {
                StartSummary();
            }
        }

        /// <summary>What's remembered, to be saved.</summary>
        public SavedHistory Keep()
        {
            lock (gate)
            {
                return new(SavedHistory.CurrentFormat, "", SavedHistory.From(history), summary, SavedHistory.From(pastTurns));
            }
        }

        /// <summary>Remembers what was saved, and nothing else.</summary>
        public void Use(SavedHistory saved)
        {
            lock (gate)
            {
                Forget();

                history.AddRange(SavedHistory.ToTurns(saved.Turns));
                pastTurns.AddRange(SavedHistory.ToTurns(saved.PastTurns ?? []));
                summary = saved.Summary;
            }
        }

        /// <summary>Forgets everything. What's added next is the game's beginning.</summary>
        public void Forget()
        {
            lock (gate)
            {
                StopBackground();

                history.Clear();
                pastTurns.Clear();

                summary = null;
                nextSummaryChars = summarizeAtChars;
            }
        }

        /// <summary>
        /// Waits for the summary being written, if any: the model can't answer meanwhile, and with the summary it has less
        /// to read.
        /// </summary>
        public async Task WaitForSummaryAsync(CancellationToken cancellationToken = default)
        {
            if (newSummary is not Task<string?> writing)
            {
                return;
            }

            await writing.WaitAsync(cancellationToken);

            lock (gate)
            {
                // unless it was taken or dropped meanwhile
                if (newSummary == writing)
                {
                    TakeNewSummary();
                }
            }
        }

        /// <summary>
        /// Has the model read what it hasn't read of the history, in the background, while the player looks around. The server keeps
        /// what it has read, and reading a long history can take a minute, which the first question would have to wait for.
        /// </summary>
        public void ReadAhead()
        {
            lock (gate)
            {
                // that's followed by reading, too
                if (newSummary != null || history.Count == 0 || (CountRead() > 0 && UnreadChars() < MinUnreadChars))
                {
                    return;
                }

                StartReading(Everything(), CountRead());
            }
        }

        /// <summary>
        /// Stops reading ahead, for a question. Go on with <see cref="ReadAhead"/> after it. Returns whether there's so much left to
        /// read that the question shouldn't wait for it.
        /// </summary>
        public bool PauseReading()
        {
            lock (gate)
            {
                reading?.Cancel();
                reading = null;

                return UnreadChars() > (isCatchingUp ? PieceChars : MaxUnreadChars);
            }
        }

        private int UnreadChars() => history.Skip(CountRead()).Sum(TurnChars);

        /// <summary>
        /// How many turns of the history the model has read. It compares them, so it's also right after going back to an earlier
        /// history, or to another one.
        /// </summary>
        private int CountRead()
        {
            if (read is not Part known || known.Summary != summary)
            {
                return 0;
            }

            return history.Zip(known.Turns)
                          .TakeWhile(pair => pair.First.Select(message => message.Text)
                                                 .SequenceEqual(pair.Second.Select(message => message.Text)))
                          .Count();
        }

        private void StartReading(Part all, int start)
        {
            reading?.Cancel();

            CancellationTokenSource stop = new();

            reading = stop;
            isCatchingUp = all.Turns.Skip(start).Sum(TurnChars) > PieceChars;

            _ = ReadInPiecesAsync(all, start, stop);
        }

        /// <summary>Reads some more turns at a time, each time from the beginning, which the model knows by then.</summary>
        /// <param name="start">How many turns it has read already.</param>
        private async Task ReadInPiecesAsync(Part all, int start, CancellationTokenSource stop)
        {
            try
            {
                for (int count = NextStop(all.Turns, start); count > start; count = NextStop(all.Turns, start))
                {
                    Part part = new(all.Summary, [.. all.Turns.Take(count)]);

                    await chatClient.GetResponseAsync(Prompt(part), readAheadOptions, stop.Token);

                    lock (gate)
                    {
                        if (reading != stop)
                        {
                            return;
                        }

                        read = part;
                    }

                    start = count;
                }

                lock (gate)
                {
                    if (reading == stop)
                    {
                        reading = null;
                        isCatchingUp = false;
                    }
                }
            }
            catch (Exception)
            {
                // only a head start: if something is wrong, the next question will show it
            }
        }

        /// <summary>
        /// Up to which turn to read next. First only what an early question needs as well: the opening text, with the summary.
        /// </summary>
        private static int NextStop(IReadOnlyList<List<ChatMessage>> turns, int start)
        {
            if (start == 0)
            {
                return Math.Min(1, turns.Count);
            }

            int count = start;
            int size = 0;

            while (count < turns.Count && size < PieceChars)
            {
                size += TurnChars(turns[count]);
                count++;
            }

            return count;
        }

        /// <summary>The start of every prompt: what the model always gets, and the history.</summary>
        private List<ChatMessage> PromptWith(string? summary, IEnumerable<List<ChatMessage>> turns)
        {
            List<ChatMessage> messages = [new(ChatRole.System, systemPrompt), .. turns.First()];

            if (summary != null)
            {
                messages.Add(new ChatMessage(ChatRole.User,
                    $"(What happened after that, in short, up to where the messages below go on:)\n{summary}"));
            }

            messages.AddRange(turns.Skip(1).SelectMany(past => past));

            return messages;
        }

        private int HistoryChars() => history.Sum(TurnChars) + (summary?.Length ?? 0);

        /// <summary>How many turns after the first make up the oldest half of the history.</summary>
        private int OldestHalf()
        {
            int half = history.Skip(1).Sum(TurnChars) / 2;
            int size = 0;
            int count = 0;

            // the latest turn always stays
            while (size < half && count < history.Count - 2)
            {
                count++;
                size += TurnChars(history[count]);
            }

            return count;
        }

        private void RemoveOldest(int count)
        {
            pastTurns.AddRange(history.GetRange(1, count));
            history.RemoveRange(1, count);
        }

        private void StartSummary()
        {
            StopBackground();

            summarizedTurns = OldestHalf();

            List<List<ChatMessage>> oldest = history.GetRange(1, summarizedTurns);
            List<List<ChatMessage>> rest = [history[0], .. history.Skip(1 + summarizedTurns)];

            background = new CancellationTokenSource();
            newSummary = SummarizeAsync(summary, background.Token);

            Log($"HISTORY: summarizing the oldest {summarizedTurns} exchanges");

            Notify("The story is getting long, so the model is now summarizing the older part of it. This can take " +
                           "a minute or so. You can go on playing, but questions have to wait until it is done.");

            async Task<string?> SummarizeAsync(string? earlier, CancellationToken cancellationToken)
            {
                try
                {
                    string? story = await summarizer.SummarizeAsync(earlier, oldest.SelectMany(past => past), cancellationToken);

                    if (story != null)
                    {
                        lock (gate)
                        {
                            // what the player does meanwhile only comes after this
                            if (!cancellationToken.IsCancellationRequested)
                            {
                                StartReading(new Part(story, rest), 0);
                            }
                        }
                    }

                    return story;
                }
                catch (Exception)
                {
                    // the history can do without
                    return null;
                }
            }
        }

        /// <summary>
        /// Puts a summary that has been written in the place of the turns it's about.
        /// </summary>
        private void TakeNewSummary()
        {
            string? story = newSummary!.Result;

            newSummary = null;

            if (story == null)
            {
                // not again at every turn
                nextSummaryChars = HistoryChars() + summarizeAtChars / 5;

                Log("HISTORY: the summary failed");

                return;
            }

            summary = story;
            RemoveOldest(summarizedTurns);

            // with a long summary or long latest turns, half may not be enough to get below the limit
            nextSummaryChars = Math.Max(summarizeAtChars, HistoryChars() + summarizeAtChars / 5);

            Log($"HISTORY: summarized {summarizedTurns} exchanges, {HistoryChars()} characters left:\n{story}");
        }

        /// <summary>Stops the model's work in the background. A summary being written is forgotten.</summary>
        private void StopBackground()
        {
            reading?.Cancel();
            reading = null;

            background?.Cancel();
            background = null;
            newSummary = null;
        }

        private static int TurnChars(List<ChatMessage> turn) => turn.Sum(message => message.Text.Length);
    }
}
