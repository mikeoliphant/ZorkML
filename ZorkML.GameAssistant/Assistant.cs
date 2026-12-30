using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using ZorkML.LanguageModel;

namespace ZorkML.GameAssistant
{
    /// <summary>
    /// Has a language model help with a game: it answers questions, and suggests a command when the game didn't understand the
    /// player's. The model never sends anything to the game itself; only the player does, by typing a command or accepting a
    /// suggestion.
    /// </summary>
    /// <remarks>
    /// The model answers with JSON (enforced through a response schema): a command to suggest, a reply to the
    /// player, or nothing. This is more reliable on small local models than tool calling, which they often answer
    /// in plain text.
    /// </remarks>
    public class Assistant : IGameAssistant
    {
        /// <summary>
        /// How many commands the model may come up with for one request, when the game's parser wouldn't understand
        /// the earlier ones. The player only sees one that it would.
        /// </summary>
        public const int MaxSuggestionsPerRequest = 3;

        /// <summary>
        /// How big a prompt can get, in tokens, before the oldest half of what the model remembers is summarized. A trade
        /// between speed and detail, which suits a graphics card with 10 GB of memory; a faster one could do with more.
        /// </summary>
        public const int SummarizeAtTokens = 15000;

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
            Before them there can be a list of things that the player had and left somewhere, by room, with what each is in or on,
            or who has it, in parentheses. The player doesn't have those things now, and has to go there for them. Use it for
            questions about where something is, and if one of those things is what the player needs, say where it is.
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

        private const string RecapOffer = "Would you like a summary of the story so far?";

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

        // For a question that comes before the model has read the history. The first field is for the model itself: having to say
        // whether it has the answer, it doesn't take what it hasn't read for something that the game hasn't told.
        private const string EarlySchema = """
            {
              "type": "object",
              "properties": {
                "answer_is_above": { "type": "boolean" },
                "text": { "type": "string" }
              },
              "required": ["answer_is_above", "text"]
            }
            """;

        private const string EarlyNote = """
            (You haven't read all of the earlier messages yet, only the latest. Answer in this form, this time:
              {"answer_is_above": <whether the whole answer is in what you have>, "text": "<your reply to the player>"}
            If the whole answer isn't there, the text is only what you do know about it, or empty if that's nothing. Never say
            that the game hasn't told something: you can't know that yet.)
            """;

        // after an answer from only the latest turns
        private const string EarlyRemark = "I haven't read the whole story yet, so ask me again in a minute.";

        // the model says this all the same, and it may well be wrong
        private static readonly Regex HasNotTold = new(@"\b(hasn't|has not|didn't|did not) (yet )?(told|tell|said|say|mention|give|reveal|specif)",
            RegexOptions.IgnoreCase);

        private static readonly HashSet<string> BlockedVerbs = new(StringComparer.OrdinalIgnoreCase)
        {
            "save", "restore", "quicksave", "quickrestore", "restart", "quit", "q", "script", "unscript",
        };

        private readonly IChatClient chatClient;
        private readonly ChatOptions anyStepOptions;
        private readonly ChatOptions replyOnlyOptions;
        private readonly ChatOptions suggestOnlyOptions;
        private readonly ChatOptions earlyOptions;
        private readonly GameSession session;
        private readonly Func<string?>? findModelName;
        private readonly Func<bool>? mustLoadModel;
        private readonly AssistantMemory memory;

        // The last things the player and the model said to each other, for "it" and "why". They aren't part of the memory: with
        // its own old answers there, the model repeats them, mistakes included.
        private readonly List<List<ChatMessage>> recentTalk = [];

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

