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

        /// <summary>True while starting up, or while a line is being handled.</summary>
        public bool IsBusy => isBusy;

        /// <summary>True once the game has ended, or failed.</summary>
        public bool IsFinished => isFinished;

        /// <summary>The game's status line as of the last line handled (null for V4+ games).</summary>
        public ZStatusLine? Status => status;

        /// <summary>Starts playing, through the LLM or (<paramref name="direct"/>) straight to the game.</summary>
        public void Start(string storyPath, bool direct)
        {
            task = Task.Run(() => direct ? PlayDirectAsync(storyPath) : PlayWithLlmAsync(storyPath));
        }

        /// <summary>Shows an error instead of starting a game.</summary>
        public void Fail(string message)
        {
            Post(OutputKind.Error, message);

            isFinished = true;
            isBusy = false;
        }

        /// <summary>Queues a line from the player. Lines are handled one at a time, in order.</summary>
        public void Submit(string line) => input.Writer.TryWrite(line);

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

                Post(OutputKind.Game, await game.StartAsync());

                // no command echo: the line goes to the game as the player typed it, and the screen shows that
                await foreach (string line in ReadLinesAsync(game))
                {
                    Post(OutputKind.Game, await game.SendAsync(line));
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

        private async Task PlayWithLlmAsync(string storyPath)
        {
            try
            {
                await using GameSession session = await GameSession.StartAsync(storyPath);

                session.Agent.CommandExecuted += (command, reply) =>
                {
                    Post(OutputKind.Command, $"> {command}");
                    Post(OutputKind.Game, reply);
                };

                Post(OutputKind.Game, session.IntroText);
                Post(OutputKind.Info, $"\nPlaying with {session.ModelName}. Start a line with ! to send it straight " +
                                      $"to the game.\nTranscript: {session.LogPath}");

                await foreach (string line in ReadLinesAsync(session.Game))
                {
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
        private async IAsyncEnumerable<string> ReadLinesAsync(ZGame game)
        {
            while (!game.IsFinished)
            {
                status = game.Status;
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
