using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using ZorkML.LanguageModel;

namespace ZorkML
{
    /// <summary>
    /// Sits between the player and a <see cref="ZGame"/>: passes on the player's commands, and has the LLM answer
    /// questions and suggest a command when the game didn't understand the player's. The model never sends anything
    /// to the game itself; only the player does, by typing a command or accepting a suggestion.
    /// </summary>
    /// <remarks>
    /// The model answers with JSON (enforced through a response schema): a command to suggest, a reply to the
    /// player, or nothing. This is more reliable on small local models than tool calling, which they often answer
    /// in plain text.
    /// </remarks>
    public class GameAgent
    {
        /// <summary>
        /// How many commands the model may come up with for one request, when the game's parser wouldn't understand
        /// the earlier ones. The player only sees one that it would.
        /// </summary>
        public const int MaxSuggestionsPerRequest = 3;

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

        private const string SystemPrompt = """
            You are the player's assistant in a classic Infocom-style text adventure. The player does the acting:
            what they type goes to the game first. You get their questions, and whatever the game didn't
            understand. You can't send commands to the game, only suggest one to the player.

            Respond with JSON only, in one of three forms:
              {"action": "suggest", "text": "<parser command>"}
                  Asks the player whether to send this command to the game. If you have a command in mind for what
                  the player wants done, always suggest it this way; don't describe it in a reply.
              {"action": "reply", "text": "<message to the player>"}
                  Tells the player something, such as the answer to a question.
              {"action": "none", "text": ""}
                  Adds nothing: the game's own reply already answers the player, or no command does what they asked.

            Each request starts with two facts about the game, always up to date:
            - The room: where the player is, its exits, and what's in it. Things the player could take are
              mentioned in its text, sometimes only in passing.
            - The inventory: what the player already has. Those things are not in the room.
            Where earlier messages say something different, these two are right. Use the one the player is asking about:
            - What's here, or what there is to take: the room. Leave out what's in the inventory.
            - What the player has: the inventory, every item in it.
            - What the player could do or use: both.
            - Where the player can go: only the ways that the room's text mentions, each with where it leads if the
              text says so.

            How the parser works:
            - Commands are short imperative phrases: VERB, VERB NOUN, or VERB NOUN PREPOSITION NOUN.
              Examples: "north", "take lamp", "open the door", "put sword in case".
            - Going somewhere takes a direction alone, which can be short: "north" or "n", "southwest" or "sw", "up" or "u".
            - Common commands: look, inventory, examine X, take all, drop X, wait, again.
            - Several commands can go on one line, separated by periods: "open case. take sword".
            - Use words the game itself has used. If it says it doesn't know a word, use another word
              from the game's text.

            Rules:
            - The game decides what is possible, not you. If the player asked for something to be done in the
              game, suggest the command for it, even if you expect it to fail.
            - Suggest a command that does what the player asked: all of it, and nothing else. If there's no such
              command, answer with "none"; never suggest doing something different.
            - Turn plain-English requests into commands: "check my stuff" becomes inventory, "look around"
              becomes look, "list my spells" becomes spells.
            - "Everything" is "all" to the parser: take all, drop all, take all from box. Don't pick one thing instead.
            - Questions get a reply and nothing else. Answer from what the game has
              already told you (the room, the inventory, earlier game text). If it hasn't said, tell the
              player so, and which command might find out (such as examining something).
            - What an ordinary word means, you may explain in a few words even if the game hasn't. Not a word the
              game made up.
            - Rely only on what the game has told you. Never invent rooms, objects or events. If the game hasn't
              said something, tell the player so.
            - Don't solve puzzles or make choices on the player's behalf.
            - The player sees the game's text directly, so never repeat or summarize it. Replies are one short
              sentence that adds something. A question's answer is the exception: answer it directly, briefly.
            - You can't suggest saving, restoring, restarting or quitting. The player can type those with a "!" in
              front, e.g. "!save".

            In the earlier messages, a line starting with ">" is a command the player typed to the game, and
            the text after it is the game's reply.
            """;

        /// <summary>How many exchanges between the player and the model it still gets to see.</summary>
        private const int MaxRecentTalk = 3;

        private static readonly string[] SummaryRequests =
            ["summary", "recap", "summarize", "give me a summary", "summarize the story", "the story so far", "story so far"];

        private const string RecapOffer = "Would you like a summary of the story so far?";

        /// <summary>For after an offer (<see cref="IsOfferOpen"/>), where the player has a keyboard to answer with.</summary>
        public const string OfferHint = " (y for yes)";

        // It comes after the same messages as a question does, so that the model doesn't have to read the history again for
        // either.
        private const string RecapRequest = """
            (I'm picking this game up again after a while away. Remind me of the story so far, from the beginning up to
            this moment. This is the one time to summarize, and the reply is longer than usual: a single paragraph of
            about 100 words, and never more than 130. Tell it as a story, to me ("you"), in the order it happened: how
            it began, the few things that mattered most, and last, where I am now and what I just did there. Stop
            there: say nothing about goals, puzzles, or what to do next. Leave out small steps, failed attempts, and saving
            or restoring the game. Only tell what the messages above say; never guess.)
            """;

        private const string NoAnswer = """{"action": "none", "text": ""}""";

