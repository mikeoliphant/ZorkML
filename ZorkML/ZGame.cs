using System.Reflection;
using System.Text;
using ZLR.VM;

namespace ZorkML
{
    /// <summary>
    /// What the game is waiting for after producing some output.
    /// </summary>
    public enum ZInputMode
    {
        /// <summary>A command line, the usual case.</summary>
        Line,

        /// <summary>A single key press, as in "press any key". The first character of the next command is used.</summary>
        Key,

        /// <summary>Nothing: the game has ended.</summary>
        Finished,
    }

    /// <summary>
    /// The text a game printed between two input requests, and what it wants next.
    /// </summary>
    public record ZGameOutput(ZText Text, ZInputMode InputMode);

    /// <summary>
    /// The V1-3 status line values: the current location (its object number and name) plus either score and
    /// turns, or the time of day.
    /// </summary>
    public record ZStatusLine(ushort LocationId, string Location, short ScoreOrHours, short TurnsOrMinutes, bool IsTime)
    {
        public override string ToString() => IsTime
            ? $"{Location} | Time: {ScoreOrHours}:{TurnsOrMinutes:00}"
            : $"{Location} | Score: {ScoreOrHours} | Moves: {TurnsOrMinutes}";
    }

    /// <summary>
    /// A Z-machine game played as a simple text exchange: send a command, get back the text it printed.
    /// Wraps ZLR, hiding its screen model and I/O interface.
    /// </summary>
    public class ZGame : IAsyncDisposable
    {
        // ZLR has no public memory API, so the VM's memory array and object-name decoder are reached by
        // reflection. The array is allocated once; undo and restore copy into it, so the reference stays valid.
        private static readonly FieldInfo MemoryField =
            typeof(ZMachine).GetField("zmem", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(nameof(ZMachine), "zmem");

        private static readonly MethodInfo GetObjectNameMethod =
            typeof(ZMachine).GetMethod("GetObjectName", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(ushort)])
            ?? throw new MissingMethodException(nameof(ZMachine), "GetObjectName");

        private readonly ZMachine machine;
        private readonly ZGameIO io;
        private readonly byte[] memory;
        private readonly Func<ushort, string> getObjectName;

        private Task? runTask;

        /// <param name="storyPath">The story file (.z1-.z8, or a Blorb containing one).</param>
        /// <param name="savePath">Where the game's SAVE and RESTORE commands write and read; defaults to the
        /// story path with a .qzl extension.</param>
        public ZGame(string storyPath, string? savePath = null)
        {
            io = new ZGameIO(savePath ?? Path.ChangeExtension(storyPath, ".qzl"));

            // ZLR reads the whole story into memory, but wants the stream to stay open for as long as it runs
            machine = new ZMachine(new MemoryStream(File.ReadAllBytes(storyPath)), io);

            memory = (byte[])MemoryField.GetValue(machine)!;
            getObjectName = GetObjectNameMethod.CreateDelegate<Func<ushort, string>>(machine);
        }

        /// <summary>
        /// The Z-machine version of the story file.
        /// </summary>
        public int Version => machine.ZVersion;

        /// <summary>
        /// The status line values, read from memory, for V1-3 games (which include all of the Zork trilogy).
        /// Null for later versions, where the Z-machine doesn't define them.
        /// </summary>
        public ZStatusLine? Status
        {
            get
            {
                if (Version > 3)
                {
                    return null;
                }

                // V1-3: global 0 is the player's location, globals 1 and 2 are score and moves (or hours and
                // minutes, when bit 1 of header flags 1 is set, from V3 on)
                ushort location = ReadGlobal(0);
                bool isTime = Version == 3 && (ReadByte(0x01) & 0x02) != 0;

                return new ZStatusLine(location, GetObjectName(location), (short)ReadGlobal(1), (short)ReadGlobal(2),
                    isTime);
            }
        }

        /// <summary>
        /// What the game is waiting for, after the most recent output.
        /// </summary>
        public ZInputMode InputMode { get; private set; } = ZInputMode.Line;

        public bool IsFinished => InputMode == ZInputMode.Finished;

        /// <summary>
        /// Starts the game, and returns the text it prints before first asking for input.
        /// </summary>
        public async Task<ZText> StartAsync()
        {
            if (runTask != null)
            {
                throw new InvalidOperationException("The game has already been started.");
            }

            runTask = Task.Run(RunMachineAsync);

            return await ReceiveAsync();
        }