        /// <param name="session">The game, which must have started.</param>
        /// <param name="contextSize">The model's context window in tokens.</param>
        /// <param name="summarizeAtTokens">How big a prompt can get before the oldest half of the history is summarized. Smaller
        /// keeps answers fast, bigger keeps details longer. Null for never.</param>
        /// <param name="mustLoadModel">Tells whether the model isn't in memory yet, so that the player can be told when an answer has
        /// to wait for it. Null if there's no telling.</param>
        /// <param name="findModelName">Tells what the model is called, or null if there's none, which can change during a game.
        /// Null if there always is one.</param>
        public Assistant(GameSession session, IChatClient chatClient, int contextSize, int? summarizeAtTokens = null,
            Func<bool>? mustLoadModel = null, Func<string?>? findModelName = null)
        {
            this.session = session;
            this.chatClient = chatClient;
            this.mustLoadModel = mustLoadModel;
            this.findModelName = findModelName;

            anyStepOptions = StepOptions("\"suggest\", \"reply\", \"none\"");
            replyOnlyOptions = StepOptions("\"reply\"");
            suggestOnlyOptions = StepOptions("\"suggest\", \"none\"");

            earlyOptions = replyOnlyOptions.Clone();
            earlyOptions.ResponseFormat = ChatResponseFormat.ForJsonSchema(JsonElement.Parse(EarlySchema), "step");

            ChatOptions readAheadOptions = replyOnlyOptions.Clone();
            readAheadOptions.MaxOutputTokens = 1;

            memory = new AssistantMemory(chatClient, SystemPrompt, readAheadOptions, contextSize, summarizeAtTokens)
            {
                CanSummarize = () => IsThere,
                Log = session.Log,
                Notify = message => Notice?.Invoke(message),
            };
        }

        /// <summary>Has the model that a server runs help with a game, for <see cref="GameSession.StartAsync"/>.</summary>
        /// <param name="server">It's left running when the game is over.</param>
        public static Func<GameSession, IGameAssistant> With(LlamaServer server) => session =>
        {
            // in the meantime, so that the first question doesn't have to wait for it
            _ = Task.Run(server.PreloadAsync);

            return new Assistant(session, new LlamaChatClient(server), LlamaServer.ContextSize, SummarizeAtTokens,
                                 () => server.MustLoad, () => server.ModelName);
        };

        public string? Name => findModelName == null ? "the model" : findModelName();

        public bool IsThere => Name != null;

        public bool IsOfferOpen => suggestion != null || isRecapOffered;

        public IReadOnlyList<string> Texts => memory.Texts;

        public event Action<string>? Notice;

        public event Action<string>? FileProblem;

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

        public void Begin(string introText)
        {
            lastGameText = $"The game has started. Its opening text:\n{introText}";

            memory.Add(lastGameText);
            memory.ReadAhead();
        }

        public void Continue(byte[]? kept, string lastTexts, bool offersRecap)
        {
            if (SavedHistory.From(kept) is { Turns.Count: > 0 } saved)
            {
                UseHistory(saved);
            }
            else
            {
                memory.Add($"We're in the middle of the game. The last things it printed:\n{lastTexts}");
            }

            isRecapDue &= offersRecap;
            lastGameText = memory.LastText;

            memory.ReadAhead();
        }

        public byte[] KeepMemory() => memory.Keep().ToBytes();