        // {0} is the list of allowed actions
        private const string StepSchema = """
            {{
              "type": "object",
              "properties": {{
                "action": {{ "type": "string", "enum": [{0}] }},
                "text": {{ "type": "string" }}
              }},
              "required": ["action", "text"]
            }}
            """;

        private static readonly HashSet<string> BlockedVerbs = new(StringComparer.OrdinalIgnoreCase)
        {
            "save", "restore", "quicksave", "quickrestore", "restart", "quit", "q", "script", "unscript",
        };

        private readonly IChatClient chatClient;
        private readonly ChatOptions anyStepOptions;
        private readonly ChatOptions replyOnlyOptions;
        private readonly ChatOptions suggestOnlyOptions;
        private readonly ZGame game;
        private readonly TextWriter? log;
        private readonly ShadowGame? shadow;
        private readonly Func<bool>? mustLoadModel;
        private readonly Func<bool>? hasModel;
        private readonly int maxHistoryChars;

        // the first turn is the game's opening text, which is never summarized or dropped
        private readonly List<List<ChatMessage>> history = [];

        // The last things the player and the model said to each other, for "it" and "why". They aren't part of the history: with
        // its own old answers there, the model repeats them, mistakes included.
        private readonly List<List<ChatMessage>> recentTalk = [];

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

        // made for the first line, when the game has started
        private Shortcuts? shortcuts;

        // the last command sent to the game, for "again" and "oops"
        private string? lastCommand;

        // the command the player has been asked about
        private string? suggestion;

        // a game with a story to tell was just restored, and the player has been asked whether they want to hear it
        private bool isRecapDue;
        private bool isRecapOffered;

        // whether the model has said something to the player since the last thing sent to the game
        private bool modelSpokeLast;

        // why the model couldn't answer the last time, if it couldn't
        private string? lastProblem;

        // the last command and the game's reply, also if the game didn't understand it
        private string lastGameText = "";

        // stops what the model is doing in the background: summarizing, or reading ahead
        private CancellationTokenSource? background;

        /// <param name="contextSize">The model's context window in tokens.</param>
        /// <param name="log">Optional transcript of everything exchanged with the model and the game.</param>
        /// <param name="shadow">Looks up the current room and inventory for the model. Without it, the model gets the
        /// room's description from when the game last printed it, and no inventory.</param>
        /// <param name="summarizeAtTokens">How big a prompt can get before the oldest half of the history is summarized. Smaller
        /// keeps answers fast, bigger keeps details longer. Null for never.</param>
        /// <param name="mustLoadModel">Tells whether the model isn't in memory yet, so that the player can be told when an answer has
        /// to wait for it. Null if there's no telling.</param>
        /// <param name="hasModel">Tells whether there's a model at all, which can change during a game. Without one, every line goes
        /// to the game, except what <see cref="Shortcuts"/> handles. Null if there always is.</param>
        public GameAgent(IChatClient chatClient, ZGame game, int contextSize, TextWriter? log = null,
            ShadowGame? shadow = null, int? summarizeAtTokens = null, Func<bool>? mustLoadModel = null,
            Func<bool>? hasModel = null)
        {
            this.chatClient = chatClient;
            this.game = game;
            this.log = log;
            this.shadow = shadow;
            this.mustLoadModel = mustLoadModel;
            this.hasModel = hasModel;

            maxHistoryChars = Math.Max(0, contextSize - ReservedTokens) * CharsPerToken;

            summarizer = new HistorySummarizer(chatClient);
            summarizeAtChars = summarizeAtTokens is int tokens
                ? (int)(Math.Max(0, tokens - MeasuredOtherTokens) * MeasuredCharsPerToken)
                : int.MaxValue;
            nextSummaryChars = summarizeAtChars;

            anyStepOptions = StepOptions("\"suggest\", \"reply\", \"none\"");
            replyOnlyOptions = StepOptions("\"reply\"");
            suggestOnlyOptions = StepOptions("\"suggest\", \"none\"");
        }

        /// <summary>
        /// Chat options whose response schema only allows the given actions, so the model can't take any other.
        /// </summary>
        private static ChatOptions StepOptions(string actions)
        {
            ChatOptions options = new()
            {
                Temperature = 0.2f,
                ResponseFormat = ChatResponseFormat.ForJsonSchema(
                    JsonElement.Parse(string.Format(StepSchema, actions)), "step"),
            };

            return options;
        }

        private bool HasModel => hasModel?.Invoke() ?? true;

        /// <summary>
        /// The map learned from play so far. It changes with each command, so look at it only between them.
        /// </summary>
        public GameMap Map { get; init; } = new();

        /// <summary>
        /// Raised for each command sent to the game, with the game's reply (styled, for a front end to show; its
        /// plain text is what the model sees). The flag is true when the command is the player's input as typed,
        /// which a front end has already shown, so it needn't show the command again. It's false for a suggestion
        /// the player accepted, or for a command that was repeated or corrected.
        /// </summary>
        public event Action<string, ZText, bool>? CommandExecuted;

        /// <summary>
        /// Whether what the model remembers is saved and restored with the game. Not by default.
        /// </summary>
        public bool IsHistorySavedWithGame { get; set; }

        /// <summary>Whether the player has just been offered something, and can say yes to it with the next line.</summary>
        public bool IsOfferOpen => suggestion != null || isRecapOffered;

