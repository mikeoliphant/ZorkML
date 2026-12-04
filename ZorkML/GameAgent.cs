using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OllamaSharp;
using OllamaSharp.Models;

namespace ZorkML
{
    /// <summary>
    /// Sits between the player and a <see cref="ZGame"/>: takes plain-English requests, and carries them out by
    /// having the LLM send parser commands to the game, one step at a time.
    /// </summary>
    /// <remarks>
    /// Each step, the model answers with JSON (enforced through a response schema): either a command to send to
    /// the game, whose output is fed back for the next step, or a reply to the player, which ends the request.
    /// This is more reliable on small local models than tool calling, which they often answer in plain text.
    /// </remarks>
    public class GameAgent
    {
        /// <summary>
        /// How many commands the model may send for one request, counting ones the game didn't act on (rephrasing
        /// attempts). Only one of them may be acted on; see <see cref="RespondAsync"/>.
        /// </summary>
        public const int MaxCommandsPerRequest = 4;

        /// <summary>How many past exchanges are sent to the model with each request.</summary>
        public const int MaxHistoryTurns = 6;

        private const string SystemPrompt = """
            You are the player's assistant in a classic Infocom-style text adventure. The player tells you in plain
            English what they want to do. You carry it out by sending commands to the game's parser, one at a time,
            and then reply to the player.

            Respond with JSON only, in one of three forms:
              {"action": "command", "text": "<one parser command>"}
                  Sends a command to the game. The game's response comes back to you in the next message.
              {"action": "goto", "text": "<a room, exactly as listed under known rooms>"}
                  Walks the known route to that room for you. Use it whenever the player wants to go to a room
                  that's listed.
              {"action": "reply", "text": "<message to the player>"}
                  Ends your turn: use it when you're finished, or need to ask the player something.

            How the parser works:
            - Commands are short imperative phrases: VERB, VERB NOUN, or VERB NOUN PREPOSITION NOUN.
              Examples: "north", "take lamp", "open the door", "put sword in case".
            - Directions: n, s, e, w, ne, nw, se, sw, u, d, in, out.
            - Common commands: look, inventory, examine X, take all, drop X, wait, again.
            - Use words the game itself has used. If it says it doesn't know a word, rephrase with another word
              from the game's text.

            Rules:
            - The game decides what is possible, not you. Whenever the player's input is something to do in the
              game, send a command and let the game answer, even if you expect it to fail. Never refuse, or
              answer on the game's behalf.
            - If the player's input already looks like a command (such as "read book", "spells", "open eyes",
              "hint" or "xyzzy"), send it exactly as typed. Every game has its own special commands, and you
              don't know them all.
            - Turn plain-English requests into commands: "check my stuff" becomes inventory, "look around"
              becomes look, "list my spells" becomes spells.
            - Questions get a reply and nothing else: never a command or a goto. Answer from what the game has
              already told you (the current room's description, the known rooms, earlier game text). If it hasn't
              said, tell the player so, and which command would find out (such as inventory or look).
            - Do only what the player asked. Each request allows one action that the game acts on: once a command
              has taken effect, or after a goto, your turn ends and the game's text is the answer. Commands the game
              didn't understand don't count, so you can rephrase those.
            - If a command fails, don't repeat it. Try at most one rephrasing, then reply.
            - To go to a known room, use goto. Never work out directions yourself for a room that's listed.
            - For questions about the current room, such as its exits, use its most recent description.
            - Rely only on what the game has told you. Never invent rooms, objects or events. If the game hasn't
              said something, tell the player so.
            - Don't solve puzzles or make choices on the player's behalf.
            - The player sees the game's text directly, so never repeat or summarize it. Replies are one short
              sentence that adds something, or empty ("text": "") if there's nothing to add. A question's answer
              is the exception: answer it directly, briefly.
            - You can't save, restore, restart or quit. The player can type those with a "!" in front, e.g. "!save".
            """;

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
            "save", "restore", "restart", "quit", "q", "script", "unscript",
        };

        private readonly IChatClient chatClient;
        private readonly ChatOptions anyStepOptions;
        private readonly ChatOptions replyOnlyOptions;
        private readonly ZGame game;
        private readonly TextWriter? log;
        private readonly List<List<ChatMessage>> history = [];
        private readonly GameMap map = new();
        private readonly LearnedWords learnedWords = new();

