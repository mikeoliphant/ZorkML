using ZLR.VM;

namespace ZorkML
{
    /// <summary>
    /// The ZLR I/O implementation behind <see cref="ZGame"/>. It collects everything the game prints to the
    /// main window, and turns each input request from the VM into a hand-off: the collected text goes out to
    /// the host, and the VM waits until the host supplies the next command.
    /// </summary>
    internal class ZGameIO : IAsyncZMachineIO
    {
        private readonly ZText.Builder output = new();
        private readonly UpperWindow upper = new(80);

        private TaskCompletionSource<ZGameOutput> outputReady = NewSource<ZGameOutput>();
        private TaskCompletionSource<string>? pendingInput;
        private short currentWindow;

        // V1-3: the status line, which the interpreter draws (above any upper window the game splits off)
        private string? statusLine;

        /// <summary>
        /// Says which file to save to (true) or to restore from (false), when the game wants to. A null answer is for none: the
        /// game says that it failed. Null, the default, is for never saving or restoring.
        /// </summary>
        public Func<bool, Task<string?>>? ChooseFile { get; set; }

        /// <summary>
        /// Decides, for each piece of text the game prints to the main window, whether to keep it. Null keeps all.
        /// </summary>
        public Func<string, bool>? KeepText { get; set; }

        /// <summary>The file the game has been saved to since the last input. Null if it hasn't been.</summary>
        public string? SavedPath { get; private set; }

        /// <summary>
        /// The file the game was given to restore from since the last input, whether it could use it or not. Null if none.
        /// </summary>
        public string? RestorePath { get; private set; }

        /// <summary>Called by the VM when the whole screen is cleared, which starting the game over does too.</summary>
        public Action? ScreenCleared { get; set; }

        /// <summary>What went wrong with a file since the last input, for the player. Null if nothing did.</summary>
        public string? FileProblem { get; set; }

        /// <summary>
        /// Completes when the VM next stops for input, or when the game ends.
        /// </summary>
        public Task<ZGameOutput> NextOutputAsync() => outputReady.Task;

        /// <summary>
        /// Hands a line of input to the VM, which must be waiting for it.
        /// </summary>
        public void SupplyInput(string text)
        {
            TaskCompletionSource<string> input = pendingInput
                ?? throw new InvalidOperationException("The game is not waiting for input.");

            pendingInput = null;
            outputReady = NewSource<ZGameOutput>();
            SavedPath = null;
            RestorePath = null;
            FileProblem = null;

            input.SetResult(text);
        }

        /// <summary>
        /// Called once the VM has stopped running, normally or not.
        /// </summary>
        public void Finish(Exception? error)
        {
            if (error != null)
            {
                outputReady.TrySetException(error);
                return;
            }

            outputReady.TrySetResult(new ZGameOutput(TakeOutput(), ZInputMode.Finished, UpperLines()));
        }

        /// <summary>
        /// Makes a VM that is waiting for input stop with an <see cref="OperationCanceledException"/>.
        /// </summary>
        public void Abort()
        {
            pendingInput?.TrySetCanceled();
            pendingInput = null;
        }

        #region Input

        public async Task<ReadLineResult> ReadLineAsync(string initial, byte[] terminatingKeys,
            bool allowDebuggerBreak, CancellationToken cancellationToken = default)
        {
            upper.EndTurn();

            string text = await WaitForInputAsync(ZInputMode.Line, cancellationToken);

            return ReadLineResult.LineEntered(text);
        }

        public async Task<short> ReadKeyAsync(CharTranslator translator, CancellationToken cancellationToken = default)
        {
            while (true)
            {
                string text = await WaitForInputAsync(ZInputMode.Key, cancellationToken);
                short key = translator(text.Length > 0 ? text[0] : '\r');

                if (key != 0)
                {
                    return key;
                }
            }
        }

        private async Task<string> WaitForInputAsync(ZInputMode mode, CancellationToken cancellationToken)
        {
            TaskCompletionSource<string> input = NewSource<string>();
            pendingInput = input;

            outputReady.SetResult(new ZGameOutput(TakeOutput(), mode, UpperLines()));

            await using CancellationTokenRegistration registration =
                cancellationToken.Register(() => input.TrySetCanceled(cancellationToken));

            return await input.Task.ConfigureAwait(false);
        }

        public void PutCommand(string command)
        {
            // only used when replaying a command file, which we don't do
        }

