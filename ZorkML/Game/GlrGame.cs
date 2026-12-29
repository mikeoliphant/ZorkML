using System.Text;
using GLR;

namespace ZorkML
{
    /// <summary>A Glulx game. Wraps GLR, which runs it.</summary>
    /// <remarks>
    /// Where the player is can be told for games that are made with Inform, as nearly all are. So far, there's no telling what words the game
    /// knows.
    /// </remarks>
    public class GlrGame : IGame
    {
        // undo still works after going on in a kept game, for a few commands
        private const int MaxKeptUndo = 5;

        // for a game that does something at every tick of a timer before it takes any input
        private const int MaxTicks = 10000;

        private readonly GlulxMachine machine;
        private readonly GlrFiles files;
        private readonly InformObjects? objects;
        private readonly RoomTracker rooms;

        private bool hasStarted;

        // for the command being handled: whether it saves or restores without asking for a file
        private bool isQuick;

        // the file that the player chose for that command, if it's to restore from
        private string? restorePath;

        /// <param name="storyPath">The story file (.ulx, or a Blorb containing one).</param>
        /// <exception cref="GlulxException">It can't be played.</exception>
        public GlrGame(string storyPath)
        {
            Saves = new GameSaves(storyPath);
            files = new GlrFiles(Saves.Folder);

            GlulxGame story = GlulxGame.Load(storyPath);

            machine = new GlulxMachine(story);
            machine.Glk.Files = files;

            objects = InformObjects.Find(machine);
            rooms = new RoomTracker(new GlrObjectTree(machine, objects));
        }

        /// <summary>A copy to try things out in, which never writes a file or asks the player for one.</summary>
        private GlrGame(GlrGame original)
        {
            Saves = original.Saves;
            files = new GlrFiles(Saves.Folder, canWrite: false);

            // this one has all of the compiled code already
            machine = new GlulxMachine(original.machine.Game);
            machine.Glk.Files = files;

            objects = original.objects;
            rooms = new RoomTracker(new GlrObjectTree(machine, objects));

            AskForFile = _ => Task.FromResult<string?>(null);
        }

        /// <summary>Not known: games print it, but don't tell.</summary>
        public ZStatusLine? Status => null;

        public ZLocation? Location => LocationOf(rooms.Room);

        public ZLocation? LocationBefore => LocationOf(rooms.RoomBefore);

        public bool? MovedByCommand => null;

        public ZInputMode InputMode { get; private set; } = ZInputMode.Line;

        public bool IsFinished => InputMode == ZInputMode.Finished;

        /// <summary>The lines of the game's text grids, where most have their status line.</summary>
        public string[] UpperWindow { get; private set; } = [];

        public IGameDictionary Dictionary { get; } = new UnknownDictionary();

        /// <summary>The checksum, after the release and serial number if the game was made with Inform.</summary>
        public string StoryId
        {
            get
            {
                const uint checksum = 32;
                const uint inform = 36;
                const uint release = 52;
                const uint serial = 54;

                string id = $"{machine.ReadWord(checksum):x8}";

                return ReadText(inform, 4) == "Info" ? $"{machine.ReadShort(release)}.{ReadText(serial, 6)}.{id}" : id;
            }
        }

        public GameSaves Saves { get; }

        public Func<SaveRequest, Task<string?>>? AskForFile { get; set; }

        public string? SavePath { get; private set; }

        public bool WasSaved { get; private set; }

        public bool WasRestored { get; private set; }

        public bool WasRestarted { get; private set; }

        public IShadowGame CreateShadow(bool canSave = false) => new GlrShadowGame();

        public async Task<ZText> StartAsync()
        {
            if (hasStarted)
            {
                throw new InvalidOperationException("The game has already been started.");
            }

            hasStarted = true;

            return await RunAsync();
        }

