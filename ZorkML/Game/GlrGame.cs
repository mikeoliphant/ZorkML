using System.Text;
using GLR;

namespace ZorkML
{
    /// <summary>A Glulx game. Wraps GLR, which runs it.</summary>
    /// <remarks>
    /// Where the player is and what words the game knows can be told for games that are made with Inform, as nearly all are.
    /// </remarks>
    public class GlrGame : GameBase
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

        // the file that was chosen for the command being handled, if it's to restore from
        private string? restorePath;

        /// <param name="storyPath">The story file (.ulx, or a Blorb containing one).</param>
        /// <exception cref="GlulxException">It can't be played.</exception>
        public GlrGame(string storyPath)
            : base(new GameSaves(storyPath))
        {
            files = new GlrFiles(Saves.Folder);

            GlulxGame story = GlulxGame.Load(storyPath);

            machine = new GlulxMachine(story);
            machine.Glk.Files = files;

            byte[] ram = ReadRam();

            objects = InformObjects.Find(ram, story.RamStart);
            rooms = new RoomTracker(new GlrObjectTree(machine, objects));

            Dictionary = InformDictionary.Find(ram) ?? (IGameDictionary)new UnknownDictionary();
        }

        /// <summary>A copy to try things out in, which never writes a file or asks the player for one.</summary>
        private GlrGame(GlrGame original)
            : base(original.Saves)
        {
            files = new GlrFiles(Saves.Folder, canWrite: false);

            // this one has all of the compiled code already
            machine = new GlulxMachine(original.machine.Game);
            machine.Glk.Files = files;

            objects = original.objects;
            rooms = new RoomTracker(new GlrObjectTree(machine, objects));

            Dictionary = original.Dictionary;

            AskForFile = _ => Task.FromResult<string?>(null);
        }

        public override IGameDictionary Dictionary { get; }

        /// <summary>The checksum, after the release and serial number if the game was made with Inform.</summary>
        public override string StoryId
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

        public override IShadowGame CreateShadow(bool canSave = false) => new GlrShadowGame();

        public override async Task<bool> ContinueAsync(string savePath)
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

        /// <summary>Makes a copy, for <see cref="SetTo"/>.</summary>
        internal GlrGame Copy() => new(this);

        /// <summary>What the game is like now, for any number of copies. The game must be waiting for input.</summary>
        internal MachineState Capture() => machine.Capture();

        private record GlrPlace(MachineState State, KeptRooms Rooms) : GamePlace;

        public override GamePlace KeepPlace() => new GlrPlace(Capture(), KeepRooms());

        public override Task<bool> GoBackAsync(GamePlace place)
        {
            GlrPlace earlier = (GlrPlace)place;

            SetTo(earlier.State, earlier.Rooms);
            ForgetTurn();

            return Task.FromResult(true);
        }

        internal GlulxMachine Machine => machine;

        /// <summary>Sets this game, or a copy, to what the game was like.</summary>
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

        private protected override RoomTracker Rooms => rooms;

        protected override bool HasStarted => hasStarted;

        protected override string? FileProblem
        {
            get => files.Problem;
            set => files.Problem = value;
        }

        protected override Task<ZText> RunFromStartAsync()
        {
            hasStarted = true;

            return RunAsync();
        }

        protected override Task<ZText> RunLineAsync(string line)
        {
            files.StartTurn();
            restorePath = null;

            if (InputMode == ZInputMode.Line)
            {
                machine.Glk.SendLine(line);

                return RunAsync(line);
            }

            if (line.Length > 0)
            {
                machine.Glk.SendKey(line.EnumerateRunes().First());
            }
            else
            {
                machine.Glk.SendKey(GlkKey.Return);
            }

            return RunAsync();
        }

        // a kept state has the windows already

        public override string[] KeepUpperWindow() => [];

        public override void RestoreUpperWindow(IReadOnlyList<string> lines)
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
                    machine.Glk.SendFile(await AnswerAsync(machine.Glk.FileRequest!));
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

            // the file it was given can be damaged, or another game's
            NoteFiles(files.SavedPath, machine.RestoreCount != restores ? restorePath : null);

            text = text.WithoutPrompt();

            NoteRooms(text, before);

            return WithFileProblem(text);
        }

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
        private async Task<string?> AnswerAsync(GlkFileRequest request)
        {
            if (request.Usage != GlkFileUsage.SavedGame)
            {
                return null;
            }

            bool isSaving = request.Mode != GlkFileMode.Read;
            string? path = await ChooseFileAsync(isSaving);

            if (isSaving)
            {
                return path != null && files.PrepareSave(path) ? path : null;
            }

            restorePath = path;

            return path;
        }

        /// <summary>The memory that can change, as it is in the file: before the game has started.</summary>
        private byte[] ReadRam()
        {
            uint start = machine.Game.RamStart;
            byte[] ram = new byte[machine.Game.FileEnd - start];

            for (int i = 0; i < ram.Length; i++)
            {
                ram[i] = machine.ReadByte(start + (uint)i);
            }

            return ram;
        }

        private string ReadText(uint address, int length) =>
            string.Concat(Enumerable.Range(0, length).Select(i => (char)machine.ReadByte(address + (uint)i)));

        public override ValueTask DisposeAsync()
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
