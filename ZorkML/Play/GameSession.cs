namespace ZorkML
{
    /// <summary>
    /// A game that's being played: the story, its map, and the assistant, if there is one, set up and torn down together. It decides
    /// what becomes of each line from the player. A front end only has to pass those on, and show what comes of them.
    /// </summary>
    public class GameSession : IAsyncDisposable
    {
        // a line that starts with it is for the game exactly as it is
        private const char AsTyped = '!';

        // sooner than this, the player still knows what happened, and the text is on the screen
        private static readonly TimeSpan MinRecapAge = TimeSpan.FromHours(3);

        // for an assistant that has nothing else to go on
        private const int MaxLastTexts = 10;

        private readonly Shortcuts shortcuts;
        private readonly StreamWriter? log;

        // the last command sent to the game, for "again" and "oops"
        private string? lastCommand;

        private GameSession(string storyPath, IGame game, GameMap map, Func<GameSession, IGameAssistant>? createAssistant, string? logFolder)
        {
            Game = game;
            Map = map;
            Shadow = game.CreateShadow();
            shortcuts = new Shortcuts(game.Dictionary);

            if (createAssistant == null)
            {
                return;
            }

            logFolder ??= AppSettings.LogFolder;

            Directory.CreateDirectory(logFolder);

            LogPath = Path.Combine(logFolder,
                $"{Path.GetFileNameWithoutExtension(storyPath)}-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            log = new StreamWriter(LogPath) { AutoFlush = true };

            Assistant = createAssistant(this);
        }

        public IGame Game { get; }

        /// <summary>The map learned from play so far. It changes with each command, so look at it only between them.</summary>
        public GameMap Map { get; }

        /// <summary>A copy of the game, to try things out in.</summary>
        public IShadowGame Shadow { get; }

        /// <summary>Helps the player. Null to play without.</summary>
        public IGameAssistant? Assistant { get; }

        /// <summary>The game's opening text. Empty if the game goes on from an earlier time.</summary>
        public ZText IntroText { get; private init; } = ZText.Plain("");

        /// <summary>What was printed and entered before, if the game goes on from an earlier time. Otherwise null.</summary>
        public IReadOnlyList<KeptText>? EarlierTexts { get; private init; }

        /// <summary>For after an offer (<see cref="IGameAssistant.IsOfferOpen"/>), where the player has a keyboard to answer with.</summary>
        public const string OfferHint = " (y for yes)";

        /// <summary>The transcript of everything exchanged with the assistant and the game. Null without an assistant.</summary>
        public string? LogPath { get; }

        /// <summary>
        /// Raised for each command sent to the game, with the game's reply. The flag is true when the command is the player's input as
        /// typed, which a front end has already shown, so it needn't show the command again. It's false for a suggestion
        /// the player accepted, a step on the way to a place, or a command that was repeated or corrected.
        /// </summary>
        public event Action<string, ZText, bool>? CommandExecuted;

        /// <summary>Raised with a message for the player that isn't from the game or the assistant, such as why "goto" stopped.</summary>
        public event Action<string>? Notice;

        /// <summary>Raised when it's known what a line stands for, before anything is sent. Not for what the assistant takes.</summary>
        public event Action<Shortcuts.Result>? LineRead;

        /// <summary>
        /// Loads the story and runs it up to its first input request, or goes on where the player left it.
        /// </summary>
        /// <param name="createAssistant">Makes the assistant for the session. Null to play without one.</param>
        /// <param name="logFolder">Where to write the transcript; by default <see cref="AppSettings.LogFolder"/>.</param>
        /// <param name="place">The player's place in the game, to go on from if there's one. Null to start at the beginning.</param>
        public static async Task<GameSession> StartAsync(string storyPath, Func<GameSession, IGameAssistant>? createAssistant = null,
            string? logFolder = null, KeptPlace? place = null)
        {
            GameMap map = new() { IsSavedWithGame = true };

            KeptGame? kept = place == null ? null : await place.ContinueAsync(map);

            IGame game = kept?.Game ?? GameLoader.Load(storyPath);

            try
            {
                if (kept != null)
                {
                    GameSession continued = new(storyPath, game, map, createAssistant, logFolder) { EarlierTexts = kept.Texts };

                    IEnumerable<string> printed = kept.Texts.Where(text => text.Kind == nameof(OutputKind.Game)).Select(text => text.Text);

                    continued.Assistant?.Continue(kept.Memory, string.Join('\n', printed.TakeLast(MaxLastTexts)), kept.Age >= MinRecapAge);

                    return continued;
                }

                ZText introText = await game.StartAsync();

                GameSession session = new(storyPath, game, map, createAssistant, logFolder) { IntroText = introText };

                await session.Shadow.LocateAsync(game);

                // the opening text normally describes the starting room, as a look would
                map.Record(null, "look", game.Location, introText.Text);

                session.Assistant?.Begin(introText.Text);

                return session;
            }
            catch
            {
                await game.DisposeAsync();

                throw;
            }
        }

        /// <summary>
        /// Handles a line from the player. Returns what the assistant has to say, which may be nothing. The game's own text arrives
        /// through <see cref="CommandExecuted"/>.
        /// </summary>
        public async Task<string> RespondAsync(string line)
        {
            line = line.Trim();

            if (line.Length == 0)
            {
                return "";
            }

            if (line.StartsWith(AsTyped))
            {
                string command = line[1..].Trim();

                Assistant?.DropOffer();
                LineRead?.Invoke(new Shortcuts.Result(command));

                await SendAsync(command, isTyped: true);

                return Assistant?.OfferRecap() ?? "";
            }

            Log($"PLAYER: {line}");

            string reply = await HandleLineAsync(line);

            return reply.Length > 0 ? reply : Assistant?.OfferRecap() ?? "";
        }

        /// <summary>Walks to a room that the player chose on the map (<see cref="Walker"/>).</summary>
        public async Task GoToAsync(ZLocation room)
        {
            Log($"PLAYER: goto {room.Name} (chosen on the map)");

            Assistant?.DropOffer();

            if (!await Shadow.IsAtCommandPromptAsync(Game))
            {
                Tell("The game wants an answer first.");

                return;
            }

            Tell(await new Walker(Game, Map, Shadow).WalkAsync(room, step => SendAsync(step, isTyped: false)));
        }

        /// <summary>
        /// Finds out who a line is for, and has them handle it. The order matters: the first that it fits gets it.
        /// </summary>
        private async Task<string> HandleLineAsync(string line)
        {
            if (Assistant != null && await Assistant.AnswerOfferAsync(line) is OfferAnswer offerAnswer)
            {
                if (offerAnswer.Command is string accepted)
                {
                    await SendAsync(accepted, isTyped: false);
                }

                return offerAnswer.Reply;
            }

            // an answer to a question of the game's own, such as whether to quit, is for the game exactly as it is
            bool isForGame = !await Shadow.IsAtCommandPromptAsync(Game);

            IGameAssistant? helper = Assistant is { IsThere: true } ? Assistant : null;

            if (!isForGame)
            {
                if (helper != null && AssistantRequest.IsSummary(line))
                {
                    return await helper.TellStoryAsync();
                }

                if (Walker.PlaceIn(line, Map) is string place)
                {
                    LineRead?.Invoke(new Shortcuts.Result(line));

                    Tell(await new Walker(Game, Map, Shadow).WalkAsync(place, step => SendAsync(step, isTyped: false)));

                    return "";
                }

                if (shortcuts.Find(line, lastCommand) is Shortcuts.Result shortcut)
                {
                    if (shortcut.Command is not string command)
                    {
                        LineRead?.Invoke(shortcut);
                        Tell(shortcut.Message);

                        return "";
                    }

                    if (helper?.IsAboutReply(command, shortcut.IsAnswer) != true)
                    {
                        LineRead?.Invoke(shortcut);

                        await SendAsync(command, isTyped: !shortcut.IsOther);

                        return "";
                    }

                    line = shortcut.IsAnswer ? line : command;
                }

                line = shortcuts.UseKnownWords(line);
            }

            if (helper == null)
            {
                LineRead?.Invoke(new Shortcuts.Result(line));

                await SendAsync(line, isTyped: true, isAnswer: isForGame);

                return "";
            }

            return await HandleWithHelpAsync(line, isForGame, helper);
        }

        /// <summary>
        /// Handles a line that isn't one of the usual commands, with the assistant's help. Anything but a clear question goes to the
        /// game first. The assistant only gets it if the game didn't act on it.
        /// </summary>
        private async Task<string> HandleWithHelpAsync(string line, bool isForGame, IGameAssistant helper)
        {
            bool isQuestion = AssistantRequest.IsQuestion(line);

            if (!isForGame)
            {
                if (line.Contains('?'))
                {
                    return await helper.AnswerAsync(line);
                }

                if (!isQuestion && await helper.ResolvePronounAsync(line) is string suggestion)
                {
                    return suggestion;
                }
            }

            (ZText reply, bool hasActed) = await RunCommandAsync(line, isForGame);

            // the game asking something of its own, such as whether to quit, needs the player's answer and not a suggestion
            bool isDone = hasActed || isForGame || !await Shadow.IsAtCommandPromptAsync(Game);

            // the assistant answers a question, so the game's "I don't know the word..." isn't shown for one
            if (isDone || !isQuestion)
            {
                CommandExecuted?.Invoke(line, reply, true);
            }

            if (isDone)
            {
                helper.Remember(line, reply);

                return "";
            }

            return await helper.HelpAsync(line, reply, isQuestion);
        }

        /// <summary>
        /// Sends a key press, when the game is waiting for one (<see cref="ZInputMode.Key"/>), as typed: not
        /// trimmed (games often want Space), and not recorded in the map as a way, since a key isn't one between rooms even
        /// when a scene moves the player.
        /// </summary>
        /// <param name="key">One character, or empty for Enter.</param>
        public async Task<ZText> SendKeyAsync(string key)
        {
            ZLocation? before = Game.Location;

            ZText reply = await Game.SendAsync(key);

            await Shadow.LocateAsync(Game);

            Map.RecordKey(Game, before, reply.Text);

            string name = key switch { "" => "Enter", " " => "Space", _ => key };

            Log($"KEY: {name}\n{reply}");

            // a game can ask for a key to confirm it
            if (Game.WasRestarted)
            {
                Assistant?.Forget();
            }

            Assistant?.NoteKey(name, reply);

            return WithEnd(reply);
        }

        /// <summary>
        /// Puts the ways out of the player's room on the map, if they aren't there yet or can have changed. It takes a moment, so it's for
        /// when the player has the reply already.
        /// </summary>
        /// <returns>Whether there was anything to do.</returns>
        public async Task<bool> FindExitsAsync()
        {
            if (Game.IsFinished || Game.Location is not ZLocation room || !Map.NeedsExits(room))
            {
                return false;
            }

            await Shadow.FindExitsAsync(Game, Map);

            return true;
        }

        /// <summary>Sends a command whose reply is all there is to say.</summary>
        /// <param name="isTyped">Whether it's the player's own line (<see cref="CommandExecuted"/>).</param>
        /// <param name="isAnswer">Whether it's an answer to a question of the game's own.</param>
        private async Task SendAsync(string command, bool isTyped, bool isAnswer = false)
        {
            (ZText reply, _) = await RunCommandAsync(command, isAnswer);

            CommandExecuted?.Invoke(command, reply, isTyped);

            Assistant?.Remember(command, reply);
        }

        /// <summary>
        /// Sends a command to the game, and returns its reply and whether the game acted on it.
        /// </summary>
        /// <param name="isAnswer">It's an answer to a question of the game's own, and so not a command to repeat.</param>
        /// <remarks>
        /// "Acted" means game time passed or the location changed. Games don't advance time for input their parser
        /// couldn't make sense of, such as unknown words or objects that aren't there. Without status values (V4+), it's
        /// whether the parser understands the command, tried out in the shadow game first. Saving and restoring count too,
        /// though they take no time.
        /// </remarks>
        private async Task<(ZText Reply, bool HasActed)> RunCommandAsync(string command, bool isAnswer)
        {
            ZStatusLine? before = Game.Status;
            ZLocation? beforeRoom = Game.Location;

            bool isUnderstood = true;

            // only an assistant makes use of it
            if (before == null && Assistant != null && await Shadow.CheckAsync(Game, command) is ParserCheck check)
            {
                isUnderstood = check.Understood;
            }

            ZText reply = await Game.SendAsync(command);

            await Shadow.LocateAsync(Game);

            if (!isAnswer)
            {
                lastCommand = command;
            }

            ZStatusLine? after = Game.Status;
            bool hasMoved = Game.Location != beforeRoom;

            bool tookTime = (before == null || after == null) ? isUnderstood
                                                              : after.TurnsOrMinutes != before.TurnsOrMinutes;

            bool hasActed = tookTime || Game.IsFinished || Game.WasSaved || Game.WasRestored || Game.WasRestarted || hasMoved;

            Assistant?.NoteCommand(command, reply, hasMoved);

            Map.RecordTurn(Game, beforeRoom, command, reply.Text);

            await Shadow.LinkBackAsync(Game, Map);

            Log($"COMMAND: {command}{(hasActed ? "" : " (no time passed)")}\n{reply}");

            if (Game.WasSaved)
            {
                Assistant?.SaveMemory(Game.SavePath!);
            }

            if (Game.WasRestored)
            {
                Assistant?.RestoreMemory(Game.SavePath!);
            }

            if (Game.WasRestarted)
            {
                Assistant?.Forget();
            }

            return (WithEnd(reply), hasActed);
        }

        /// <summary>Without an assistant, there's only the game's own text.</summary>
        private ZText WithEnd(ZText reply) =>
            Assistant != null && Game.IsFinished ? reply.Append("\n\n(The game has ended.)") : reply;

        private void Tell(string message)
        {
            if (message.Length > 0)
            {
                Notice?.Invoke(message);
            }
        }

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

        /// <summary>
        /// Drops what the assistant is working on, for a game that's being left: a call that waits for it fails. The assistant
        /// can't be used after this; <see cref="DisposeAsync"/> is still needed.
        /// </summary>
        public void Abandon() => Assistant?.Dispose();

        public async ValueTask DisposeAsync()
        {
            await Game.DisposeAsync();
            await Shadow.DisposeAsync();

            Assistant?.Dispose();

            if (log != null)
            {
                await log.DisposeAsync();
            }
        }
    }
}