        public async Task<bool> ContinueAsync(string savePath)
        {
            if (SaveFile.ReadSection(savePath, SaveFile.StateSection) is not byte[] kept)
            {
                return false;
            }

            try
            {
                await Task.Run(() => machine.Restore(MachineState.FromBytes(machine.Game, kept)));
            }
            catch (GlulxException)
            {
                return false;
            }

            hasStarted = true;

            ShowState(machine.IsFinished);

            return !IsFinished;
        }

        /// <summary>
        /// Whether the last thing that the game printed is a question: one of its own, such as whether to quit, or its parser's, such as
        /// which door.
        /// </summary>
        internal bool HasAsked => TakeText(null).Text.TrimEnd().TrimEnd('>').TrimEnd().EndsWith('?');

        /// <summary>Makes a copy, for <see cref="SetTo"/>.</summary>
        internal GlrGame Copy() => new(this);

        /// <summary>What the game is like now, for any number of copies. The game must be waiting for input.</summary>
        internal MachineState Capture() => machine.Capture();

        /// <summary>Sets a copy to what the game was like.</summary>
        /// <param name="known">What is known about the rooms.</param>
        internal void SetTo(MachineState state, KeptRooms known)
        {
            machine.Restore(state);
            rooms.Restore(known);

            hasStarted = true;

            ShowState(machine.IsFinished);
        }

        /// <summary>The place in the game, for <see cref="ContinueAsync"/>. The game must be waiting for input.</summary>
        internal byte[] KeepState() => machine.Capture().ToBytes(MaxKeptUndo);

        public async Task<ZText> SendAsync(string command)
        {
            if (!hasStarted)
            {
                throw new InvalidOperationException("The game has not been started.");
            }

            if (IsFinished)
            {
                throw new InvalidOperationException("The game has ended.");
            }

            WasSaved = false;
            WasRestored = false;
            WasRestarted = false;
            files.StartTurn();
            restorePath = null;

            if (InputMode == ZInputMode.Key)
            {
                if (command.Length > 0)
                {
                    machine.Glk.SendKey(command.EnumerateRunes().First());
                }
                else
                {
                    machine.Glk.SendKey(GlkKey.Return);
                }

                return await RunAsync();
            }

            string? gameCommand = GameSaves.GameCommandFor(command);

            isQuick = gameCommand != null;
            command = gameCommand ?? command;

            machine.Glk.SendLine(command);

            return await RunAsync(command);
        }

        public KeptRooms KeepRooms() => rooms.Keep();

        public void RestoreRooms(KeptRooms kept) => rooms.Restore(kept);

        // a kept state has the windows already

        public string[] KeepUpperWindow() => [];

        public void RestoreUpperWindow(IReadOnlyList<string> lines)
        {
        }

        /// <summary>Runs the game until it wants input or ends, and returns what it printed.</summary>
        /// <param name="line">The line that was sent, which the game shows too, but the player has seen already.</param>
        private async Task<ZText> RunAsync(string? line = null)
        {
            int restores = machine.RestoreCount;
            int restarts = machine.RestartCount;
            ushort[]? before = line == null ? null : rooms.Snapshot();
            ZText text = ZText.Empty;

            for (int ticks = 0; ;)
            {
                StopReason reason = await Task.Run(() => machine.Run());

                text = text.Append(TakeText(line));
                line = null;

                if (reason == StopReason.File)
                {
                    machine.Glk.SendFile(await ChooseFileAsync(machine.Glk.FileRequest!));
                }
                else if (reason == StopReason.Finished || machine.Glk.InputWindow != null)
                {
                    ShowState(reason == StopReason.Finished);

                    break;
                }
                else if (machine.Glk.TimerInterval > TimeSpan.Zero && ticks++ < MaxTicks)
                {
                    // it only waits for time to pass, which the player doesn't have to
                    machine.Glk.SendTimer();
                }
                else
                {
                    throw new NotSupportedException("The game waits for something that ZorkML doesn't have.");
                }
            }

            WasRestarted = machine.RestartCount != restarts;

            NoteFiles(machine.RestoreCount != restores);

            text = text.WithoutPrompt();

            // after going to another time, what changed in the tree says nothing about a move
            rooms.Update(WasRestored || WasRestarted ? null : before, text, UpperWindow);

            return files.Problem == null ? text : text.Append($"\n({files.Problem})");
        }

