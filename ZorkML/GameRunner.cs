using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Threading.Channels;
using ZorkML.Narration;
using ZorkML.Recognition;

namespace ZorkML
{
    public enum OutputKind
    {
        /// <summary>Text from the game.</summary>
        Game,

        /// <summary>What the player said, as it was understood. (A typed line is on screen already.)</summary>
        Player,

        /// <summary>A command sent to the game, as the agent reports it.</summary>
        Command,

        /// <summary>The model's reply to the player.</summary>
        Reply,

        /// <summary>A note from the app itself, such as where the transcript is.</summary>
        Info,

        /// <summary>What the app makes of the player's lines, in dev mode. Only ever shown: it's no part of the game's text, and
        /// isn't kept with it.</summary>
        Developer,

        Error,
    }

    /// <summary>Output to show. Only the game's own text has styles; the rest is plain.</summary>
    /// <param name="Speech">What to read aloud for it, if anything.</param>
    public readonly record struct OutputEntry(OutputKind Kind, ZText Text, string Speech = "");

    /// <summary>Asks the player for a file to save to or to restore from, while the game waits.</summary>
    /// <param name="Answer">Takes the file's path, or null for none.</param>
    public record SaveQuestion(SaveRequest Request, Action<string?> Answer);

    /// <summary>
    /// Plays a game on a task of its own, so that the UI thread never waits on the game or the model. Player lines go
    /// in with <see cref="Submit"/>; output comes back through <see cref="TryTakeOutput"/>, which the UI polls each
    /// frame.
    /// <para>
    /// The player's place is kept after each line, with the text, and the game goes on from there when it's started again
    /// (<see cref="KeptPlace"/>).
    /// </para>
    /// </summary>
    /// <remarks>
    /// What the player says goes the same way as what they type (<see cref="SubmitSpeech"/>), once it's clear what line it
    /// makes.
    /// </remarks>
    public class GameRunner
    {
        private readonly ConcurrentQueue<OutputEntry> output = new();

        // Everything so far. Locked, with the output, so that nothing is in both or in none of them.
        private readonly List<OutputEntry> texts = [];
        private readonly Lock textsLock = new();
        private IReadOnlyList<OutputEntry>? earlierTexts;

        private readonly Channel<PlayerInput> input = Channel.CreateUnbounded<PlayerInput>();

        // where the game is waiting for a file, if it is
        private readonly ConcurrentQueue<SaveQuestion> saveQuestions = new();
        private volatile TaskCompletionSource<string?>? saveAnswer;

        private Task task = Task.CompletedTask;
        private volatile GameSession? session;
        private volatile bool isLeft;
        private volatile bool isBusy = true;
        private volatile bool isFinished;
        private volatile ZStatusLine? status;
        private volatile ZLocation? location;
        private volatile bool wantsKey;
        private volatile string[] upperWindow = [];
        private volatile MapSnapshot map = MapSnapshot.Empty;

        // what the snapshot is taken from, by the game's task and by the UI thread when the player changes the map
        private readonly Lock mapLock = new();
        private volatile GameMap? gameMap;
        private bool fillMap;
        private string storyPath = "";

        // For speech, all used by the game's task only. The interpreter is there once it's needed; until then, what the game
        // prints is kept for it.
        private readonly SpeechText speechText = new();
        private readonly List<string> printed = [];
        private LineInterpreter? interpreter;
        private volatile RecognizerHints hints = RecognizerHints.None;
        private string lastSaid = "";

        // What a developer is told about a spoken line, until it's known what's sent for it, and the line itself. Null if it wasn't
        // spoken.
        private (string Note, string Line)? spoken;

        /// <summary>Something for the game's task to handle.</summary>
        /// <param name="Understood">For something that was said: called if it was a line for the game.</param>
        /// <param name="IsOverVoice">For something that was said: whether that was while the app was reading.</param>
        /// <param name="Rejected">For something that was said: called if nothing comes of it.</param>
        /// <param name="Details">For something that was said: how it was recognized, to show to a developer.</param>
        /// <param name="IsUsualWord">Not a line: from now on, there can be speech.</param>
        /// <param name="UsesCurrentWords">With <paramref name="IsUsualWord"/>, as in <see cref="EnableSpeech"/>.</param>
        private record PlayerInput(string Text, Action? Understood = null, bool IsOverVoice = false, Action? Rejected = null,
            string Details = "", Func<string, bool>? IsUsualWord = null, bool UsesCurrentWords = false);