        /// <summary>Everything in the game so far, oldest first, including what the model only has a summary of.</summary>
        public IReadOnlyList<string> HistoryTexts => [.. pastTurns.Concat(history).SelectMany(turn => turn).Select(message => message.Text)];

        /// <summary>Raised with a message for the player when the history can't be saved or restored.</summary>
        public event Action<string>? FileProblem;

        /// <summary>Raised with a message for the player when the model is about to do something that takes a while.</summary>
        public event Action<string>? Notice;

        /// <summary>
        /// Records the game's opening text, so the model knows where things start.
        /// </summary>
        public void Begin(string introText)
        {
            // the opening text normally describes the starting room, as a look would
            Map.Record(null, "look", game.Location, introText);

            lastGameText = $"The game has started. Its opening text:\n{introText}";

            AddPlayerNote(lastGameText);

            ReadHistoryAhead();
        }

        /// <summary>
        /// Goes on with a game from an earlier time, instead of <see cref="Begin"/>.
        /// </summary>
        /// <param name="saved">What the model remembers of it (<see cref="KeepHistory"/>). Null if nothing.</param>
        /// <param name="lastTexts">What the game printed last, for when that's all there is.</param>
        /// <param name="offersRecap">Whether to offer the story so far, as after restoring a save (<see cref="OfferRecap"/>).</param>
        public void Continue(SavedHistory? saved, string lastTexts, bool offersRecap)
        {
            if (saved is { Turns.Count: > 0 })
            {
                UseHistory(saved);
            }
            else
            {
                AddPlayerNote($"We're in the middle of the game. The last things it printed:\n{lastTexts}");
            }

            isRecapDue &= offersRecap;
            lastGameText = history[^1][^1].Text;

            ReadHistoryAhead();
        }

        /// <summary>What the model remembers of the game, to be kept for <see cref="Continue"/>.</summary>
        public SavedHistory KeepHistory() =>
            new(SavedHistory.CurrentFormat, "", SavedHistory.From(history), summary, SavedHistory.From(pastTurns));

        /// <summary>
        /// Sends a command straight to the game, bypassing the model (which is told about it afterwards).
        /// </summary>
        public async Task<ZText> SendDirectAsync(string command)
        {
            suggestion = null;
            isRecapOffered = false;

            (ZText reply, _) = await RunCommandAsync(command);

            CommandExecuted?.Invoke(command, reply, true);

            AddPlayerNote(DescribeCommand(command, reply));

            return reply;
        }

        /// <summary>
        /// Sends a key press, when the game is waiting for one (<see cref="ZInputMode.Key"/>), as typed: not
        /// trimmed (games often want Space), and not recorded in the map as a way, since a key isn't one between rooms even
        /// when a scene moves the player. The model is told what the game printed.
        /// </summary>
        /// <param name="key">One character, or empty for Enter.</param>
        public async Task<ZText> SendKeyAsync(string key)
        {
            ZLocation? before = game.Location;

            ZText reply = await game.SendAsync(key);

            if (shadow != null)
            {
                await shadow.LocateAsync(game);
            }

            Map.RecordKey(game, before, reply.Text);

            modelSpokeLast = false;

            string name = key switch { "" => "Enter", " " => "Space", _ => key };

            Log($"KEY: {name}\n{reply}");

            if (reply.Text.Trim().Length > 0)
            {
                lastGameText = $"I pressed {name} when the game asked for a key. The game printed:\n{reply}";

                AddPlayerNote(lastGameText);
            }

            return game.IsFinished ? reply.Append("\n\n(The game has ended.)") : reply;
        }

        /// <summary>
        /// Handles a line from the player: a command, a question, or an answer to a suggestion. Returns what the
        /// assistant has to say, which may be nothing. The game's own text arrives through
        /// <see cref="CommandExecuted"/>. The common commands never involve the model (<see cref="Shortcuts"/>).
        /// </summary>
        public async Task<string> RespondAsync(string playerInput)
        {
            Log($"PLAYER: {playerInput}");

            // like a suggestion, the offer is only open for the very next line
            if (isRecapOffered)
            {
                isRecapOffered = false;

                if (IsAnswer(playerInput, "y", "yes"))
                {
                    return await TellStorySoFarAsync();
                }

                if (IsAnswer(playerInput, "no"))
                {
                    return "";
                }
            }

            string reply = await HandleLineAsync(playerInput);

            return reply.Length > 0 ? reply : OfferRecap();
        }

        /// <summary>
        /// Asks the player whether they want a summary of the story so far, if the last command restored a game that has
        /// one. Returns the question, or nothing. The answer is the next line given to <see cref="RespondAsync"/>.
        /// </summary>
        public string OfferRecap()
        {
            if (!isRecapDue)
            {
                return "";
            }

            isRecapDue = false;

            if (!HasModel)
            {
                return "";
            }

            isRecapOffered = true;

            return RecapOffer;
        }