        /// <param name="contextSize">The model's context window in tokens (Ollama's num_ctx).</param>
        /// <param name="log">Optional transcript of everything exchanged with the model and the game.</param>
        public GameAgent(IChatClient chatClient, ZGame game, int contextSize, TextWriter? log = null)
        {
            this.chatClient = chatClient;
            this.game = game;
            this.log = log;

            anyStepOptions = StepOptions(contextSize, "\"command\", \"goto\", \"reply\"");
            replyOnlyOptions = StepOptions(contextSize, "\"reply\"");
        }

        /// <summary>
        /// Chat options whose response schema only allows the given actions, so the model can't take any other.
        /// </summary>
        private static ChatOptions StepOptions(int contextSize, string actions)
        {
            ChatOptions options = new()
            {
                Temperature = 0.2f,
                ResponseFormat = ChatResponseFormat.ForJsonSchema(
                    JsonElement.Parse(string.Format(StepSchema, actions)), "step"),
            };
            options.AddOllamaOption(OllamaOption.NumCtx, contextSize);

            return options;
        }

        /// <summary>
        /// Raised for each command sent to the game, by the model or the player, with the game's reply (styled, for
        /// a front end to show; its plain text is what the model sees). The flag is true when the command is the
        /// player's input as typed, which a front end has already shown, so it needn't show the command again.
        /// </summary>
        public event Action<string, ZText, bool>? CommandExecuted;

        /// <summary>
        /// Records the game's opening text, so the model knows where things start.
        /// </summary>
        public void Begin(string introText)
        {
            // the opening text normally describes the starting room, as a look would
            map.Record(null, "look", game.Location, introText);

            AddPlayerNote($"The game has started. Its opening text:\n{introText}");
        }

        /// <summary>
        /// Sends a command straight to the game, bypassing the model (which is told about it afterwards).
        /// </summary>
        public async Task<ZText> SendDirectAsync(string command)
        {
            (ZText reply, _) = await RunCommandAsync(command, announce: false);

            CommandExecuted?.Invoke(command, reply, true);

            AddPlayerNote($"I typed this command to the game myself: {command}\nThe game replied:\n{reply}");

            return reply;
        }

        /// <summary>
        /// Sends a key press, when the game is waiting for one (<see cref="ZInputMode.Key"/>), as typed: not
        /// trimmed (games often want Space), and not recorded in the map, since a key isn't a way between rooms even
        /// when a scene moves the player. The model is told what the game printed.
        /// </summary>
        /// <param name="key">One character, or empty for Enter.</param>
        public async Task<ZText> SendKeyAsync(string key)
        {
            ZText reply = await game.SendAsync(key);

            string name = key switch { "" => "Enter", " " => "Space", _ => key };

            Log($"KEY: {name}\n{reply}");

            if (reply.Text.Trim().Length > 0)
            {
                AddPlayerNote($"I pressed {name} when the game asked for a key. The game printed:\n{reply}");
            }

            return game.IsFinished ? reply.Append("\n\n(The game has ended.)") : reply;
        }