        /// <summary>Whether the output says what's made of the player's lines: what was heard, corrected, and sent in other words. Can be
        /// changed at any time.</summary>
        public bool IsDevMode { get; set; }

        /// <summary>What the speech recognizer should know of the game now.</summary>
        public RecognizerHints Hints => hints;

        /// <summary>True while starting up, or while a line is being handled.</summary>
        public bool IsBusy => isBusy;

        /// <summary>True once the game has ended, or failed.</summary>
        public bool IsFinished => isFinished;

        /// <summary>The game's status line as of the last line handled (null for V4+ games).</summary>
        public ZStatusLine? Status => status;

        /// <summary>The player's room as of the last line handled, for games of any version (null if not known).</summary>
        public ZLocation? Location => location;

        /// <summary>
        /// True while the game waits for a single key press ("press any key") rather than a line. What's submitted
        /// then is sent as the key: one character (Space included), or empty for Enter.
        /// </summary>
        public bool WantsKey => wantsKey;

        /// <summary>The game's upper window as of the last line handled (see <see cref="ZGame.UpperWindow"/>).</summary>
        public string[] UpperWindow => upperWindow;

        /// <summary>The map learned from play, as of the last line handled.</summary>
        public MapSnapshot Map => map;

        /// <summary>Moves a room on the map, and pins it there (see <see cref="GameMap.MoveRoom"/>).</summary>
        public void MoveRoom(ushort room, int dx, int dy)
        {
            gameMap?.MoveRoom(room, dx, dy);

            UpdateMap();
        }

        /// <summary>Un-pins a room on the map (see <see cref="GameMap.UnpinRoom"/>).</summary>
        public void UnpinRoom(ushort room)
        {
            gameMap?.UnpinRoom(room);

            UpdateMap();
        }

        // locked, so that the latest snapshot taken is the one that stays
        private void UpdateMap()
        {
            lock (mapLock)
            {
                map = gameMap?.Snapshot(location) ?? MapSnapshot.Empty;
            }
        }

        /// <summary>Starts playing, through the LLM or straight to the game.</summary>
        /// <param name="server">Runs the model, for this game and the next ones; null to play without it.</param>
        /// <param name="cheat">Start with the whole map filled in, for testing it (see <see cref="StoryMap"/>).</param>
        /// <param name="previous">The game played before, which is left first.</param>
        public void Start(string storyPath, LlamaServer? server, bool cheat = false, GameRunner? previous = null)
        {
            fillMap = cheat;
            this.storyPath = storyPath;

            // not until the other has wound down: it can be the same game, with the same files
            Task leaving = previous?.Leave() ?? Task.CompletedTask;

            task = Task.Run(async () =>
            {
                await leaving;

                // left itself while it waited
                if (isLeft)
                {
                    return;
                }

                await (server == null ? PlayDirectAsync(storyPath) : PlayWithLlmAsync(storyPath, server));
            });
        }

        /// <summary>
        /// Ends the game without waiting for the model, whose work is dropped. The task completes once everything is closed.
        /// </summary>
        private Task Leave()
        {
            isLeft = true;

            input.Writer.TryComplete();

            // the game may be waiting for a file
            saveAnswer?.TrySetResult(null);

            session?.Abandon();

            return task;
        }

        /// <summary>
        /// Queues a line from the player, or a key. Lines are handled one at a time, in order, and are then part of the output.
        /// </summary>
        public void Submit(string line)
        {
            // busy straight away (not only once the game task picks the line up), so that a key typed in the
            // meantime isn't sent as a second one
            isBusy = true;
            wantsKey = false;

            input.Writer.TryWrite(new PlayerInput(line));
        }

        /// <summary>Gets ready for <see cref="SubmitSpeech"/>, which needs it.</summary>
        /// <param name="isUsualWord">Whether the recognizer knows a word well, and is likely to get it right.</param>
        /// <param name="usesCurrentWords">Whether the recognizer uses the words for what's in the room and carried.</param>
        public void EnableSpeech(Func<string, bool> isUsualWord, bool usesCurrentWords) =>
            input.Writer.TryWrite(new PlayerInput("", IsUsualWord: isUsualWord, UsesCurrentWords: usesCurrentWords));

