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

        private const int MaxUndo = 20;

        private static readonly TimeSpan SpeakingCheckTime = TimeSpan.FromMilliseconds(50);

        private readonly Shortcuts shortcuts;
        private readonly TypoCorrector typos;
        private readonly StreamWriter? log;

        // what "undo" goes back to, the latest last
        private readonly List<UndoPoint> undoPoints = [];

        // The line being handled: what it was like before, or null if there's no going back to that, the commands that were sent for it,
        // and whether one of them did something.
        private UndoPoint? turnStart;
        private readonly List<string> turnCommands = [];
        private bool hasTurnActed;

        // the last command sent to the game, for "again" and "oops"
        private string? lastCommand;

        // what the game last listed as carried, for the map
        private string? inventory;

        // a command that the game didn't act on, for the assistant to help with, and what stops that. The player's typing can end it
        // from another thread.
        private volatile FailedCommand? failedCommand;
        private volatile CancellationTokenSource? helpStop;

        private record FailedCommand(string Line, ZText Reply);

        /// <summary>What everything was like before a line from the player.</summary>
        /// <param name="Line">What was done after that, to tell the player.</param>
        /// <param name="Memory">Null without an assistant.</param>
        /// <param name="IsOpen">The game only asked something then, such as whether to quit: it depends on the answer whether there's
        /// anything to undo.</param>
        private record UndoPoint(string Line, GamePlace Place, ZLocation? Room, SavedMap Map, byte[]? Memory, string? LastCommand,
            bool IsOpen = false);

        private GameSession(string storyPath, IGame game, GameMap map, Func<GameSession, IGameAssistant>? createAssistant, string? logFolder)
        {
            Game = game;
            Map = map;
            Shadow = game.CreateShadow();
            shortcuts = new Shortcuts(game.Dictionary);
            typos = new TypoCorrector(game.Dictionary);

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

        /// <summary>Raised with the new line when a typed one is corrected, before anything is sent. <see cref="CommandExecuted"/> has
        /// the command too.</summary>
        public event Action<string>? LineCorrected;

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

                    string[] printed = [.. kept.Texts.Where(text => text.Kind == nameof(OutputKind.Game)).Select(text => text.Text)];

                    foreach (string text in printed)
                    {
                        continued.typos.Add(text);
                    }

                    continued.Assistant?.Continue(kept.Memory, string.Join('\n', printed.TakeLast(MaxLastTexts)), kept.Age >= MinRecapAge);

                    return continued;
                }

                ZText introText = await game.StartAsync();

                GameSession session = new(storyPath, game, map, createAssistant, logFolder) { IntroText = introText };

                session.typos.Add(introText.Text);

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
        /// <param name="isSpoken">Whether it comes from a <see cref="LineInterpreter"/>, which has corrected it already.</param>
        public async Task<string> RespondAsync(string line, bool isSpoken = false)
        {
            line = line.Trim();

            if (line.Length == 0)
            {
                return "";
            }

            DropHelp();

            if (IsUndo(line))
            {
                Log($"PLAYER: {line}");

                Assistant?.DropOffer();
                LineRead?.Invoke(new Shortcuts.Result(line));

                Tell(await UndoAsync());

                return "";
            }

            return await TakeTurnAsync(line, () => TakeLineAsync(line, isSpoken));
        }

        /// <summary>Whether it's "undo", which is ours: Infocom's games have none, and others only for a few turns.</summary>
        private static bool IsUndo(string line) => line.TrimEnd('.', '!', ' ').Equals("undo", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Handles a line, and keeps what everything was like before, for "undo", if the line did anything. It counts as one, whatever
        /// is sent to the game for it.
        /// </summary>
        private async Task<string> TakeTurnAsync(string line, Func<Task<string>> handleAsync)
        {
            turnCommands.Clear();
            hasTurnActed = false;

            // not in the middle of something: the line before that is what the player wants to undo
            turnStart = await Shadow.IsAtCommandPromptAsync(Game)
                ? new UndoPoint(line, Game.KeepPlace(), Game.Location, Map.ToSaved(Game.StoryId), Assistant?.KeepMemory(), lastCommand)
                : null;

            string reply = await handleAsync();

            if (turnStart == null)
            {
                await CloseUndoPointAsync();
            }
            else if (await CanUndoTurnAsync())
            {
                // for "g" or a suggestion, what it stood for
                string done = turnCommands.Count == 1 ? turnCommands[0] : line;

                undoPoints.Add(turnStart with { Line = done, IsOpen = !hasTurnActed });

                if (undoPoints.Count > MaxUndo)
                {
                    undoPoints.RemoveAt(0);
                }
            }

            turnStart = null;

            return reply;
        }

        /// <summary>After an answer to the game: there's nothing to undo if it only means that all stays as it was.</summary>
        private async Task CloseUndoPointAsync()
        {
            if (undoPoints is not [.., { IsOpen: true } last])
            {
                return;
            }

            if (hasTurnActed)
            {
                undoPoints[^1] = last with { IsOpen = false };
            }
            else if (await Shadow.IsAtCommandPromptAsync(Game))
            {
                undoPoints.RemoveAt(undoPoints.Count - 1);
            }
        }

        /// <summary>Whether the line being handled did something that can be undone. Dying can take no time.</summary>
        private async Task<bool> CanUndoTurnAsync() => turnStart != null && turnCommands.Count > 0 &&
            (hasTurnActed || Game.IsFinished || !await Shadow.IsAtCommandPromptAsync(Game));

        /// <summary>Goes back to before the last line that did something. Returns what to tell the player.</summary>
        private async Task<string> UndoAsync()
        {
            if (undoPoints.Count == 0)
            {
                return "There's nothing to undo.";
            }

            UndoPoint point = undoPoints[^1];

            if (!await Game.GoBackAsync(point.Place))
            {
                return "That can't be undone.";
            }

            undoPoints.RemoveAt(undoPoints.Count - 1);

            lastCommand = point.LastCommand;

            Map.GoBack(point.Map);

            if (point.Memory != null)
            {
                Assistant?.GoBack(point.Memory);
            }

            string room = string.IsNullOrEmpty(point.Room?.Name) ? "" : $" {point.Room.Name}.";
            string message = $"Undid \"{point.Line}\".{room}";

            Log($"UNDO: {message}");

            return message;
        }

        private async Task<string> TakeLineAsync(string line, bool isSpoken)
        {
            if (line.StartsWith(AsTyped))
            {
                string command = line[1..].Trim();

                Assistant?.DropOffer();
                LineRead?.Invoke(new Shortcuts.Result(command));

                await SendAsync(command, isTyped: true);

                return Assistant?.OfferRecap() ?? "";
            }

            Log($"PLAYER: {line}");

            string reply = await HandleLineAsync(line, isSpoken);

            return reply.Length > 0 ? reply : Assistant?.OfferRecap() ?? "";
        }

        /// <summary>
        /// Has the assistant help with the last line, if the game didn't act on it, while the player can do something else already. To be
        /// called while waiting for that, and nothing else here meanwhile, but <see cref="DropHelp"/>.
        /// </summary>
        /// <param name="nextInput">Completes when the player does something. That ends the help. If nothing comes of what they did, such
        /// as a noise that isn't speech, this can be called again.</param>
        /// <param name="isPlayerSpeaking">Whether the player is saying something now: the help waits until it's known what.</param>
        /// <returns>What to tell the player. Empty if there's nothing, or if they were faster.</returns>
        public async Task<string> HelpAsync(Task nextInput, Func<bool>? isPlayerSpeaking = null)
        {
            CancellationTokenSource stop = new();

            // in this order: DropHelp can come in between
            helpStop = stop;

            if (nextInput.IsCompleted || Assistant is not { IsThere: true } helper || failedCommand is not FailedCommand failed)
            {
                return "";
            }

            Task<string?> helping = helper.HelpAsync(failed.Line, failed.Reply, stop.Token);

            await Task.WhenAny(helping, nextInput);

            while (!nextInput.IsCompleted && !stop.IsCancellationRequested && isPlayerSpeaking?.Invoke() == true)
            {
                await Task.WhenAny(nextInput, Task.Delay(SpeakingCheckTime));
            }

            if (nextInput.IsCompleted)
            {
                stop.Cancel();
            }

            string? help = await helping;

            if (stop.IsCancellationRequested)
            {
                if (help != null)
                {
                    helper.TakeBackHelp();
                }

                return "";
            }

            failedCommand = null;

            return help ?? "";
        }

        /// <summary>
        /// Forgets about helping with the last line: the player goes on by themselves. Can be called at any time, on any thread.
        /// </summary>
        public void DropHelp()
        {
            failedCommand = null;

            helpStop?.Cancel();
        }

        /// <summary>Walks to a room that the player chose on the map (<see cref="Walker"/>).</summary>
        public async Task GoToAsync(ZLocation room)
        {
            Log($"PLAYER: goto {room.Name} (chosen on the map)");

            DropHelp();
            Assistant?.DropOffer();

            if (!await Shadow.IsAtCommandPromptAsync(Game))
            {
                Tell("The game wants an answer first.");

                return;
            }

            await TakeTurnAsync($"goto {room.Name}", () => WalkAsync(walker => walker.WalkAsync(room, SendStepAsync)));
        }

        /// <summary>Has the player walk somewhere, and tells them if they didn't get there.</summary>
        /// <returns>Nothing: all has been told.</returns>
        private async Task<string> WalkAsync(Func<Walker, Task<string>> walkAsync)
        {
            string problem = await walkAsync(new Walker(Game, Map, Shadow));

            if (problem.Length > 0 && await CanUndoTurnAsync())
            {
                problem += " You can undo that.";
            }

            Tell(problem);

            return "";
        }

        private Task SendStepAsync(string command) => SendAsync(command, isTyped: false);

        /// <summary>
        /// Finds out who a line is for, and has them handle it. The order matters: the first that it fits gets it.
        /// </summary>
        private async Task<string> HandleLineAsync(string line, bool isSpoken)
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

            bool isCorrected = false;

            if (!isForGame)
            {
                if (!isSpoken && await CorrectTyposAsync(line) is string corrected)
                {
                    Log($"CORRECTED: {corrected}");
                    LineCorrected?.Invoke(corrected);

                    line = corrected;
                    isCorrected = true;
                }

                if (helper != null && AssistantRequest.IsSummary(line))
                {
                    return await helper.TellStoryAsync();
                }

                if (Walker.PlaceIn(line, Map) is string place)
                {
                    LineRead?.Invoke(new Shortcuts.Result(line));

                    return await WalkAsync(walker => walker.WalkAsync(place, SendStepAsync));
                }

                // without a room there's nothing to tell, so then it's for the game too
                if (ExitList.IsRequest(line))
                {
                    LineRead?.Invoke(new Shortcuts.Result(line));

                    if (Game.Location == null || await Shadow.ListsExitsAsync(Game))
                    {
                        await SendAsync(line, isTyped: !isCorrected);
                    }
                    else
                    {
                        Tell(await new ExitList(Game, Map, Shadow).DescribeAsync());
                    }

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

                        await SendAsync(command, isTyped: !shortcut.IsOther && !isCorrected);

                        return "";
                    }

                    line = shortcut.IsAnswer ? line : command;
                }

                line = shortcuts.UseKnownWords(line);
            }

            if (helper == null)
            {
                LineRead?.Invoke(new Shortcuts.Result(line));

                await SendAsync(line, isTyped: !isCorrected, isAnswer: isForGame);

                return "";
            }

            return await HandleWithHelpAsync(line, isForGame, isCorrected, helper);
        }

        /// <summary>
        /// Corrects the words in a typed line that the game doesn't know, if it makes sense to the game then, and didn't before.
        /// </summary>
        /// <returns>The new line, or null to leave it as it is.</returns>
        private async Task<string?> CorrectTyposAsync(string line)
        {
            // the usual commands are fine, whether the game knows them or not, but for the thing after "x"
            string? command = shortcuts.Find(line, lastCommand) is Shortcuts.Result shortcut
                ? (shortcut.HasThing ? shortcut.Command : null)
                : shortcuts.UseKnownWords(line);

            if (command == null || !typos.HasUnknown(command) || AssistantRequest.IsQuestion(line) || AssistantRequest.IsSummary(line) ||
                Walker.PlaceIn(line, Map) != null || ExitList.IsRequest(line))
            {
                return null;
            }

            // a game can take words that aren't in its dictionary, such as a name to call something by
            if (await Shadow.CheckAsync(Game, command) is not { Understood: false })
            {
                return null;
            }

            // what's here is what the player most likely means
            foreach (string look in SpokenLine.WhatIsHere)
            {
                typos.Add(await Shadow.AskAsync(Game, look) ?? "");
            }

            if (typos.Correct(command) is not string corrected)
            {
                return null;
            }

            // the game may not know these, but we do
            if (Walker.PlaceIn(corrected, Map) != null || shortcuts.Find(corrected, lastCommand) is { HasThing: false })
            {
                return corrected;
            }

            return await Shadow.CheckAsync(Game, corrected) is { Understood: true } ? corrected : null;
        }

        /// <summary>
        /// Handles a line that isn't one of the usual commands, with the assistant's help. Anything but a clear question goes to the
        /// game first. The assistant only gets it if the game didn't act on it. The player waits for an answer to a question, but not
        /// for help with a command (<see cref="HelpAsync"/>).
        /// </summary>
        /// <param name="isCorrected">Whether the line isn't as the player typed it any more.</param>
        private async Task<string> HandleWithHelpAsync(string line, bool isForGame, bool isCorrected, IGameAssistant helper)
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
                CommandExecuted?.Invoke(line, reply, !isCorrected);
            }

            if (isDone)
            {
                helper.Remember(line, reply);

                return "";
            }

            if (isQuestion)
            {
                return await helper.AnswerAsync(line);
            }

            failedCommand = new FailedCommand(line, reply);

            return "";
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

            DropHelp();

            ZText reply = await Game.SendAsync(key);

            typos.Add(reply.Text);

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

            if (before == null && await Shadow.CheckAsync(Game, command) is ParserCheck check)
            {
                isUnderstood = check.Understood;
            }

            // not at a question of the game's own, such as which ball to drop: then it's what it was before that
            inventory = await Shadow.AskAsync(Game, "inventory") ?? inventory;

            ZText reply = await Game.SendAsync(command);

            typos.Add(reply.Text);

            await Shadow.LocateAsync(Game);

            if (!isAnswer)
            {
                lastCommand = command;
            }

            ZStatusLine? after = Game.Status;
            bool hasMoved = Game.Location != beforeRoom;

            bool tookTime = (before == null || after == null) ? isUnderstood
                                                              : after.TurnsOrMinutes != before.TurnsOrMinutes;

            bool hasChanged = Game.IsFinished || Game.WasRestored || Game.WasRestarted || hasMoved;
            bool hasActed = tookTime || hasChanged || Game.WasSaved;

            turnCommands.Add(command);

            // without status values, saving seems to take time
            hasTurnActed |= hasChanged || (tookTime && !(Game.WasSaved && before == null));

            Assistant?.NoteCommand(command, reply, hasMoved);

            Map.RecordTurn(Game, beforeRoom, command, reply.Text, inventory);

            await Shadow.LinkBackAsync(Game, Map);

            Log($"COMMAND: {command}{(hasActed ? "" : " (no time passed)")}\n{reply}");

            if (Game.WasSaved)
            {
                Assistant?.SaveMemory(Game.SavePath!);
            }

            if (Game.WasRestored)
            {
                Assistant?.RestoreMemory(Game.SavePath!);

                // the names from before, which the player still knows
                foreach (string earlier in Assistant?.Texts ?? [])
                {
                    typos.Add(earlier);
                }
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