        public void SaveMemory(string savePath)
        {
            try
            {
                memory.Keep().Write(savePath);

                session.Log($"HISTORY: saved {memory.Count} exchanges");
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
        public void RestoreMemory(string savePath)
        {
            try
            {
                if (SavedHistory.Read(savePath) is not SavedHistory saved)
                {
                    session.Log("HISTORY: none saved with this game");

                    return;
                }

                UseHistory(saved);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                FileProblem?.Invoke($"What the model remembers couldn't be read: {ex.Message}");

                return;
            }

            session.Log($"HISTORY: restored {memory.Count} exchanges");

            memory.ReadAhead();
        }

        public void GoBack(byte[] kept)
        {
            if (SavedHistory.From(kept) is SavedHistory earlier)
            {
                UseHistory(earlier);
            }

            // the player knows the story
            isRecapDue = false;
            modelSpokeLast = false;
            lastGameText = memory.LastText;

            memory.ReadAhead();
        }

        /// <summary>Has the model remember what's in a saved history, and nothing else.</summary>
        private void UseHistory(SavedHistory saved)
        {
            Forget();

            memory.Use(saved);

            // nothing to tell if only the opening text is there
            isRecapDue = memory.HasStory;
        }

        /// <summary>Has the model forget the game so far, as when it starts over. What the game prints next is its beginning.</summary>
        public void Forget()
        {
            memory.Forget();
            recentTalk.Clear();

            isRecapDue = false;
        }

        public void NoteCommand(string command, ZText gameReply, bool hasMoved)
        {
            modelSpokeLast = false;
            lastGameText = DescribeCommand(command, gameReply);

            // the model would give its answers about the last room again for this one
            if (hasMoved)
            {
                recentTalk.Clear();
            }
        }

        public void NoteKey(string key, ZText gameReply)
        {
            modelSpokeLast = false;

            if (gameReply.Text.Trim().Length > 0)
            {
                lastGameText = $"I pressed {key} when the game asked for a key. The game printed:\n{gameReply}";

                memory.Add(lastGameText);
            }
        }

        public void Remember(string command, ZText gameReply) => memory.Add(DescribeCommand(command, gameReply));

        public string OfferRecap()
        {
            if (!isRecapDue)
            {
                return "";
            }

            isRecapDue = false;

            if (!IsThere)
            {
                return "";
            }

            isRecapOffered = true;

            return RecapOffer;
        }

        public void DropOffer()
        {
            suggestion = null;
            isRecapOffered = false;
        }

        // an offer is only open for the very next line: anything but yes or no is handled as usual. "n" isn't no, but north.
        public async Task<OfferAnswer?> AnswerOfferAsync(string line)
        {
            if (isRecapOffered)
            {
                isRecapOffered = false;

                if (IsAnswer(line, "y", "yes"))
                {
                    return new OfferAnswer(Reply: await TellStoryAsync());
                }

                if (IsAnswer(line, "no"))
                {
                    return new OfferAnswer();
                }
            }

            if (suggestion is not string suggested)
            {
                return null;
            }

            suggestion = null;

            if (IsAnswer(line, "y", "yes"))
            {
                session.Log($"ACCEPTED: {suggested}");

                return new OfferAnswer(suggested);
            }

            if (IsAnswer(line, "no"))
            {
                session.Log($"DECLINED: {suggested}");

                AddTalk([new ChatMessage(ChatRole.User, "(I said no.)")]);

                return new OfferAnswer();
            }

            // Passed over: with it still among the last things said, the model tends to suggest it again for whatever
            // comes next. The player may ask about it, though.
            if (!AssistantRequest.IsQuestion(line))
            {
                recentTalk.RemoveAt(recentTalk.Count - 1);
            }

            return null;
        }

        /// <summary>
        /// Has the model sum up the whole game so far in a paragraph, for a player coming back to it, or who asks for it.
        /// </summary>
        public async Task<string> TellStoryAsync()
        {
            await memory.WaitForSummaryAsync();

            bool isLoading = CheckLoading();

            // it takes all of the story to tell it
            if (memory.PauseReading() || isLoading)
            {
                Notice?.Invoke("I have to read the whole story first. This can take a minute.");
            }

            AssistantMemory.Part all = memory.Everything();

            List<ChatMessage> messages = memory.Prompt(all);
            messages.Add(new ChatMessage(ChatRole.User, RecapRequest));

            string story;
            string raw;

            try
            {
                (_, story, raw) = await GetStepAsync(messages, replyOnlyOptions);

                memory.NoteRead(all);
            }
            catch (LanguageModelException ex)
            {
                TellProblem(ex);

                return "";
            }

            session.Log($"REPLY: {story}");

            // the player may ask about something in it
            AddExchange("(I asked for a summary of the story so far.)", raw);

            modelSpokeLast = story.Length > 0;

            return story;
        }

        // if the model was the last to speak, only it can tell what "it" is ("x it"), and a yes or no may be for it
        public bool IsAboutReply(string command, bool isAnswer) => modelSpokeLast && (isAnswer || RefersBack(command));

        /// <summary>
        /// Has the model put the name of the thing in place of a pronoun ("examine it"), when the player may mean
        /// something they and the model were talking about. The game knows nothing of that: it would complain, perhaps
        /// at the cost of a turn, or take the pronoun for something else.
        /// </summary>
        public async Task<string?> ResolvePronounAsync(string line)
        {
            if (!modelSpokeLast || !RefersBack(line))
            {
                return null;
            }

            const string note = "(This hasn't been sent to the game. The player may mean something the two of you were " +
                                "just talking about, which the game doesn't know. Suggest the player's command with the " +
                                "name of the thing in place of the pronoun, and nothing else changed. If you can't tell " +
                                "what they mean, answer with \"none\".)";

            (string reply, string answer) = await AskModelAsync(line, note, line, suggestOnlyOptions);

            if (reply.Length == 0)
            {
                session.Log("PRONOUN: not resolved");

                return null;
            }

            session.Log($"REPLY: {reply}");

            AddExchange(line, answer);

            return reply;
        }

        /// <summary>Has the model answer a question. It gets to give a reply only: the answer comes from what the game has already said.</summary>
        public Task<string> AnswerAsync(string question)
        {
            const string note = "(This is a question: answer it with a reply, from what the game has already told you. You can't " +
                                "suggest commands for it. If it's about where the player can go, only name the ways that the " +
                                "room's text above mentions.)";

            return ReplyAsync(question, note, playerCommand: null, question, "", replyOnlyOptions);
        }

        public async Task<string?> HelpAsync(string line, ZText gameReply, CancellationToken cancellationToken)
        {
            string note = $"(This was sent to the game as the command \"{line}\" first. No game time passed, so the " +
                          $"game didn't act on it. It replied: \"{gameReply}\". If that already answers the player, answer " +
                          "with \"none\". Otherwise suggest a command the game understands, or reply if it was meant for " +
                          "you.)";

            try
            {
                return await ReplyAsync(line, note, line, DescribeCommand(line, gameReply), gameReply.Text.Trim(), anyStepOptions,
                    cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                session.Log("HELP: dropped, the player went on");

                return null;
            }
        }

        public void TakeBackHelp()
        {
            session.Log("HELP: not shown, the player went on");

            suggestion = null;
            modelSpokeLast = false;

            if (recentTalk.Count > 0)
            {
                recentTalk.RemoveAt(recentTalk.Count - 1);
            }
        }

        /// <summary>Has the model reply to a line, and keeps that for a while.</summary>
        /// <param name="said">What's kept of the player's side: not the note, which is only of use for this request.</param>
        /// <param name="alreadySeen">What the player has just seen, and doesn't have to be told again.</param>
        private async Task<string> ReplyAsync(string line, string note, string? playerCommand, string said, string alreadySeen,
            ChatOptions options, CancellationToken cancellationToken = default)
        {
            (string reply, string answer) = await AskModelAsync(line, note, playerCommand, options, cancellationToken);

            if (reply == alreadySeen)
            {
                reply = "";
            }

            session.Log($"REPLY: {reply}");

            // not half an answer, which the model would give again when it knows more
            if (answer.Length > 0)
            {
                AddExchange(said, answer);
            }

            modelSpokeLast = reply.Length > 0;

            return reply;
        }

        /// <summary>
        /// Asks the model about a line from the player. A command it suggests is checked first, and it gets to try
        /// again if there's something wrong with it; a good one becomes the open <see cref="suggestion"/>.
        /// </summary>
        /// <param name="note">What the model should know about the line, and what's wanted.</param>
        /// <param name="playerCommand">The player's command, which a suggestion would replace. Null if the line isn't
        /// one.</param>
        /// <param name="cancellationToken">For help in the background. The player isn't waiting for that, so they aren't told that it
        /// takes long.</param>
        /// <returns>What to tell the player, which may be nothing, and the model's final answer as it gave it, for the
        /// history; empty if it's better forgotten.</returns>
        private async Task<(string Reply, string Answer)> AskModelAsync(string playerInput, string note,
            string? playerCommand, ChatOptions options, CancellationToken cancellationToken = default)
        {
            string state = $"The game's status line: {DescribeStatus()}\n\n{await DescribeStateAsync()}".Trim();

            // "what does that mean?" is mostly about this, and what the player and the model said comes after it otherwise
            if (options == replyOnlyOptions && !modelSpokeLast && lastGameText.Length > 0)
            {
                state += $"\n\nThe last thing that happened in the game, just now:\n{lastGameText}";
            }

            session.Log($"STATE:\n{state}");

            await memory.WaitForSummaryAsync(cancellationToken);

            if (CheckLoading() && !cancellationToken.CanBeCanceled)
            {
                Notice?.Invoke("The model has to be loaded first. One moment.");
            }

            bool isEarly = memory.PauseReading();

            try
            {
                return await AskInStepsAsync(playerInput, note, playerCommand, state, options, isEarly, cancellationToken);
            }
            finally
            {
                memory.ReadAhead();
            }
        }

        /// <summary>Asks as often as it takes, for <see cref="AskModelAsync"/>.</summary>
        /// <param name="isEarly">The model hasn't read the history yet, and the player shouldn't have to wait for that.</param>
        private async Task<(string Reply, string Answer)> AskInStepsAsync(string playerInput, string note, string? playerCommand,
            string state, ChatOptions options, bool isEarly, CancellationToken cancellationToken)
        {
            List<ChatMessage> turn = [new(ChatRole.User, $"{playerInput}\n\n{note}")];
            bool hasAsked = false;

            for (int step = 0; step < MaxSuggestionsPerRequest; step++)
            {
                string action;
                string text;
                string raw;

                try
                {
                    (action, text, raw) = await NextStepAsync(turn, state, options, isEarly, cancellationToken);
                }
                catch (LanguageModelException ex)
                {
                    // being cancelled can look like a failure
                    cancellationToken.ThrowIfCancellationRequested();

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

                    session.Log($"ASKED: {text}");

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

                session.Log($"REJECTED: {text}: {problem}");

                turn.Add(new ChatMessage(ChatRole.User, $"(The player hasn't seen that suggestion. {problem} " +
                    "Suggest a different command that does what the player asked, or answer with \"none\".)"));
            }

            // the player saw none of its suggestions, so the history shouldn't say there was one
            return ("", NoAnswer);
        }

        /// <summary>
        /// Tells the player why the model can't answer. The game goes on without it.
        /// </summary>
        private void TellProblem(LanguageModelException problem)
        {
            lastProblem = problem.Message;

            session.Log($"PROBLEM: {problem.Message}");

            Notice?.Invoke(problem.Problem switch
            {
                LanguageModelProblem.NoModel => "There's no language model yet. You can download one in ZorkML's settings.",
                LanguageModelProblem.NoServer => "llama.cpp's server, which runs the language model, isn't there. ZorkML's README says how to get it.",
                _ => problem.Message,
            });
        }

        /// <summary>
        /// Whether the answer has to wait for the model to be loaded: at first, and when it's another one now. It also has to read
        /// the whole history then.
        /// </summary>
        private bool CheckLoading()
        {
            if (mustLoadModel?.Invoke() != true)
            {
                return false;
            }

            session.Log("MODEL: not loaded");

            memory.NoteLoading();

            return true;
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
            ParserCheck? check = await session.Shadow.CheckAsync(session.Game, command);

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

            return AssistantRequest.WordsOf(firstPart).Any(word => Pronouns.Contains(word));
        }

        private static string WithoutArticles(string command) =>
            string.Join(' ', AssistantRequest.WordsOf(command).Where(word => word is not ("the" or "a" or "an")));

        private async Task<(string Action, string Text, string Raw)> NextStepAsync(List<ChatMessage> turn,
            string state, ChatOptions options, bool isEarly, CancellationToken cancellationToken)
        {
            if (isEarly)
            {
                // for a command, the latest turns will do
                return options == replyOnlyOptions
                    ? await AnswerEarlyAsync(turn, state, cancellationToken)
                    : await GetStepAsync(CompletePrompt(memory.EarlyPrompt(), turn, state), options, cancellationToken);
            }

            AssistantMemory.Part all = memory.Everything();

            (string Action, string Text, string Raw) step =
                await GetStepAsync(CompletePrompt(memory.Prompt(all), turn, state), options, cancellationToken);

            memory.NoteRead(all);

            return step;
        }

        /// <summary>
        /// Has the model answer a question from the latest turns, as well as it can. The player is told if there may be more to it.
        /// </summary>
        private async Task<(string Action, string Text, string Raw)> AnswerEarlyAsync(List<ChatMessage> turn, string state,
            CancellationToken cancellationToken)
        {
            List<ChatMessage> messages = CompletePrompt(memory.EarlyPrompt(), turn, $"{state}\n\n{EarlyNote}");

            string raw = await GetAnswerAsync(messages, earlyOptions, cancellationToken);

            string text;
            bool isWhole;

            try
            {
                using JsonDocument json = JsonDocument.Parse(raw);

                text = (json.RootElement.GetProperty("text").GetString() ?? "").Trim();
                isWhole = json.RootElement.GetProperty("answer_is_above").GetBoolean() && text.Length > 0;
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                // it was cut short, most likely
                text = "";
                isWhole = false;
            }

            if (!isWhole && HasNotTold.IsMatch(text))
            {
                text = "";
            }

            const string action = "reply";

            return isWhole
                ? (action, text, JsonSerializer.Serialize(new { action, text }))
                : (action, $"{text} {EarlyRemark}".Trim(), "");
        }

        /// <summary>Puts what's only for the current request after the history.</summary>
        private List<ChatMessage> CompletePrompt(List<ChatMessage> messages, List<ChatMessage> turn, string state)
        {
            // after the history, so that its changing doesn't make the model read that again
            if (recentTalk.Count > 0)
            {
                messages.Add(new ChatMessage(ChatRole.User, "(The last things you and I said to each other:)"));
                messages.AddRange(recentTalk.SelectMany(exchange => exchange));
            }

            // the state goes with the current request only, so history doesn't fill up with old copies of it
            messages.Add(new ChatMessage(ChatRole.User, $"{state}\n\nThe player says:\n{turn[0].Text}"));
            messages.AddRange(turn.Skip(1));

            return messages;
        }

        private async Task<(string Action, string Text, string Raw)> GetStepAsync(List<ChatMessage> messages,
            ChatOptions options, CancellationToken cancellationToken = default)
        {
            string raw = await GetAnswerAsync(messages, options, cancellationToken);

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

        private async Task<string> GetAnswerAsync(List<ChatMessage> messages, ChatOptions options, CancellationToken cancellationToken)
        {
            ChatResponse response = await chatClient.GetResponseAsync(messages, options, cancellationToken);

            string raw = response.Text.Trim();

            session.Log($"MODEL: {raw}");

            return raw;
        }

        /// <summary>
        /// What the player could see right now by looking around and checking the inventory, for the model.
        /// </summary>
        private async Task<string> DescribeStateAsync()
        {
            string? room = await session.Shadow.AskAsync(session.Game, "look");
            string? inventory = await session.Shadow.AskAsync(session.Game, "inventory");

            // without a fresh description, the last one the game printed has to do
            string state = room == null
                ? session.Map.Describe(session.Game.Location)
                : "The current room, as it is right now. Anything here that the player could take is mentioned in this " +
                  $"text:\n{room}";

            if (inventory != null)
            {
                state += "\n\nWhat the player already has, as it is right now. These things are not in the room any " +
                         $"more:\n{inventory}";
            }

            string things = session.Map.DescribeThings(session.Game.Location);

            // first, as what comes last is what the model takes "it" for
            if (things.Length > 0)
            {
                state = "What the player had before and left somewhere, by room, where they last saw it. They don't have these " +
                        $"things now:\n{things}\n\n{state}";
            }

            return state.Trim();
        }

        private string DescribeStatus() =>
            session.Game.Status?.ToString() ?? (session.Game.Location is ZLocation room ? $"Location: {room.Name}" : "No status line");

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

        /// <summary>Drops what the model is working on: a call that waits for it fails.</summary>
        public void Dispose()
        {
            chatClient.Dispose();

            GC.SuppressFinalize(this);
        }
    }
}