        /// <summary>
        /// Queues something the player said. It may turn out to be no line for the game: only then is the game busy.
        /// </summary>
        /// <param name="isOverVoice">Whether it was said while the app was reading. Then nothing is said about a noise.</param>
        /// <param name="understood">Called on another thread, if it's a line.</param>
        /// <param name="rejected">Called on another thread, if nothing comes of it.</param>
        /// <param name="details">How it was recognized, to show to a developer.</param>
        public void SubmitSpeech(string heard, bool isOverVoice, Action understood, Action? rejected = null, string details = "") =>
            input.Writer.TryWrite(new PlayerInput(heard, understood, isOverVoice, rejected, details));

        public bool TryTakeOutput(out OutputEntry entry) => output.TryDequeue(out entry);

        /// <summary>
        /// All of the text from before, which the player has seen already, when the game goes on from where they left it. To be taken
        /// before the output.
        /// </summary>
        public bool TryTakeEarlier([NotNullWhen(true)] out IReadOnlyList<OutputEntry>? entries)
        {
            lock (textsLock)
            {
                entries = earlierTexts;
                earlierTexts = null;
            }

            return entries != null;
        }

        /// <summary>A question about a save, if there's one. The game waits until it's answered.</summary>
        public bool TryTakeSaveQuestion([NotNullWhen(true)] out SaveQuestion? question) => saveQuestions.TryDequeue(out question);

        /// <summary>Has the UI ask the player for a file. Called by the game.</summary>
        private async Task<string?> AskForFileAsync(SaveRequest request)
        {
            TaskCompletionSource<string?> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

            saveAnswer = answer;

            // nobody is there to answer any more
            if (isLeft)
            {
                return null;
            }

            saveQuestions.Enqueue(new SaveQuestion(request, path => answer.TrySetResult(path)));

            return await answer.Task;
        }

        /// <summary>
        /// Stops taking input and waits (up to the timeout) for the game to wind down. A request the model is still working on is abandoned when the timeout runs out.
        /// </summary>
        public void Stop(TimeSpan timeout)
        {
            isLeft = true;

            input.Writer.TryComplete();

            saveAnswer?.TrySetResult(null);

            try
            {
                task.Wait(timeout);
            }
            catch (AggregateException)
            {
                // already reported as output
            }
        }

        private async Task PlayDirectAsync(string storyPath)
        {
            try
            {
                await using KeptPlace? place = OpenPlace();

                GameMap directMap = new() { IsSavedWithGame = true };

                await using ZGame game = await ContinueAsync(place, directMap) ?? await StartAsync(directMap);
                await using DirectLines lines = new(game, directMap, storyPath);

                await foreach (string line in ReadLinesAsync(game, directMap, place))
                {
                    if (await lines.FindPlaceAsync(line) is string destination)
                    {
                        PostWhatIsSent(line, new Shortcuts.Result(line), isKey: false);

                        string problem = await lines.WalkAsync(destination, WalkStepAsync);

                        if (problem.Length > 0)
                        {
                            Post(OutputKind.Info, $"({problem})", problem);
                        }

                        continue;
                    }

                    Shortcuts.Result fitted = await lines.FitAsync(line);

                    PostWhatIsSent(line, fitted, game.InputMode == ZInputMode.Key);

                    if (fitted.Command is not string command)
                    {
                        Post(OutputKind.Info, $"({fitted.Message})", fitted.Message);

                        continue;
                    }

                    // the player's own line is there already
                    if (fitted.IsOther)
                    {
                        Post(OutputKind.Command, $"> {command}");
                    }

                    await SendAsync(command);
                }

                async Task WalkStepAsync(string command)
                {
                    Post(OutputKind.Command, $"> {command}");

                    await SendAsync(command);
                }

                async Task SendAsync(string command)
                {
                    bool isKey = game.InputMode == ZInputMode.Key;
                    ZLocation? before = game.Location;

                    ZText reply = await game.SendAsync(command);

                    await lines.LocateAsync();

                    if (isKey)
                    {
                        directMap.RecordKey(game, before, reply.Text);
                    }
                    else
                    {
                        directMap.RecordTurn(game, before, command, reply.Text);
                    }

                    PostGame(game, reply);
                }
            }
            catch (Exception ex)
            {
                Post(OutputKind.Error, ex.Message);
            }
            finally
            {
                await FinishAsync();
            }
        }