        /// <summary>
        /// Sends a command (or, when <see cref="InputMode"/> is <see cref="ZInputMode.Key"/>, a key press),
        /// and returns the text the game prints in response.
        /// </summary>
        public async Task<ZText> SendAsync(string command)
        {
            if (runTask == null)
            {
                throw new InvalidOperationException("The game has not been started.");
            }

            if (IsFinished)
            {
                throw new InvalidOperationException("The game has ended.");
            }

            io.SupplyInput(command);

            return await ReceiveAsync();
        }

        #region Memory

        // These read the VM's memory without synchronization, so they're only meaningful between commands, while
        // the game is waiting for input (that is, outside StartAsync and SendAsync).

        public byte ReadByte(int address) => memory[address];

        public ushort ReadWord(int address) => (ushort)((memory[address] << 8) | memory[address + 1]);

        /// <summary>
        /// Reads a global variable, numbered from 0 (Z-machine variable 0x10).
        /// </summary>
        public ushort ReadGlobal(int number)
        {
            // header word 0x0C is the address of the globals table
            return ReadWord(ReadWord(0x0C) + 2 * number);
        }

        /// <summary>
        /// The short name of an object, such as a room's name. Empty for object 0.
        /// </summary>
        public string GetObjectName(ushort obj) => getObjectName(obj);

        #endregion

        private async Task<ZText> ReceiveAsync()
        {
            ZGameOutput output = await io.NextOutputAsync();

            InputMode = output.InputMode;

            ZText text = Clean(output.Text);

            return (Version <= 3) ? MarkRoomHeading(text) : text;
        }

        /// <summary>
        /// Shows the room heading in bold, as later games print it. V1-3 games can't style text, so the heading is
        /// recognized from the game's state instead: a line that is the current location's name, alone or followed
        /// by a comma (as in "Reservoir, in the magic boat").
        /// </summary>
        private ZText MarkRoomHeading(ZText text)
        {
            string name = GetObjectName(ReadGlobal(0));

            if (name.Length == 0)
            {
                return text;
            }

            string plain = text.Text;
            int lineStart = 0;

            while (lineStart < plain.Length)
            {
                int lineEnd = plain.IndexOf('\n', lineStart);

                if (lineEnd < 0)
                {
                    lineEnd = plain.Length;
                }

                ReadOnlySpan<char> line = plain.AsSpan(lineStart, lineEnd - lineStart).TrimEnd();
                bool isHeading = line.SequenceEqual(name) ||
                                 (line.StartsWith(name) && line.Length > name.Length && line[name.Length] == ',');

                if (isHeading)
                {
                    text = text.WithStyle(lineStart, line.Length, ZTextStyle.Bold);
                }

                lineStart = lineEnd + 1;
            }

            return text;
        }

        private async Task RunMachineAsync()
        {
            try
            {
                await machine.RunAsync();
            }
            catch (Exception ex)
            {
                io.Finish(ex);
                return;
            }

            io.Finish(null);
        }

        /// <summary>
        /// Normalizes line endings, and drops the trailing ">" prompt the game prints before reading a command,
        /// keeping the styles of what's left.
        /// </summary>
        private static ZText Clean(ZText text)
        {
            string raw = text.Text;
            ZTextStyle[] styles = text.CharStyles();
            StringBuilder cleaned = new(raw.Length);
            List<ZTextStyle> cleanedStyles = new(raw.Length);

            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];

                if (c == '\r')
                {
                    if (i + 1 < raw.Length && raw[i + 1] == '\n')
                    {
                        continue;
                    }

                    c = '\n';
                }

                cleaned.Append(c);
                cleanedStyles.Add(styles[i]);
            }

            int length = TrimmedLength(cleaned, cleaned.Length);

            if (length > 0 && cleaned[length - 1] == '>')
            {
                length = TrimmedLength(cleaned, length - 1);
            }

            return ZText.FromCharStyles(cleaned.ToString(0, length), cleanedStyles);
        }

        // the length without trailing white space
        private static int TrimmedLength(StringBuilder text, int length)
        {
            while (length > 0 && char.IsWhiteSpace(text[length - 1]))
            {
                length--;
            }

            return length;
        }

        public async ValueTask DisposeAsync()
        {
            if (runTask == null)
            {
                return;
            }

            // a game waiting for input stops with an exception, which RunMachineAsync absorbs
            io.Abort();

            await runTask;

            GC.SuppressFinalize(this);
        }
    }
}