        /// <summary>
        /// Has the model sum up the whole game so far in a paragraph, for a player coming back to it, or who asks for it.
        /// </summary>
        private async Task<string> TellStorySoFarAsync()
        {
            await WaitForSummaryAsync();
            AnnounceLoading();

            List<ChatMessage> messages = PromptWith(summary, history);
            messages.Add(new ChatMessage(ChatRole.User, RecapRequest));

            string story;
            string raw;

            try
            {
                (_, story, raw) = await GetStepAsync(messages, replyOnlyOptions);
            }
            catch (LanguageModelException ex)
            {
                TellProblem(ex);

                return "";
            }

            Log($"REPLY: {story}");

            // the player may ask about something in it
            AddExchange("(I asked for a summary of the story so far.)", raw);

            modelSpokeLast = story.Length > 0;

            return story;
        }

        /// <summary>Whether a line asks for a summary of the whole game so far: "summary".</summary>
        public static bool IsSummaryRequest(string input) =>
            SummaryRequests.Contains(input.Trim().TrimEnd('.', '!', '?'), StringComparer.OrdinalIgnoreCase);

        private async Task<string> HandleLineAsync(string playerInput)
        {
            // a suggestion is only open for the very next line: anything but yes or no is handled as usual. "n" isn't no,
            // but north.
            if (suggestion is string suggested)
            {
                suggestion = null;

                if (IsAnswer(playerInput, "y", "yes"))
                {
                    await AcceptSuggestionAsync(suggested);

                    return "";
                }

                if (IsAnswer(playerInput, "no"))
                {
                    Log($"DECLINED: {suggested}");

                    AddTalk([new ChatMessage(ChatRole.User, "(I said no.)")]);

                    return "";
                }

                // Passed over: with it still among the last things said, the model tends to suggest it again for whatever
                // comes next. The player may ask about it, though.
                if (!IsQuestion(playerInput))
                {
                    recentTalk.RemoveAt(recentTalk.Count - 1);
                }
            }

            // an answer to a question of the game's own, such as whether to quit, is for the game exactly as it is
            bool isForGame = shadow != null && !await shadow.IsAtCommandPromptAsync(game);

            bool isModelThere = HasModel;

            if (isModelThere && !isForGame && IsSummaryRequest(playerInput))
            {
                return await TellStorySoFarAsync();
            }

            if (shadow != null && !isForGame && Walker.PlaceIn(playerInput, Map) is string place)
            {
                return await new Walker(game, Map, shadow).WalkAsync(place, SendStepAsync);
            }

            shortcuts ??= new Shortcuts(new GameDictionary(game));

            if (!isForGame && shortcuts.Find(playerInput, lastCommand) is Shortcuts.Result shortcut)
            {
                if (shortcut.Command == null)
                {
                    return shortcut.Message;
                }

                // if the model was the last to speak, only it can tell what "it" is ("x it"), and a yes or no may be for it
                bool isForModel = isModelThere && modelSpokeLast && (shortcut.IsAnswer || RefersBack(shortcut.Command));

                if (!isForModel)
                {
                    await SendShortcutAsync(shortcut);

                    return "";
                }

                playerInput = shortcut.IsAnswer ? playerInput : shortcut.Command;
            }

            if (!isForGame)
            {
                playerInput = shortcuts.UseKnownWords(playerInput);
            }

            if (!isModelThere)
            {
                await SendWithoutModelAsync(playerInput, isForGame);

                return "";
            }

            string? attempt = null;
            string attemptReply = "";
            string note;

            // what the history keeps of the player's side: not the note, which is only of use for this request
            string said = playerInput;

            // a question gets a reply only: the answer comes from what the game has already said
            bool question = IsQuestion(playerInput);

            if (!question && await ResolvePronounAsync(playerInput) is string resolved)
            {
                return resolved;
            }

            // anything but a question goes to the game first. The model only gets it if the game didn't act on it, which
            // shows as no game time passing.
            if (isForGame || !playerInput.Contains('?'))
            {
                attempt = playerInput;

                string? commandBefore = lastCommand;

                (ZText gameReply, bool acted) = await RunCommandAsync(attempt);

                // an answer isn't a command to repeat
                if (isForGame)
                {
                    lastCommand = commandBefore;
                }

                // the game asking something of its own, such as whether to quit, needs the player's answer and not a
                // suggestion
                bool done = acted || isForGame || (shadow != null && !await shadow.IsAtCommandPromptAsync(game));

                // the model answers a question, so the game's "I don't know the word..." isn't shown for one
                if (done || !question)
                {
                    CommandExecuted?.Invoke(attempt, gameReply, true);
                }

                if (done)
                {
                    AddPlayerNote(DescribeCommand(attempt, gameReply));

                    return "";
                }

                if (!question)
                {
                    said = DescribeCommand(attempt, gameReply);
                    attemptReply = gameReply.Text.Trim();
                }

                note = $"(This was sent to the game as the command \"{attempt}\" first. No game time passed, so the " +
                       $"game didn't act on it. It replied: \"{gameReply}\". If that already answers the player, answer " +
                       "with \"none\". Otherwise suggest a command the game understands, or reply if it was meant for " +
                       "you.)";
            }
            else
            {
                note = "";
            }

            if (question)
            {
                note = "(This is a question: answer it with a reply, from what the game has already told you. You can't " +
                       "suggest commands for it. If it's about where the player can go, only name the ways that the " +
                       "room's text above mentions.)";
            }

            (string reply, string answer) =
                await AskModelAsync(playerInput, note, attempt, question ? replyOnlyOptions : anyStepOptions);

            // the player has just seen that
            if (reply == attemptReply)
            {
                reply = "";
            }

            Log($"REPLY: {reply}");

            AddExchange(said, answer);

            modelSpokeLast = reply.Length > 0;

            return reply;
        }