        /// <summary>Tells a developer about a line that was spoken, or that's sent in other words.</summary>
        private void PostWhatIsSent(string line, Shortcuts.Result fitted, bool isKey)
        {
            (string Note, string Line)? said = spoken;

            spoken = null;

            bool isOther = !isKey && fitted.Command != null && fitted.Command != (said?.Line ?? line);

            if (said != null)
            {
                PostForDeveloper(isOther ? $"{said.Value.Note}, sent as \"{fitted.Command}\"" : said.Value.Note);
            }
            else if (isOther)
            {
                PostForDeveloper($"\"{line}\" → sent as \"{fitted.Command}\"");
            }
        }

        private async Task<ZGame> StartAsync(GameMap newMap)
        {
            ZGame game = new(storyPath);

            try
            {
                ZText introText = await game.StartAsync();

                PostGame(game, introText);

                await using (ShadowGame shadow = new(storyPath))
                {
                    await shadow.LocateAsync(game);
                }

                // the opening text normally describes the starting room, as a look would
                newMap.Record(null, "look", game.Location, introText.Text);

                return game;
            }
            catch
            {
                await game.DisposeAsync();

                throw;
            }
        }

        /// <summary>Where the player's place is kept. Null if it isn't: a map that's filled in never ends up in a game played for real.</summary>
        private KeptPlace? OpenPlace() => fillMap ? null : new KeptPlace(storyPath);

        /// <summary>Starts the game where the player left it. Null if there's no such place, or if that fails.</summary>
        private async Task<ZGame?> ContinueAsync(KeptPlace? place, GameMap newMap)
        {
            KeptGame? kept = place == null ? null : await place.ContinueAsync(newMap);

            ShowEarlier(place, kept?.Texts);

            return kept?.Game;
        }

        /// <summary>Has the screen show the text from before, or a note if the player's place is there but couldn't be read.</summary>
        private void ShowEarlier(KeptPlace? place, IReadOnlyList<KeptText>? kept)
        {
            if (kept == null)
            {
                if (place is { Exists: true })
                {
                    Post(OutputKind.Info, "(The place where you left the game couldn't be read. It starts from the beginning.)");
                }

                return;
            }

            // the player has seen its words
            printed.AddRange(kept.Where(text => text.Kind == nameof(OutputKind.Game)).Select(text => text.ToZText().Text));

            lock (textsLock)
            {
                texts.AddRange(kept.Select(text => new OutputEntry(Enum.Parse<OutputKind>(text.Kind), text.ToZText())));

                earlierTexts = [.. texts];
            }
        }

        /// <summary>Keeps the player's place, if it can be done at this point of the game.</summary>
        private async Task KeepAsync(KeptPlace place, ZGame game, GameMap playedMap)
        {
            KeptText[] kept;

            lock (textsLock)
            {
                // not the notes, which are only about this time
                kept = [.. texts.Where(entry => entry.Kind != OutputKind.Info).Select(entry => KeptText.From(entry.Kind.ToString(), entry.Text))];
            }

            try
            {
                await place.KeepAsync(game, playedMap, kept, session?.Agent.KeepHistory());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Post(OutputKind.Info, $"(Your place in the game couldn't be kept: {ex.Message})");
            }
        }