        #endregion

        #region Output

        public void PutChar(char ch)
        {
            if (currentWindow == 0)
            {
                if (KeepText?.Invoke(ch.ToString()) ?? true)
                {
                    output.Append(ch);
                }
            }
            else
            {
                upper.Put(ch);
            }
        }

        public void PutString(string str)
        {
            if (currentWindow == 0)
            {
                if (KeepText?.Invoke(str) ?? true)
                {
                    output.Append(str);
                }
            }
            else
            {
                upper.Put(str);
            }
        }

        public void PutTextRectangle(string[] lines)
        {
            if (currentWindow == 0)
            {
                foreach (string line in lines)
                {
                    PutString(line);
                    PutChar('\n');
                }

                return;
            }

            // in the upper window, each line starts below the last, at the same column
            int x = upper.CursorX;
            int y = upper.CursorY;

            for (int i = 0; i < lines.Length; i++)
            {
                upper.MoveCursor(x, y + i);
                upper.Put(lines[i]);
            }
        }

        /// <summary>
        /// Keeps the V1-3 status line as text, laid out as ZLR would draw it (its Frotz format, at our 80 columns).
        /// Returning true tells ZLR not to draw it itself: it would draw over row 1 of the upper window, which in
        /// V3 is the game's own split window, if any.
        /// </summary>
        public bool DrawCustomStatusLine(string location, short hoursOrScore, short minsOrTurns, bool useTime)
        {
            const int width = 80;

            string left = $" {location}";

            if (useTime)
            {
                int hours = (hoursOrScore + 11) % 12 + 1;
                string time = $"Time: {hours,2}:{minsOrTurns:00} {(hoursOrScore >= 12 ? "pm" : "am")}";

                statusLine = left.PadRight(width - 21) + time;
            }
            else
            {
                string score = $"Score: {hoursOrScore}".PadRight(16);

                statusLine = left.PadRight(width - 31) + score + $"Moves: {minsOrTurns}";
            }

            return true;
        }

        public string[] KeepUpper() => upper.Keep();

        public void RestoreUpper(IReadOnlyList<string> lines) => upper.Restore(lines);

        /// <summary>The status line (V1-3) and the upper window's lines, as shown at the top of the screen.</summary>
        public string[] UpperLines()
        {
            string[] lines = upper.Lines();

            return statusLine == null ? lines : [statusLine, .. lines];
        }

        public void SelectWindow(short num)
        {
            currentWindow = num;

            // selecting the upper window puts its cursor at the top left
            if (num == 1)
            {
                upper.Home();
            }
        }

        public void SplitWindow(short lines) => upper.Split(lines);

        /// <param name="num">0 or 1 for a window, -1 to remove the upper window and clear the screen, -2 to clear
        /// the screen. Clearing the lower window does nothing: its text is already on its way.</param>
        public void EraseWindow(short num)
        {
            if (num == -1)
            {
                ScreenCleared?.Invoke();

                upper.Split(0);
            }

            if (num is -1 or -2 or 1)
            {
                upper.Erase();
            }

            if (num is -1 or -2)
            {
                currentWindow = 0;
            }
        }

        public void EraseLine()
        {
            if (currentWindow == 1)
            {
                upper.EraseLine();
            }
        }

        public void MoveCursor(short x, short y)
        {
            if (currentWindow == 1)
            {
                upper.MoveCursor(x, y);
            }
        }

        public void GetCursorPos(out short x, out short y)
        {
            bool isUpper = currentWindow == 1;

            x = (short)(isUpper ? upper.CursorX : 1);
            y = (short)(isUpper ? upper.CursorY : 1);
        }

        private ZText TakeOutput() => output.Take();

        #endregion

        #region Saving

        public async Task<Stream?> OpenSaveFileAsync(int size, CancellationToken cancellationToken = default)
        {
            if (ChooseFile == null || await ChooseFile(true) is not string path)
            {
                return null;
            }

            try
            {
                SaveFile.Prepare(path);
            }
            catch (Exception ex) when (IsFileProblem(ex))
            {
                FileProblem = $"The game couldn't be saved: {ex.Message}";

                return null;
            }

            return new SaveStream(contents => WriteSave(path, contents));
        }

