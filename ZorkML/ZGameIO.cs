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
        private readonly string savePath;

        private TaskCompletionSource<ZGameOutput> outputReady = NewSource<ZGameOutput>();
        private TaskCompletionSource<string>? pendingInput;
        private short currentWindow;

        public ZGameIO(string savePath)
        {
            this.savePath = savePath;
        }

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

            outputReady.TrySetResult(new ZGameOutput(TakeOutput(), ZInputMode.Finished));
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

            outputReady.SetResult(new ZGameOutput(TakeOutput(), mode));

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
                output.Append(ch);
            }
        }

        public void PutString(string str)
        {
            if (currentWindow == 0)
            {
                output.Append(str);
            }
        }

        public void PutTextRectangle(string[] lines)
        {
            if (currentWindow != 0)
            {
                return;
            }

            foreach (string line in lines)
            {
                output.Append(line);
                output.Append('\n');
            }
        }

        // the status line is read from memory instead (see ZGame.Status); returning true tells ZLR not to draw it
        public bool DrawCustomStatusLine(string location, short hoursOrScore, short minsOrTurns, bool useTime) => true;

        public void SelectWindow(short num) => currentWindow = num;

        private ZText TakeOutput() => output.Take();

        #endregion

        #region Saving

        public Task<Stream?> OpenSaveFileAsync(int size, CancellationToken cancellationToken = default) =>
            Task.FromResult<Stream?>(File.Create(savePath));

        public Task<Stream?> OpenRestoreFileAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<Stream?>(File.Exists(savePath) ? File.OpenRead(savePath) : null);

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

        // ZLR still calls OpenRestoreFile for the V5+ extended restore opcode; ours complete synchronously anyway
        public Stream? OpenSaveFile(int size) => OpenSaveFileAsync(size).Result;

        public Stream? OpenRestoreFile() => OpenRestoreFileAsync().Result;

        public Stream? OpenAuxiliaryFile(string name, int size, bool writing) => throw new NotSupportedException();

        public Stream? OpenCommandFile(bool writing) => throw new NotSupportedException();

        #endregion

        #region Unused: screen, transcript, sound

        public bool Buffering { get; set; }

        public bool Transcripting { get => false; set { } }

        public void PutTranscriptChar(char ch) { }

        public void PutTranscriptString(string str) { }

        // V4+ games style text (such as room names in bold); the same flags as ZLR's
        public void SetTextStyle(TextStyle style) => output.SetStyle((ZTextStyle)style);

        public void SplitWindow(short lines) { }

        public void EraseWindow(short num) { }

        public void EraseLine() { }

        public void MoveCursor(short x, short y) { }

        public void GetCursorPos(out short x, out short y)
        {
            x = 1;
            y = 1;
        }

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