        private async Task PlayWithLlmAsync(string storyPath, LlamaServer server)
        {
            try
            {
                await using KeptPlace? place = OpenPlace();
                await using GameSession session = await GameSession.StartAsync(storyPath, server, place: place);

                this.session = session;

                session.Agent.FileProblem += message => Post(OutputKind.Info, $"({message})");
                session.Agent.Notice += message => Post(OutputKind.Info, $"\n({message})", speechText.Format(message));

                // the player's own line is shown already; only a suggestion they accepted is new
                session.Agent.CommandExecuted += (command, reply, asTyped) =>
                {
                    if (!asTyped)
                    {
                        Post(OutputKind.Command, $"> {command}");
                    }

                    PostGame(session.Game, reply);
                };

                ShowEarlier(place, session.EarlierTexts);

                if (session.EarlierTexts == null)
                {
                    PostGame(session.Game, session.IntroText);
                }

                string model = session.ModelName is string name
                    ? $"Playing with {name}. Start a line with ! to send it straight to the game."
                    : "There's no language model to answer questions, so everything goes straight to the game. You can download one in the settings.";

                Post(OutputKind.Info, $"\n{model}\nTranscript: {session.LogPath}");

                PostReply(session, session.Agent.OfferRecap());

                await foreach (string line in ReadLinesAsync(session.Game, session.Agent.Map, place))
                {
                    // a key press is for the game alone: there's nothing for the model to interpret
                    if (session.Game.InputMode == ZInputMode.Key)
                    {
                        ZText keyReply = await session.Agent.SendKeyAsync(line);

                        // a key often just moves on to the next wait, printing nothing
                        if (keyReply.Text.Trim().Length > 0)
                        {
                            PostGame(session.Game, keyReply);
                        }

                        continue;
                    }

                    PostReply(session, await session.RespondAsync(line));
                }
            }
            catch (Exception ex)
            {
                Post(OutputKind.Error, ex.Message);
            }
            finally
            {
                await FinishAsync();
            }
        }

        /// <summary>
        /// The player's lines, one at a time, until the game ends or input stops. Busy is cleared while waiting for
        /// a line, and the status is updated before each wait.
        /// </summary>
        /// <param name="place">Where to keep the player's place after each line. Null for nowhere.</param>
        private async IAsyncEnumerable<string> ReadLinesAsync(ZGame game, GameMap playedMap, KeptPlace? place)
        {
            bool isPlaceNew = false;

            gameMap = playedMap;
            game.AskForFile = AskForFileAsync;
            playedMap.FileProblem += message => Post(OutputKind.Info, $"({message})");

            if (fillMap)
            {
                // so that the whole map never ends up in a game played for real
                playedMap.IsSavedWithGame = false;

                Post(OutputKind.Info, await StoryMap.FillAsync(playedMap, game, storyPath)
                    ? "\n(Cheating: the whole map is filled in.)"
                    : "\n(The map can't be read from this game: only from Infocom's version 3 ones.)");
            }

            while (!game.IsFinished)
            {
                status = game.Status;
                location = game.Location;
                UpdateMap();
                wantsKey = game.InputMode == ZInputMode.Key;
                upperWindow = game.UpperWindow;
                UpdateSpeechWords(game);
                isBusy = false;

                // the player can go on meanwhile
                if (place != null && isPlaceNew)
                {
                    isPlaceNew = false;

                    await KeepAsync(place, game, playedMap);
                }

                if (interpreter != null)
                {
                    hints = await interpreter.GetHintsAsync();
                }

                if (!await input.Reader.WaitToReadAsync())
                {
                    yield break;
                }

                if (!input.Reader.TryRead(out PlayerInput? next))
                {
                    continue;
                }

                if (next.IsUsualWord != null)
                {
                    interpreter ??= new LineInterpreter(game, playedMap, storyPath, next.IsUsualWord, next.UsesCurrentWords);

                    continue;
                }

                string? line = next.Understood == null ? next.Text : await UnderstandAsync(game, next);

                if (line == null)
                {
                    continue;
                }

                isBusy = true;
                lastSaid = "";

                // what was said is there already
                if (next.Understood == null && game.InputMode != ZInputMode.Key)
                {
                    Post(OutputKind.Player, line);
                }

                yield return line;

                isPlaceNew = true;
            }

            place?.Forget();

            status = game.Status;
            location = game.Location;
            UpdateMap();
            wantsKey = false;
            upperWindow = game.UpperWindow;
        }

        /// <summary>Gives the interpreter the words that the game has used since the last time.</summary>
        private void UpdateSpeechWords(ZGame game)
        {
            if (interpreter == null)
            {
                return;
            }

            // the names from before, which the player still knows
            if (game.WasRestored && session != null)
            {
                foreach (string earlier in session.Agent.HistoryTexts)
                {
                    interpreter.Add(earlier);
                }
            }

            foreach (string text in printed)
            {
                interpreter.Add(text);
            }

            printed.Clear();
        }