        /// <summary>
        /// Sends one of the common commands to the game. Whatever comes of it, the game's reply is all there is to say.
        /// </summary>
        private async Task SendShortcutAsync(Shortcuts.Result shortcut)
        {
            string command = shortcut.Command!;

            (ZText reply, _) = await RunCommandAsync(command);

            CommandExecuted?.Invoke(command, reply, !shortcut.IsOther);

            AddPlayerNote(DescribeCommand(command, reply));
        }

        /// <summary>Sends one of the commands to walk somewhere, for <see cref="Walker"/>.</summary>
        private async Task SendStepAsync(string command)
        {
            (ZText reply, _) = await RunCommandAsync(command);

            CommandExecuted?.Invoke(command, reply, false);

            AddPlayerNote(DescribeCommand(command, reply));
        }

        /// <summary>
        /// Sends a line to the game when there's no model, questions too. The game's reply is all there is to say.
        /// </summary>
        /// <param name="isAnswer">It's an answer to a question of the game's own, and so not a command to repeat.</param>
        private async Task SendWithoutModelAsync(string line, bool isAnswer)
        {
            string? commandBefore = lastCommand;

            (ZText reply, _) = await RunCommandAsync(line);

            if (isAnswer)
            {
                lastCommand = commandBefore;
            }

            CommandExecuted?.Invoke(line, reply, true);

            // for a model that's added later in the game
            AddPlayerNote(DescribeCommand(line, reply));
        }

        /// <summary>
        /// Has the model put the name of the thing in place of a pronoun ("examine it"), when the player may mean
        /// something they and the model were talking about. The game knows nothing of that: it would complain, perhaps
        /// at the cost of a turn, or take the pronoun for something else. Returns the suggestion for the player, or
        /// null if the command should go to the game as usual.
        /// </summary>
        private async Task<string?> ResolvePronounAsync(string playerInput)
        {
            if (!modelSpokeLast || !RefersBack(playerInput))
            {
                return null;
            }

            // an answer to a question of the game's own is for the game
            if (shadow != null && !await shadow.IsAtCommandPromptAsync(game))
            {
                return null;
            }

            const string note = "(This hasn't been sent to the game. The player may mean something the two of you were " +
                                "just talking about, which the game doesn't know. Suggest the player's command with the " +
                                "name of the thing in place of the pronoun, and nothing else changed. If you can't tell " +
                                "what they mean, answer with \"none\".)";

            (string reply, string answer) =
                await AskModelAsync(playerInput, note, playerInput, suggestOnlyOptions);

            if (reply.Length == 0)
            {
                Log("PRONOUN: not resolved");

                return null;
            }

            Log($"REPLY: {reply}");

            AddExchange(playerInput, answer);

            return reply;
        }

        /// <summary>
        /// Asks the model about a line from the player. A command it suggests is checked first, and it gets to try
        /// again if there's something wrong with it; a good one becomes the open <see cref="suggestion"/>.
        /// </summary>
        /// <param name="note">What the model should know about the line, and what's wanted.</param>
        /// <param name="playerCommand">The player's command, which a suggestion would replace. Null if the line isn't
        /// one.</param>
        /// <returns>What to tell the player, which may be nothing, and the model's final answer as it gave it, for the
        /// history.</returns>
        private async Task<(string Reply, string Answer)> AskModelAsync(string playerInput, string note,
            string? playerCommand, ChatOptions options)
        {
            string state = $"The game's status line: {DescribeStatus()}\n\n{await DescribeStateAsync()}".Trim();

            // "what does that mean?" is mostly about this, and what the player and the model said comes after it otherwise
            if (options == replyOnlyOptions && !modelSpokeLast && lastGameText.Length > 0)
            {
                state += $"\n\nThe last thing that happened in the game, just now:\n{lastGameText}";
            }

            Log($"STATE:\n{state}");

            await WaitForSummaryAsync();
            AnnounceLoading();

            List<ChatMessage> turn = [new(ChatRole.User, $"{playerInput}\n\n{note}")];
            bool hasAsked = false;

            for (int step = 0; step < MaxSuggestionsPerRequest; step++)
            {
                string action;
                string text;
                string raw;

                try
                {
                    (action, text, raw) = await NextStepAsync(turn, state, options);
                }
                catch (LanguageModelException ex)
                {
                    // the game's own complaint about a command has been shown, which will do once the player knows
                    if (options == replyOnlyOptions || ex.Message != lastProblem)
                    {
                        TellProblem(ex);
                    }

                    return ("", NoAnswer);
                }

                lastProblem = null;

                turn.Add(new ChatMessage(ChatRole.Assistant, raw));

                // "Did you mean the lamp?" can't be answered with yes, which a suggestion can. If it insists, so be it.
                if (action == "reply" && playerCommand != null && options == anyStepOptions && !hasAsked &&
                    step < MaxSuggestionsPerRequest - 1 && text.TrimEnd().EndsWith('?'))
                {
                    hasAsked = true;

                    Log($"ASKED: {text}");

                    turn.Add(new ChatMessage(ChatRole.User, "(The player hasn't seen that, and can't answer a question of " +
                        "yours. If you can tell which command they meant, suggest that whole command. Otherwise reply " +
                        "without asking anything.)"));

                    continue;
                }

                if (action != "suggest" || playerCommand == null || options == replyOnlyOptions)
                {
                    // something that isn't the JSON asked for comes back as a reply, even where only a suggestion will do
                    bool isReply = action != "none" && options != suggestOnlyOptions;

                    return (isReply ? text : "", raw);
                }

                string? problem = await FindProblemAsync(text, playerCommand);

                if (problem == null)
                {
                    suggestion = text;

                    return ($"Try \"{text}\"?", raw);
                }

                Log($"REJECTED: {text}: {problem}");

                turn.Add(new ChatMessage(ChatRole.User, $"(The player hasn't seen that suggestion. {problem} " +
                    "Suggest a different command that does what the player asked, or answer with \"none\".)"));
            }

            // the player saw none of its suggestions, so the history shouldn't say there was one
            return ("", NoAnswer);
        }