        private void WriteSave(string path, byte[] contents)
        {
            try
            {
                SaveFile.Write(path, contents);

                SavedPath = path;
            }
            catch (Exception ex) when (IsFileProblem(ex))
            {
                // the game thinks that it worked
                FileProblem = $"The game couldn't be saved: {ex.Message}";
            }
        }

        public async Task<Stream?> OpenRestoreFileAsync(CancellationToken cancellationToken = default)
        {
            if (ChooseFile == null || await ChooseFile(false) is not string path)
            {
                return null;
            }

            try
            {
                Stream file = new MemoryStream(await File.ReadAllBytesAsync(path, cancellationToken));

                RestorePath = path;

                return file;
            }
            catch (Exception ex) when (IsFileProblem(ex))
            {
                FileProblem = $"The save couldn't be read: {ex.Message}";

                return null;
            }
        }

        // the last are for a path that can't be one
        private static bool IsFileProblem(Exception ex) =>
            ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

        /// <summary>Keeps what the game writes, and passes all of it on when it's done.</summary>
        private class SaveStream : MemoryStream
        {
            private Action<byte[]>? written;

            public SaveStream(Action<byte[]> written)
            {
                this.written = written;
            }

            protected override void Dispose(bool disposing)
            {
                Action<byte[]>? done = written;
                written = null;

                if (disposing && Length > 0)
                {
                    done?.Invoke(ToArray());
                }

                base.Dispose(disposing);
            }
        }

        public Task<Stream?> OpenAuxiliaryFileAsync(string name, int size, bool writing,
            CancellationToken cancellationToken = default) => Task.FromResult<Stream?>(null);

        public Task<Stream?> OpenCommandFileAsync(bool writing, CancellationToken cancellationToken = default) =>
            Task.FromResult<Stream?>(null);

        #endregion

        #region Unused: obsolete synchronous API

        public ReadLineResult ReadLine(string initial, int time, TimedInputCallback callback, byte[] terminatingKeys,
            bool allowDebuggerBreak) => throw new NotSupportedException();

        public short ReadKey(int time, TimedInputCallback callback, CharTranslator translator) =>
            throw new NotSupportedException();

        // ZLR restores with this one. It waits for the player's answer, on the VM's own thread.
        public Stream? OpenSaveFile(int size) => OpenSaveFileAsync(size).Result;

        public Stream? OpenRestoreFile() => OpenRestoreFileAsync().Result;

        public Stream? OpenAuxiliaryFile(string name, int size, bool writing) => throw new NotSupportedException();

        public Stream? OpenCommandFile(bool writing) => throw new NotSupportedException();

        #endregion

        #region Unused: buffering, transcript, colours, sound

        public bool Buffering { get; set; }

        public bool Transcripting { get => false; set { } }

        public void PutTranscriptChar(char ch) { }

        public void PutTranscriptString(string str) { }

        // V4+ games style text (such as room names in bold); the same flags as ZLR's
        public void SetTextStyle(TextStyle style) => output.SetStyle((ZTextStyle)style);

        public void SetColors(short fg, short bg) { }

        public short SetFont(short num) => 0;

        public void PlaySoundSample(ushort number, SoundAction action, byte volume, byte repeats,
            SoundFinishedCallback callback) { }

        public void PlayBeep(bool highPitch) { }

        #endregion

        #region Capabilities

        public bool ForceFixedPitch { get => false; set { } }

        public bool VariablePitchAvailable => false;

        public bool ScrollFromBottom { get => false; set { } }

        // kept in the output's styles (see SetTextStyle), for front ends to show
        public bool BoldAvailable => true;

        public bool ItalicAvailable => true;

        public bool FixedPitchAvailable => false;

        public bool GraphicsFontAvailable => false;

        [Obsolete("Use async input and a timer task instead.")]
        public bool TimedInputAvailable => false;

        public bool SoundSamplesAvailable => false;

        public byte WidthChars => 80;

        public short WidthUnits => 80;

        public byte HeightChars => 255;

        public short HeightUnits => 255;

        public byte FontHeight => 1;

        public byte FontWidth => 1;

        public event EventHandler? SizeChanged { add { } remove { } }

        public bool ColorsAvailable => false;

        public byte DefaultForeground => 9;

        public byte DefaultBackground => 2;

        public UnicodeCaps CheckUnicode(char ch) => UnicodeCaps.CanInput | UnicodeCaps.CanPrint;

        #endregion

        private static TaskCompletionSource<T> NewSource<T>() =>
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