        /// <summary>The line to handle for something the player said, or null if there's none.</summary>
        private async Task<string?> UnderstandAsync(ZGame game, PlayerInput said)
        {
            if (interpreter == null)
            {
                return null;
            }

            SpokenLine line = await interpreter.InterpretAsync(said.Text, session?.Agent.IsOfferOpen == true);

            // also what was rejected: it's the only way to find out later what goes wrong
            session?.Agent.Log($"HEARD: {said.Text} ({line.Kind}{(said.IsOverVoice ? ", over the voice" : "")})");

            string details = said.Details.Length > 0 ? $" {said.Details}" : "";
            string note = $"heard \"{said.Text}\"{details}{(said.IsOverVoice ? ", over the voice" : "")} → ";
            string reason = line.Note.Length > 0 ? $" ({line.Note})" : "";

            if (line.Kind == SpokenKind.Rejected)
            {
                PostForDeveloper($"{note}dropped{reason}");

                said.Rejected?.Invoke();

                if (line.Text.Length > 0 && !said.IsOverVoice)
                {
                    Post(OutputKind.Info, $"(I didn't catch that: \"{line.Text}\")", "I didn't catch that.");
                }

                return null;
            }

            said.Understood?.Invoke();

            switch (line.Kind)
            {
                case SpokenKind.Stop:
                    PostForDeveloper($"{note}stops the voice");

                    return null;

                case SpokenKind.Repeat:
                    Post(OutputKind.Player, line.Text, lastSaid);

                    return null;
            }

            // whatever was said: most games want Space
            if (game.InputMode == ZInputMode.Key)
            {
                PostForDeveloper($"{note}a key");

                return " ";
            }

            Post(OutputKind.Player, line.Text);

            note += $"{line.Kind.ToString().ToLowerInvariant()} \"{line.Text}\"{reason}";

            if (session != null)
            {
                PostForDeveloper(note);
            }
            else
            {
                spoken = (note, line.Text);
            }

            // for half a command, the game's own question is all that's wanted, and not the model's idea of the rest
            return line.Kind == SpokenKind.Incomplete && session != null ? "!" + line.Text : GameSaves.WithoutAsking(line.Text);
        }

        private async Task FinishAsync()
        {
            if (interpreter != null)
            {
                await interpreter.DisposeAsync();
            }

            isFinished = true;
            isBusy = false;

            Post(OutputKind.Info, "(The game has ended.)");
        }

        /// <summary>Posts something the game printed. For each command: a line can have some for several rooms.</summary>
        private void PostGame(ZGame game, ZText text)
        {
            if (game.Location is ZLocation room)
            {
                speechText.AddHeading(room.Name);
            }

            printed.Add(text.Text);

            PostSpoken(OutputKind.Game, text);
        }

        /// <summary>Posts what the model has to say, if it's anything.</summary>
        private void PostReply(GameSession session, string reply)
        {
            if (!string.IsNullOrWhiteSpace(reply))
            {
                PostSpoken(OutputKind.Reply, ZText.Plain(reply), session.Agent.IsOfferOpen ? GameAgent.OfferHint : "");
            }
        }

        /// <summary>Posts something that's also read aloud, and can be repeated.</summary>
        /// <param name="hint">Only shown, after the text.</param>
        private void PostSpoken(OutputKind kind, ZText text, string hint = "")
        {
            string speech = speechText.Format(text.Text);

            lastSaid = $"{lastSaid}\n{speech}".Trim();

            Post(kind, text.Append(hint), speech);
        }

        /// <summary>Posts something for whoever wants to know how it works. It's not read aloud.</summary>
        private void PostForDeveloper(string text)
        {
            if (IsDevMode)
            {
                output.Enqueue(new OutputEntry(OutputKind.Developer, ZText.Plain($"[{text}]")));
            }
        }

        private void Post(OutputKind kind, ZText text, string speech = "")
        {
            OutputEntry entry = new(kind, text, speech);

            lock (textsLock)
            {
                output.Enqueue(entry);
                texts.Add(entry);
            }
        }

        private void Post(OutputKind kind, string text, string speech = "") => Post(kind, ZText.Plain(text), speech);
    }
}