        /// <summary>
        /// Waits for the summary being written, if any: the model can't answer meanwhile, and with the summary it has less
        /// to read.
        /// </summary>
        private async Task WaitForSummaryAsync()
        {
            if (newSummary == null)
            {
                return;
            }

            await newSummary;

            TakeNewSummary();
        }

        /// <summary>
        /// Tells the player why the model can't answer. The game goes on without it.
        /// </summary>
        private void TellProblem(LanguageModelException problem)
        {
            lastProblem = problem.Message;

            Log($"PROBLEM: {problem.Message}");

            Notice?.Invoke(problem.Problem switch
            {
                LanguageModelProblem.NoModel => "There's no language model yet. You can download one in ZorkML's settings.",
                LanguageModelProblem.NoServer => "llama.cpp's server, which runs the language model, isn't there. ZorkML's README says how to get it.",
                _ => problem.Message,
            });
        }

        /// <summary>
        /// Tells the player if the answer has to wait for the model to be loaded: at first, and when it's another one now. It
        /// also has to read the whole history then.
        /// </summary>
        private void AnnounceLoading()
        {
            if (mustLoadModel?.Invoke() != true)
            {
                return;
            }

            Log("MODEL: not loaded");

            Notice?.Invoke("The model has to be loaded first. In a long game, this can take a minute.");
        }

        /// <summary>
        /// Sends a command the model suggested, now that the player has said yes to it.
        /// </summary>
        private async Task AcceptSuggestionAsync(string command)
        {
            Log($"ACCEPTED: {command}");

            (ZText reply, _) = await RunCommandAsync(command);

            CommandExecuted?.Invoke(command, reply, false);

            AddPlayerNote(DescribeCommand(command, reply));
        }

        /// <summary>
        /// What's wrong with a command the model wants to suggest, for the model to do better. Null if it can be
        /// shown to the player.
        /// </summary>
        private async Task<string?> FindProblemAsync(string command, string playerCommand)
        {
            if (command.Length == 0)
            {
                return "It has no command in it.";
            }

            string verb = command.Split(' ', 2)[0];

            if (BlockedVerbs.Contains(verb))
            {
                return $"You can't suggest \"{verb}\". The player can type \"!{command}\" themselves.";
            }

            if (WithoutArticles(command) == WithoutArticles(playerCommand))
            {
                return "It's what the player typed.";
            }

            if (RefersBack(playerCommand) && RefersBack(command))
            {
                return "It still has a pronoun in it, instead of the name of the thing.";
            }

            // only what the parser says about the words: what the command would do is for the player to find out
            ParserCheck? check = shadow == null ? null : await shadow.CheckAsync(game, command);

            return check is { Understood: false }
                ? $"The game wouldn't understand it: \"{check.Complaint}\""
                : null;
        }

        private static bool IsAnswer(string input, params string[] answers) =>
            answers.Contains(input.Trim().TrimEnd('.', '!'), StringComparer.OrdinalIgnoreCase);

        private static readonly string[] Pronouns = ["it", "them", "him", "her"];

        /// <summary>
        /// Whether a line has a pronoun for something from before. In "take the amulet and examine it", the line itself says
        /// what it stands for, which the game can tell.
        /// </summary>
        private static bool RefersBack(string input)
        {
            string firstPart = input.Split([" and ", " then ", ",", "."], StringSplitOptions.RemoveEmptyEntries)
                                    .FirstOrDefault("");

            return Words(firstPart).Any(word => Pronouns.Contains(word));
        }

        private static string WithoutArticles(string command) =>
            string.Join(' ', Words(command).Where(word => word is not ("the" or "a" or "an")));

        private static string[] Words(string input) =>
            input.ToLowerInvariant().Split([' ', '.', ',', '!'], StringSplitOptions.RemoveEmptyEntries);

        private static readonly string[] QuestionWords =
        [
            "what", "where", "which", "who", "whom", "whose", "why", "how", "when",
            "can", "could", "should", "would", "will", "is", "are", "am", "do", "does", "did", "have", "has",
        ];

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
                Words(input).ElementAtOrDefault(1) is "a" or "an" or "what" or "it" or "that" or "this" or "some")
            {
                return false;
            }