        /// <summary>
        /// Carries out a plain-English request, and returns the model's closing reply to the player.
        /// </summary>
        public async Task<string> RespondAsync(string playerInput)
        {
            Log($"PLAYER: {playerInput}");

            string? gameAttempt = null;
            string? attempt = null;
            ZText? heldReply = null;

            // a question gets a reply only, never an action: the answer comes from what the game has already said
            bool question = IsQuestion(playerInput);

            // anything but a question goes to the game first, with any learned word substitutions applied. The model
            // only gets it if the game didn't act on it, which shows as no game time passing.
            if (!playerInput.Contains('?'))
            {
                attempt = learnedWords.Apply(playerInput);

                if (attempt != playerInput)
                {
                    Log($"SUBSTITUTED: {playerInput} → {attempt}");
                }

                (ZText gameReply, bool acted) = await RunCommandAsync(attempt, announce: false);

                if (acted)
                {
                    CommandExecuted?.Invoke(attempt, gameReply, attempt == playerInput);

                    AddPlayerNote($"I typed this command to the game myself: {attempt}\nThe game replied:\n{gameReply}");

                    return "";
                }

                // the player only sees this if the model doesn't send a command in its place (and for a question the
                // model answers, so the game's "I don't know the word..." isn't shown)
                heldReply = question ? null : gameReply;

                gameAttempt = question
                    ? ""
                    : $"\n\n(This was sent to the game as the command \"{attempt}\" first. No game time " +
                      $"passed, so the game didn't act on it. It replied: \"{gameReply}\". If that already " +
                      "answers the player, reply with empty text. Otherwise translate it into commands the " +
                      "game understands, or reply if it was meant for you.)";
            }

            if (question)
            {
                gameAttempt += "\n\n(This is a question: answer it with a reply, from what the game has already " +
                               "told you. You can't send commands for it.)";
            }

            string request = $"[{DescribeStatus()}]\n{playerInput}{gameAttempt}";

            List<ChatMessage> turn = [new(ChatRole.User, request)];
            int commandsSent = 0;
            bool gameActed = false;
            string? reply = null;

            // The model gets one action the game acts on: a command that takes effect, or a goto (the one
            // multi-step action, walked by code). That ends the request, with no reply: the game's text is the
            // answer. Commands the game didn't act on can be rephrased, up to the limit; after that, the schema only
            // allows a reply, so the model can't carry on by itself.
            for (int step = 0; step < MaxCommandsPerRequest + 2 && reply == null && !game.IsFinished; step++)
            {
                bool replyOnly = question || gameActed || commandsSent >= MaxCommandsPerRequest;

                (string action, string text, string raw) = await NextStepAsync(turn, replyOnly);

                turn.Add(new ChatMessage(ChatRole.Assistant, raw));

                string feedback;

                if (replyOnly || action == "reply")
                {
                    reply = text;
                    break;
                }

                if (action == "goto")
                {
                    (feedback, int sent, string? stopped) = await GoToAsync(text);

                    commandsSent += sent;
                    gameActed = sent > 0;

                    // the player should know the walk didn't get there, rather than be left to work it out
                    reply = stopped;
                }
                else
                {
                    (feedback, bool sent, bool acted) = await TryCommandAsync(text);

                    commandsSent += sent ? 1 : 0;
                    gameActed = acted;

                    // the model's rephrasing worked where the player's command didn't: learn from the difference
                    if (acted && attempt != null && learnedWords.Learn(attempt, text) is (string word, string replacement))
                    {
                        Log($"LEARNED: {word} → {replacement}");
                    }
                }

                turn.Add(new ChatMessage(ChatRole.User, feedback));

                // the game's own text answers the request, so the model isn't asked to comment on or summarize it
                if (gameActed)
                {
                    break;
                }
            }

            reply ??= "";

            // the model didn't replace the player's command, so the game's answer to it stands (as for "score")
            if (heldReply != null && attempt != null && commandsSent == 0)
            {
                CommandExecuted?.Invoke(attempt, heldReply, attempt == playerInput);
            }

            Log($"REPLY: {reply}");

            AddTurn(turn);

            return reply;
        }

        private static readonly string[] QuestionWords =
        [
            "what", "where", "which", "who", "whom", "whose", "why", "how", "when",
            "can", "could", "should", "would", "will", "is", "are", "am", "do", "does", "did", "have", "has",
        ];

        /// <summary>
        /// Whether the player is asking something rather than asking for something to be done: a question mark, or a
        /// question word first ("what directions can I go").
        /// </summary>
        private static bool IsQuestion(string input)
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