        private ZLocation? LocationOf(ushort room) => room == 0 ? null : new ZLocation(room, rooms.NameOf(room));

        private void ShowState(bool isFinished)
        {
            InputMode = isFinished ? ZInputMode.Finished
                      : machine.Glk.InputWindow is { WantsLine: true } ? ZInputMode.Line
                      : ZInputMode.Key;

            UpperWindow = ReadGrids();
        }

        /// <summary>The lines of all text grids, from the top of the screen to the bottom.</summary>
        private string[] ReadGrids()
        {
            List<string> lines = [];

            foreach (GlkWindow grid in machine.Glk.Windows.Where(window => window.Kind == GlkWindowKind.TextGrid)
                                                          .OrderBy(window => window.Top).ThenBy(window => window.Left))
            {
                for (int row = 0; row < grid.Height; row++)
                {
                    lines.Add(grid.GetLineText(row));
                }
            }

            // a menu can take the whole screen
            while (lines.Count > 0 && lines[^1].Length == 0)
            {
                lines.RemoveAt(lines.Count - 1);
            }

            return [.. lines];
        }

        /// <summary>What was printed in all text windows since the game last waited.</summary>
        /// <param name="line">The line that was sent before, to leave out. Null if there was none.</param>
        private ZText TakeText(string? line)
        {
            ZText text = ZText.Empty;

            foreach (GlkWindow window in machine.Glk.Windows.Where(window => window.Kind == GlkWindowKind.TextBuffer))
            {
                // GLR shows the line, or the game does so itself. Either way, it comes first, in a style of its own.
                bool startsWithLine = line != null && window.Text is [{ Style: GlkStyle.Input } first, ..] &&
                    first.Text.StartsWith(line, StringComparison.Ordinal);

                ZText printed = ZText.Empty;

                foreach (GlkRun run in window.Text)
                {
                    printed = printed.Append(new ZText(run.Text, [new ZTextRun(0, run.Text.Length, StyleFor(run.Style))]));
                }

                text = text.Append(startsWithLine ? WithoutLine(printed, line!) : printed);
            }

            return text;
        }

        /// <summary>Leaves out the line at the start, and the line break after it.</summary>
        private static ZText WithoutLine(ZText text, string line)
        {
            int start = line.Length;

            if (start < text.Text.Length && text.Text[start] == '\n')
            {
                start++;
            }

            return ZText.FromCharStyles(text.Text[start..], text.CharStyles()[start..]);
        }

        private static ZTextStyle StyleFor(GlkStyle style) => style switch
        {
            GlkStyle.Header or GlkStyle.Subheader or GlkStyle.Alert or GlkStyle.Input => ZTextStyle.Bold,
            GlkStyle.Emphasized => ZTextStyle.Italic,
            GlkStyle.Preformatted => ZTextStyle.FixedPitch,
            _ => ZTextStyle.Roman,
        };

        /// <summary>The file for the game to save to or to restore from. Null if there's none, also for transcripts and the like.</summary>
        private async Task<string?> ChooseFileAsync(GlkFileRequest request)
        {
            if (request.Usage != GlkFileUsage.SavedGame)
            {
                return null;
            }

            if (request.Mode != GlkFileMode.Read)
            {
                string? path = AskForFile != null && !isQuick
                    ? await AskForFile(Saves.AskToSave(GameSaves.Describe(Status, Location)))
                    : Saves.NewQuicksavePath();

                return path != null && files.PrepareSave(path) ? path : null;
            }

            if (AskForFile != null && !isQuick)
            {
                restorePath = await AskForFile(Saves.AskToRestore());
            }
            else
            {
                restorePath = Saves.FindLatest();

                if (restorePath == null)
                {
                    files.Problem = "There's no saved game yet.";
                }
            }

            return restorePath;
        }

