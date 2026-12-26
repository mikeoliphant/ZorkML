using System.Collections.Concurrent;
using System.Threading.Channels;

namespace ZorkML.UILayout
{
    public enum OutputKind
    {
        /// <summary>Text from the game.</summary>
        Game,

        /// <summary>A command sent to the game, as the agent reports it.</summary>
        Command,

        /// <summary>The model's reply to the player.</summary>
        Reply,

        /// <summary>A note from the app itself, such as where the transcript is.</summary>
        Info,

        Error,
    }

    /// <summary>Output to show. Only the game's own text has styles; the rest is plain.</summary>
    public readonly record struct OutputEntry(OutputKind Kind, ZText Text);

    /// <summary>
    /// Plays a game on a task of its own, so that the UI thread never waits on the game or the model. Player lines go
    /// in with <see cref="Submit"/>; output comes back through <see cref="TryTakeOutput"/>, which the UI polls each
    /// frame.
    /// </summary>
    public class GameRunner
    {
        private readonly ConcurrentQueue<OutputEntry> output = new();
        private readonly Channel<string> input = Channel.CreateUnbounded<string>();

        private Task? task;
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

        /// <summary>Starts playing, through the LLM or (<paramref name="direct"/>) straight to the game.</summary>
        /// <param name="modelName">The Ollama model to use; null for the default.</param>
        /// <param name="cheat">Start with the whole map filled in, for testing it (see <see cref="StoryMap"/>).</param>
        public void Start(string storyPath, bool direct, string? modelName = null, bool cheat = false)
        {
            fillMap = cheat;
            this.storyPath = storyPath;

            task = Task.Run(() => direct ? PlayDirectAsync(storyPath) : PlayWithLlmAsync(storyPath, modelName));
        }

        /// <summary>Shows an error instead of starting a game.</summary>
        public void Fail(string message)
        {
            Post(OutputKind.Error, message);

            isFinished = true;
            isBusy = false;
        }

        /// <summary>Queues a line from the player. Lines are handled one at a time, in order.</summary>
        public void Submit(string line)
        {
            // busy straight away (not only once the game task picks the line up), so that a key typed in the
            // meantime isn't sent as a second one
            isBusy = true;
            wantsKey = false;

            input.Writer.TryWrite(line);
        }

        public bool TryTakeOutput(out OutputEntry entry) => output.TryDequeue(out entry);

        /// <summary>
        /// Stops taking input and waits (up to the timeout) for the game to wind down, so that Ollama is stopped if
        /// this started it. A request the model is still working on is abandoned when the timeout runs out.
        /// </summary>
        public void Stop(TimeSpan timeout)
        {
            input.Writer.TryComplete();

            try
            {
                task?.Wait(timeout);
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
                await using ZGame game = new(storyPath);

                ZText introText = await game.StartAsync();

                Post(OutputKind.Game, introText);

                // the opening text normally describes the starting room, as a look would
                GameMap directMap = new() { FilePath = GameMap.FilePathFor(game) };

                directMap.Record(null, "look", game.Location, introText.Text);

                // no command echo: the line goes to the game as the player typed it, and the screen shows that
                await foreach (string line in ReadLinesAsync(game, directMap))
                {
                    bool isKey = game.InputMode == ZInputMode.Key;
                    ZLocation? before = game.Location;

                    ZText reply = await game.SendAsync(line);

                    // a key isn't a way between rooms, even when a scene moves the player
                    if (!isKey)
                    {
                        directMap.RecordTurn(game, before, line, reply.Text);
                    }

                    Post(OutputKind.Game, reply);
                }
            }
            catch (Exception ex)
            {
                Post(OutputKind.Error, ex.Message);
            }
            finally
            {
                Finish();
            }
        }

        private async Task PlayWithLlmAsync(string storyPath, string? modelName)
        {
            try
            {
                await using GameSession session = await GameSession.StartAsync(storyPath, modelName);

                session.Agent.FileProblem += message => Post(OutputKind.Info, $"({message})");
                session.Agent.Notice += message => Post(OutputKind.Info, $"\n({message})");

                // the player's own line is already on screen; only a suggestion they accepted is shown
                session.Agent.CommandExecuted += (command, reply, asTyped) =>
                {
                    if (!asTyped)
                    {
                        Post(OutputKind.Command, $"> {command}");
                    }

                    Post(OutputKind.Game, reply);
                };

                Post(OutputKind.Game, session.IntroText);
                Post(OutputKind.Info, $"\nPlaying with {session.ModelName}. Start a line with ! to send it straight " +
                                      $"to the game.\nTranscript: {session.LogPath}");

                await foreach (string line in ReadLinesAsync(session.Game, session.Agent.Map))
                {
                    // a key press is for the game alone: there's nothing for the model to interpret
                    if (session.Game.InputMode == ZInputMode.Key)
                    {
                        ZText keyReply = await session.Agent.SendKeyAsync(line);

                        // a key often just moves on to the next wait, printing nothing
                        if (keyReply.Text.Trim().Length > 0)
                        {
                            Post(OutputKind.Game, keyReply);
                        }

                        continue;
                    }

                    string reply = await session.RespondAsync(line);

                    if (!string.IsNullOrWhiteSpace(reply))
                    {
                        Post(OutputKind.Reply, reply);
                    }
                }
            }
            catch (Exception ex)
            {
                Post(OutputKind.Error, ex.Message);
            }
            finally
            {
                Finish();
            }
        }

        /// <summary>
        /// The player's lines, one at a time, until the game ends or input stops. Busy is cleared while waiting for
        /// a line, and the status is updated before each wait.
        /// </summary>
        private async IAsyncEnumerable<string> ReadLinesAsync(ZGame game, GameMap playedMap)
        {
            gameMap = playedMap;
            playedMap.FileProblem += message => Post(OutputKind.Info, $"({message})");

            if (fillMap)
            {
                // a file of its own, so that the whole map never ends up in a game played for real
                playedMap.FilePath = Path.ChangeExtension(game.SavePath, ".cheat.map.json");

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
                isBusy = false;

                if (!await input.Reader.WaitToReadAsync())
                {
                    yield break;
                }

                if (!input.Reader.TryRead(out string? line))
                {
                    continue;
                }

                isBusy = true;

                yield return line;
            }

            status = game.Status;
            location = game.Location;
            UpdateMap();
            wantsKey = false;
            upperWindow = game.UpperWindow;
        }

        private void Finish()
        {
            isFinished = true;
            isBusy = false;

            Post(OutputKind.Info, "(The game has ended.)");
        }

        private void Post(OutputKind kind, ZText text) => output.Enqueue(new OutputEntry(kind, text));

        private void Post(OutputKind kind, string text) => Post(kind, ZText.Plain(text));
    }
}