            return QuestionWords.Contains(first, StringComparer.OrdinalIgnoreCase);
        }

        private async Task<(string Action, string Text, string Raw)> NextStepAsync(List<ChatMessage> turn,
            bool replyOnly)
        {
            List<ChatMessage> messages = [new(ChatRole.System, SystemPrompt)];
            messages.AddRange(history.SelectMany(past => past));

            // the map goes with the current request only, so history doesn't fill up with old copies of it
            string state = map.Describe(game.Location);

            if (turn.Count == 1 && state.Length > 0)
            {
                Log($"STATE:\n{state}");
            }

            messages.Add(state.Length > 0 ? new ChatMessage(ChatRole.User, $"{state}\n\n{turn[0].Text}") : turn[0]);
            messages.AddRange(turn.Skip(1));

            ChatResponse response =
                await chatClient.GetResponseAsync(messages, replyOnly ? replyOnlyOptions : anyStepOptions);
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
        /// Sends a command from the model, unless it's not allowed. Returns the message to feed back, whether the
        /// command was sent, and whether the game acted on it.
        /// </summary>
        private async Task<(string Feedback, bool Sent, bool Acted)> TryCommandAsync(string command)
        {
            string verb = command.Split(' ', 2)[0];

            if (BlockedVerbs.Contains(verb))
            {
                Log($"BLOCKED: {command}");

                return ($"Refused: you can't use \"{verb}\". The player can type \"!{command}\" themselves.", false,
                    false);
            }

            (ZText reply, bool acted) = await RunCommandAsync(command);

            string noTime = acted ? "" : "\n(No game time passed: the game didn't act on this command.)";

            return ($"Game output:\n{reply}{noTime}\n\n[{DescribeStatus()}]", true, acted);
        }

        /// <summary>
        /// Walks the known route to a room, one command at a time, stopping if a step doesn't arrive where the map
        /// says it should. Returns the message to feed back, how many commands were sent, and, if the walk stopped
        /// short, a note for the player saying where.
        /// </summary>
        private async Task<(string Feedback, int Sent, string? Stopped)> GoToAsync(string destination)
        {
            ZLocation? here = game.Location;
            GameMap.Route? route = here == null ? null : map.FindRoute(here.Id, destination);

            if (route == null)
            {
                Log($"NO ROUTE: {destination}");

                return ($"Refused: no known route to \"{destination}\". Use a room exactly as listed, or send " +
                        "commands instead.", 0, null);
            }

            StringBuilder outputs = new();
            int sent = 0;
            string outcome = $"Arrived at {route.Label}.";
            string? stopped = null;

            foreach (GameMap.RouteStep step in route.Steps)
            {
                (ZText reply, _) = await RunCommandAsync(step.Command);
                sent++;

                outputs.AppendLine($"> {step.Command}\n{reply}\n");

                // the game's own text says why it ended
                if (game.IsFinished)
                {
                    outcome = "Stopped: the game has ended.";
                    break;
                }

                if (game.Location?.Id != step.Room)
                {
                    string where = game.Location?.Name ?? "somewhere the map doesn't know";

                    stopped = $"Stopped on the way to {route.Label}: \"{step.Command}\" led to {where}, not where " +
                              "the map expected.";

                    outcome = "Stopped: that step didn't lead where the map said it would.";
                    break;
                }
            }

            if (stopped != null)
            {
                Log($"GOTO STOPPED: {stopped}");
            }

            return ($"Game output:\n{outputs}{outcome}\n\n[{DescribeStatus()}]", sent, stopped);
        }

        /// <summary>
        /// Sends a command to the game, and returns its reply and whether the game acted on it.
        /// </summary>
        /// <remarks>
        /// "Acted" means game time passed or the location changed. Games don't advance time for input their parser
        /// couldn't make sense of, such as unknown words or objects that aren't there. Without status values
        /// (V4+), there's no way to tell unless the player moved, so the game is assumed to have acted.
        /// </remarks>
        /// <param name="announce">Whether to raise <see cref="CommandExecuted"/>; otherwise the caller decides.</param>
        private async Task<(ZText Reply, bool Acted)> RunCommandAsync(string command, bool announce = true)
        {
            ZStatusLine? before = game.Status;
            ZLocation? beforeRoom = game.Location;

            ZText reply = await game.SendAsync(command);

            ZStatusLine? after = game.Status;
            ZLocation? afterRoom = game.Location;

            bool acted = before == null || after == null || game.IsFinished ||
                         after.TurnsOrMinutes != before.TurnsOrMinutes || afterRoom != beforeRoom;

            map.Record(beforeRoom, command, afterRoom, reply.Text);

            Log($"COMMAND: {command}{(acted ? "" : " (no time passed)")}\n{reply}");

            if (announce)
            {
                CommandExecuted?.Invoke(command, reply, false);
            }

            return (game.IsFinished ? reply.Append("\n\n(The game has ended.)") : reply, acted);
        }

        private string DescribeStatus() =>
            game.Status?.ToString() ?? (game.Location is ZLocation room ? $"Location: {room.Name}" : "No status line");

        private void AddPlayerNote(string text) => AddTurn([new ChatMessage(ChatRole.User, text)]);

        private void AddTurn(List<ChatMessage> turn)
        {
            history.Add(turn);

            if (history.Count > MaxHistoryTurns)
            {
                history.RemoveAt(0);
            }
        }

        private void Log(string text)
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