            return QuestionWords.Contains(first, StringComparer.OrdinalIgnoreCase);
        }

        private async Task<(string Action, string Text, string Raw)> NextStepAsync(List<ChatMessage> turn,
            string state, ChatOptions options)
        {
            List<ChatMessage> messages = PromptWith(summary, history);

            // after the history, so that its changing doesn't make the model read that again
            if (recentTalk.Count > 0)
            {
                messages.Add(new ChatMessage(ChatRole.User, "(The last things you and I said to each other:)"));
                messages.AddRange(recentTalk.SelectMany(exchange => exchange));
            }

            // the state goes with the current request only, so history doesn't fill up with old copies of it
            messages.Add(new ChatMessage(ChatRole.User, $"{state}\n\nThe player says:\n{turn[0].Text}"));
            messages.AddRange(turn.Skip(1));

            return await GetStepAsync(messages, options);
        }

        private async Task<(string Action, string Text, string Raw)> GetStepAsync(List<ChatMessage> messages,
            ChatOptions options)
        {
            ChatResponse response = await chatClient.GetResponseAsync(messages, options);

            string raw = response.Text.Trim();

            Log($"MODEL: {raw}");

            try
            {
                using JsonDocument json = JsonDocument.Parse(raw);

                string action = json.RootElement.GetProperty("action").GetString() ?? "reply";
                string text = json.RootElement.GetProperty("text").GetString() ?? "";

                return (action, text.Trim(), raw);
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                // not what the schema asked for: show it to the player as-is
                return ("reply", raw, raw);
            }
        }

        /// <summary>
        /// Sends a command to the game, and returns its reply and whether the game acted on it.
        /// </summary>
        /// <remarks>
        /// "Acted" means game time passed or the location changed. Games don't advance time for input their parser
        /// couldn't make sense of, such as unknown words or objects that aren't there. Without status values (V4+), it's
        /// whether the parser understands the command, tried out in the shadow game first. Saving and restoring count too,
        /// though they take no time.
        /// </remarks>
        private async Task<(ZText Reply, bool Acted)> RunCommandAsync(string command)
        {
            ZStatusLine? before = game.Status;
            ZLocation? beforeRoom = game.Location;

            bool isUnderstood = true;

            if (before == null && shadow != null && await shadow.CheckAsync(game, command) is ParserCheck check)
            {
                isUnderstood = check.Understood;
            }

            ZText reply = await game.SendAsync(command);

            if (shadow != null)
            {
                await shadow.LocateAsync(game);
            }

            modelSpokeLast = false;
            lastCommand = command;
            lastGameText = DescribeCommand(command, reply);

            ZStatusLine? after = game.Status;
            ZLocation? afterRoom = game.Location;

            bool tookTime = (before == null || after == null) ? isUnderstood
                                                              : after.TurnsOrMinutes != before.TurnsOrMinutes;

            bool acted = tookTime || game.IsFinished || game.WasSaved || game.WasRestored || game.WasRestarted || afterRoom != beforeRoom;

            // the model would give its answers about the last room again for this one
            if (afterRoom != beforeRoom)
            {
                recentTalk.Clear();
            }

            Map.RecordTurn(game, beforeRoom, command, reply.Text);

            if (shadow != null)
            {
                await shadow.LinkBackAsync(game, Map);
            }

            Log($"COMMAND: {command}{(acted ? "" : " (no time passed)")}\n{reply}");

            if (game.WasSaved)
            {
                TrySaveHistory();
            }

            if (game.WasRestored && TryLoadHistory())
            {
                ReadHistoryAhead();
            }

            if (game.WasRestarted)
            {
                ForgetHistory();
            }

            return (game.IsFinished ? reply.Append("\n\n(The game has ended.)") : reply, acted);
        }

        /// <summary>
        /// What the player could see right now by looking around and checking the inventory, for the model.
        /// </summary>
        private async Task<string> DescribeStateAsync()
        {
            string? room = shadow == null ? null : await shadow.AskAsync(game, "look");
            string? inventory = shadow == null ? null : await shadow.AskAsync(game, "inventory");

            // without a fresh description, the last one the game printed has to do
            string state = room == null
                ? Map.Describe(game.Location)
                : "The current room, as it is right now. Anything here that the player could take is mentioned in this " +
                  $"text:\n{room}";

            if (inventory != null)
            {
                state += "\n\nWhat the player already has, as it is right now. These things are not in the room any " +
                         $"more:\n{inventory}";
            }

            return state.Trim();
        }

        private string DescribeStatus() =>
            game.Status?.ToString() ?? (game.Location is ZLocation room ? $"Location: {room.Name}" : "No status line");

        /// <summary>
        /// A command and the game's reply, as they look in the history (the system prompt explains it).
        /// </summary>
        private static string DescribeCommand(string command, ZText reply) => $"> {command}\n{reply}";

        /// <summary>
        /// Remembers for a while what the player said and what the model answered, without the instructions and corrections
        /// that went with them.
        /// </summary>
        private void AddExchange(string said, string answer) =>
            AddTalk([new ChatMessage(ChatRole.User, said), new ChatMessage(ChatRole.Assistant, answer)]);

        private void AddTalk(List<ChatMessage> exchange)
        {
            recentTalk.Add(exchange);

            if (recentTalk.Count > MaxRecentTalk)
            {
                recentTalk.RemoveAt(0);
            }
        }

        private void AddPlayerNote(string text) => AddTurn([new ChatMessage(ChatRole.User, text)]);

        /// <summary>
        /// Adds an exchange to the history. When the history gets long, the model summarizes its oldest half in the
        /// background. If it gets too big for the context window all the same, the oldest half is dropped.
        /// </summary>
        /// <remarks>
        /// The model only has to read what's new as long as the start of the prompt stays the same; changing anything there
        /// makes it read the rest again, which can take a minute. So half is taken at once, to make that rare.
        /// </remarks>
        private void AddTurn(List<ChatMessage> turn)
        {
            history.Add(turn);

            if (newSummary is { IsCompleted: true })
            {
                TakeNewSummary();
            }

            int size = HistoryChars();

            if (size > maxHistoryChars)
            {
                StopBackground();

                int dropped = OldestHalf();

                RemoveOldest(dropped);

                Log($"HISTORY: dropped the oldest {dropped} exchanges");
            }
            else if (size > nextSummaryChars && newSummary == null && HasModel)
            {
                StartSummary();
            }
        }

        /// <summary>The start of every prompt: what the model always gets, and the history.</summary>
        private static List<ChatMessage> PromptWith(string? summary, IEnumerable<List<ChatMessage>> turns)
        {
            List<ChatMessage> messages = [new(ChatRole.System, SystemPrompt), .. turns.First()];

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

            Notice?.Invoke("The story is getting long, so the model is now summarizing the older part of it. This can take " +
                           "a minute or so. You can go on playing, but questions have to wait until it is done.");

            async Task<string?> SummarizeAsync(string? earlier, CancellationToken cancellationToken)
            {
                try
                {
                    string? story = await summarizer.SummarizeAsync(earlier, oldest.SelectMany(past => past), cancellationToken);

                    if (story != null)
                    {
                        // what the player does meanwhile only comes after this
                        _ = ReadAheadAsync(PromptWith(story, rest), cancellationToken);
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
            background?.Cancel();
            background = null;
            newSummary = null;
        }

        private void TrySaveHistory()
        {
            if (!IsHistorySavedWithGame)
            {
                return;
            }

            try
            {
                KeepHistory().Write(game.SavePath!);

                Log($"HISTORY: saved {history.Count} exchanges");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // the game itself is saved: no reason to stop playing
                FileProblem?.Invoke($"What the model remembers couldn't be saved: {ex.Message}");
            }
        }

        /// <summary>
        /// Goes back to the history as it was when the game was saved, so the model doesn't remember things that now haven't
        /// happened. Without a history for this save, it stays as it is.
        /// </summary>
        private bool TryLoadHistory()
        {
            if (!IsHistorySavedWithGame)
            {
                return false;
            }

            try
            {
                if (SavedHistory.Read(game.SavePath!) is not SavedHistory saved)
                {
                    Log("HISTORY: none saved with this game");

                    return false;
                }

                UseHistory(saved);

                Log($"HISTORY: restored {history.Count} exchanges");

                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                FileProblem?.Invoke($"What the model remembers couldn't be read: {ex.Message}");

                return false;
            }
        }

        /// <summary>Has the model remember what's in a saved history, and nothing else.</summary>
        private void UseHistory(SavedHistory saved)
        {
            ForgetHistory();

            history.AddRange(SavedHistory.ToTurns(saved.Turns));
            pastTurns.AddRange(SavedHistory.ToTurns(saved.PastTurns ?? []));
            summary = saved.Summary;

            // nothing to tell if only the opening text is there
            isRecapDue = history.Count > 1 || summary != null;
        }

        /// <summary>Has the model forget the game so far, as when it starts over. What the game prints next is its beginning.</summary>
        private void ForgetHistory()
        {
            StopBackground();

            history.Clear();
            recentTalk.Clear();
            pastTurns.Clear();

            summary = null;
            nextSummaryChars = summarizeAtChars;
            isRecapDue = false;
        }

        /// <summary>
        /// Has the model read the history now, in the background, while the player looks around. The server keeps what it has
        /// read, and reading a long history can take a minute, which the first question would have to wait for.
        /// </summary>
        private void ReadHistoryAhead()
        {
            StopBackground();

            background = new CancellationTokenSource();

            _ = ReadAheadAsync(PromptWith(summary, history), background.Token);
        }

        private async Task ReadAheadAsync(List<ChatMessage> messages, CancellationToken cancellationToken)
        {
            ChatOptions options = replyOnlyOptions.Clone();
            options.MaxOutputTokens = 1;

            try
            {
                await chatClient.GetResponseAsync(messages, options, cancellationToken);
            }
            catch (Exception)
            {
                // only a head start: if something is wrong, the next question will show it
            }
        }

        private static int TurnChars(List<ChatMessage> turn) => turn.Sum(message => message.Text.Length);

        /// <summary>Adds something to the transcript, if there is one.</summary>
        public void Log(string text)
        {
            if (log == null)
            {
                return;
            }

            log.WriteLine($"[{DateTime.Now:HH:mm:ss}] {text}");
            log.WriteLine();
        }
    }
}