        /// <summary>Finds out whether the command saved or restored the game.</summary>
        private void NoteFiles(bool isRestored)
        {
            if (files.SavedPath != null)
            {
                WasSaved = true;
                SavePath = files.SavedPath;

                if (GameSaves.IsQuicksave(SavePath))
                {
                    Saves.RemoveOldQuicksaves(SavePath);
                }
            }

            // being given a file isn't enough: it can be damaged, or another game's
            if (isRestored && restorePath != null)
            {
                WasRestored = true;
                SavePath = restorePath;
            }
        }

        private string ReadText(uint address, int length) =>
            string.Concat(Enumerable.Range(0, length).Select(i => (char)machine.ReadByte(address + (uint)i)));

        public ValueTask DisposeAsync()
        {
            GC.SuppressFinalize(this);

            return ValueTask.CompletedTask;
        }

        private class UnknownDictionary : IGameDictionary
        {
            public bool IsKnown => false;

            public IEnumerable<string> Verbs => [];

            public bool Knows(string word) => word.Length > 0;
        }
    }

    /// <summary>
    /// The files of a Glulx game: the saves, wherever the player wants them, and those that a game makes for itself, which are kept
    /// with the saves.
    /// </summary>
    /// <param name="canWrite">Without that, saving fails, and nothing that the game writes is kept.</param>
    internal class GlrFiles(string folder, bool canWrite = true) : IGlkFiles
    {
        // where the player wants to save
        private string? chosenPath;

        /// <summary>The file the game has been saved to since the last input. Null if it hasn't been.</summary>
        public string? SavedPath { get; private set; }

        /// <summary>What went wrong with a file since the last input, for the player. Null if nothing did.</summary>
        public string? Problem { get; set; }

        public void StartTurn()
        {
            chosenPath = null;
            SavedPath = null;
            Problem = null;
        }

        /// <summary>Whether a save can be written there. If not, <see cref="Problem"/> says why.</summary>
        public bool PrepareSave(string path)
        {
            if (!canWrite)
            {
                return false;
            }

            try
            {
                SaveFile.Prepare(path);
            }
            catch (Exception ex) when (SaveFile.IsFileProblem(ex))
            {
                Problem = $"The game couldn't be saved: {ex.Message}";

                return false;
            }

            chosenPath = path;

            return true;
        }

        public byte[]? Read(string name)
        {
            string path = PathOf(name);

            try
            {
                return File.Exists(path) ? File.ReadAllBytes(path) : null;
            }
            catch (Exception ex) when (SaveFile.IsFileProblem(ex))
            {
                Problem = $"A file couldn't be read: {ex.Message}";

                return null;
            }
        }

        public void Write(string name, byte[] contents)
        {
            if (!canWrite)
            {
                return;
            }

            string path = PathOf(name);

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);

                SaveFile.Write(path, contents);

                // it's there, but empty, before the game writes to it
                if (path == chosenPath && contents.Length > 0)
                {
                    SavedPath = path;
                }
            }
            catch (Exception ex) when (SaveFile.IsFileProblem(ex))
            {
                // the game thinks that it worked
                Problem = path == chosenPath ? $"The game couldn't be saved: {ex.Message}" : $"A file couldn't be written: {ex.Message}";
            }
        }

        public void Delete(string name)
        {
            if (!canWrite)
            {
                return;
            }

            try
            {
                File.Delete(PathOf(name));
            }
            catch (Exception ex) when (SaveFile.IsFileProblem(ex))
            {
                Problem = $"A file couldn't be deleted: {ex.Message}";
            }
        }

        // what the player chose is a full path already, which stays as it is
        private string PathOf(string name) => Path.Combine(folder, name);
    }
}
