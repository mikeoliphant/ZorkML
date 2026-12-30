using ZorkML.Remote;
using ZorkML.Narration;
using ZorkML.Recognition;

namespace ZorkML.Server
{
    /// <summary>
    /// A game played by voice: takes what was heard, and says what comes of it. It goes on when the phone disconnects, and
    /// waits for it to come back.
    /// </summary>
    public class VoiceGame : IAsyncDisposable
    {
        private readonly GameSession session;
        private readonly LineInterpreter interpreter;
        private readonly IRecognizer recognizer;
        private readonly SpeechText speechText = new();

        // the phone, while there is one
        private PhoneLink? phone;

        // what the game printed for the line being handled
        private ZText printed = ZText.Empty;

        // why nothing came of the line, if it wasn't the game or the assistant that said so
        private string note = "";

        // what the line being handled was corrected to. Null if it wasn't.
        private string? corrected;

        private ZText lastSaid;
        private bool hasBegun;

        private VoiceGame(GameSession session, IRecognizer recognizer)
        {
            this.session = session;
            this.recognizer = recognizer;

            interpreter = new LineInterpreter(session.Game, session.Map, recognizer.IsUsualWord, recognizer.UsesCurrentWords);
            interpreter.Add(session.IntroText.Text);

            lastSaid = session.IntroText;

            Displays.Show(VoiceText.Game, lastSaid);
            Displays.ShowMap(Map);
            Displays.ShowUpperWindow(UpperWindow);

            session.CommandExecuted += (_, reply, _) =>
            {
                printed = printed.Append(reply.Trim()).Append("\n");

                // for each: a line can have commands for several rooms
                NoteRoom();
            };
            session.Notice += message => note = message;
            session.LineCorrected += line => corrected = line;

            if (session.Assistant is IGameAssistant assistant)
            {
                assistant.Notice += message => _ = TellAsync(message);
                assistant.FileProblem += message => _ = TellAsync(message);
            }
        }

        /// <summary>The clients that only show the game.</summary>
        public Displays Displays { get; } = new();

        /// <summary>Another one each time a game is started.</summary>
        public string Id { get; } = $"{Guid.NewGuid()}";

        public bool IsFinished => session.Game.IsFinished;

        /// <summary>Whether the game waits for a single key, and not for a line.</summary>
        public bool WantsKey => session.Game.InputMode == ZInputMode.Key;

        public string? LogPath => session.LogPath;

        // the status line, and what else the game shows at the top
        private string UpperWindow => string.Join("\n", session.Game.UpperWindow);

        private MapSnapshot Map => session.Map.Snapshot(session.Game.Location);

        public static async Task<VoiceGame> StartAsync(string storyPath, Func<GameSession, IGameAssistant> createAssistant, IRecognizer recognizer)
        {
            GameSession session = await GameSession.StartAsync(storyPath, createAssistant);

            await session.FindExitsAsync();

            return new VoiceGame(session, recognizer);
        }

        /// <summary>A phone has connected: it's told where the game is. The reading goes on after this.</summary>
        public async Task WelcomeAsync(PhoneLink phone)
        {
            this.phone = phone;

            await phone.ShowAsync(VoiceText.Game, lastSaid);
            await phone.ShowMapAsync(Map);
            await phone.ShowUpperWindowAsync(UpperWindow);

            // read only once: after a lost connection, the player knows where they were
            NoteRoom();

            string welcome = hasBegun ? "Ready." : speechText.Format(lastSaid.Text);

            hasBegun = true;

            phone.Read(welcome);
        }

        /// <summary>Shows a text on the phone, if there is one, and on all displays.</summary>
        public async Task ShowAsync(VoiceText kind, ZText text)
        {
            Displays.Show(kind, text);

            if (phone != null)
            {
                await phone.ShowAsync(kind, text);
            }
        }

        /// <summary>Finds out what was said, and what to make of it. Not while a line is being handled.</summary>
        public async Task<(string Heard, SpokenLine Line)> RecognizeAsync(Utterance utterance)
        {
            string heard = await recognizer.RecognizeAsync(utterance.Samples, await interpreter.GetHintsAsync());

            return (heard, await interpreter.InterpretAsync(heard, session.Assistant?.IsOfferOpen == true));
        }

        /// <summary>Notes something that was heard, also if it's ignored: it's the only way to find out later what goes wrong.</summary>
        public void NoteHeard(string heard, SpokenLine line, Utterance utterance, string? whyIgnored)
        {
            string ignored = whyIgnored != null ? $", ignored: {whyIgnored}" : "";

            Console.WriteLine($"{DateTime.Now:HH:mm:ss} {line.Kind}: {(line.Text.Length > 0 ? line.Text : heard)}" +
                (line.Kind == SpokenKind.Command && !IsSame(heard, line.Text) ? $" (heard: {heard})" : "") + ignored);

            string overVoice = utterance.WhileSpeaking ? $", over the voice, level {utterance.Level:0.0000}" : "";

            session.Log($"HEARD: {heard} ({line.Kind}{overVoice}{ignored})");
        }

        /// <summary>Handles a line that was spoken. The answer is still being read after this.</summary>
        public Task HandleAsync(SpokenLine line) =>
            HandleAsync(line.Text, line.Kind is not (SpokenKind.Rejected or SpokenKind.Repeat), () => ActAsync(line));

        /// <summary>Helps with the last line if the game didn't act on it, unless the player does something first (<see
        /// cref="GameSession.HelpAsync"/>).</summary>
        public async Task HelpAsync(Task nextInput, Func<bool> isPlayerSpeaking)
        {
            string help;

            try
            {
                help = await session.HelpAsync(nextInput, isPlayerSpeaking);
            }
            catch (HttpRequestException ex)
            {
                Console.WriteLine($"The model failed: {ex.Message}");

                return;
            }

            if (help.Length == 0)
            {
                return;
            }

            lastSaid = lastSaid.Append($"\n{help}").Trim();

            await ShowAsync(VoiceText.Reply, ZText.Plain(help));

            phone?.Read(speechText.Format(help));
        }

        /// <summary>The player has started typing. Can be called at any time, on any thread.</summary>
        public void DropHelp() => session.DropHelp();

        /// <summary>Handles a line that was typed, or a key.</summary>
        /// <param name="isKey">Whether it's a key, pressed when the game wanted one. If it doesn't any more, nothing happens.</param>
        public async Task HandleTypedAsync(string text, bool isKey)
        {
            if (WantsKey)
            {
                Console.WriteLine($"{DateTime.Now:HH:mm:ss} Key");

                await HandleAsync("", true, () => PressKeyAsync(text));
            }
            else if (!isKey)
            {
                Console.WriteLine($"{DateTime.Now:HH:mm:ss} Typed: {text}");

                await HandleAsync(text, true, () => RespondAsync(text));
            }
        }

        /// <param name="shown">What to show as the player's line. Empty for nothing.</param>
        /// <param name="isNew">Whether the answer is something new, to be said again when the player asks for that.</param>
        /// <param name="act">Does it, and returns what to answer, besides what the game printed.</param>
        private async Task HandleAsync(string shown, bool isNew, Func<Task<string>> act)
        {
            if (shown.Length > 0)
            {
                await ShowAsync(VoiceText.Player, ZText.Plain(shown));
            }

            printed = ZText.Empty;
            corrected = null;

            string reply = await act();

            if (corrected != null)
            {
                await ShowAsync(VoiceText.Player, ZText.Plain(corrected));
            }

            if (session.Game.WasRestored)
            {
                // the names from before, which the player still knows
                foreach (string earlier in session.Assistant?.Texts ?? [])
                {
                    interpreter.Add(earlier);
                }
            }

            interpreter.Add(printed.Text);

            NoteRoom();
            await ShowMapAsync();
            await ShowUpperWindowAsync();

            if (phone != null)
            {
                await phone.ShowWantsKeyAsync(WantsKey);
            }

            ZText text = printed.Append($"\n{reply}").Trim();

            if (text.Text.Length == 0)
            {
                return;
            }

            if (isNew)
            {
                lastSaid = text;
            }

            if (printed.Text.Length > 0)
            {
                await ShowAsync(VoiceText.Game, printed.Trim());
            }

            if (reply.Length > 0)
            {
                await ShowAsync(VoiceText.Reply, ZText.Plain(reply));
            }

            phone?.Read(speechText.Format(text.Text));

            if (await session.FindExitsAsync())
            {
                await ShowMapAsync();
            }
        }

        /// <returns>What to answer, besides what the game printed.</returns>
        private async Task<string> ActAsync(SpokenLine line)
        {
            switch (line.Kind)
            {
                case SpokenKind.Rejected:
                    return line.Text.Length > 0 ? "I didn't catch that." : "";

                case SpokenKind.Stop:
                    return "";

                case SpokenKind.Repeat:
                    return lastSaid.Text;
            }

            if (WantsKey)
            {
                // whatever was said: most games want Space
                return await PressKeyAsync(" ");
            }

            // for half a command, the game's own question is all that's wanted, and not the model's idea of the rest
            return await RespondAsync(line.Kind == SpokenKind.Incomplete ? "!" + line.Text : line.Text, isSpoken: true);
        }

        private async Task<string> PressKeyAsync(string key)
        {
            printed = await session.SendKeyAsync(key);

            return "";
        }

        private async Task<string> RespondAsync(string input, bool isSpoken = false)
        {
            try
            {
                note = "";

                string reply = await session.RespondAsync(input, isSpoken);

                return $"{note}\n{reply}".Trim();
            }
            catch (HttpRequestException ex)
            {
                Console.WriteLine($"The model failed: {ex.Message}");

                return "The model isn't answering.";
            }
        }

        private static bool IsSame(string heard, string line) =>
            WordSplitter.Split(heard).SequenceEqual(WordSplitter.Split(line));

        /// <summary>Something for the player that isn't an answer.</summary>
        private async Task TellAsync(string message)
        {
            await ShowAsync(VoiceText.Info, ZText.Plain(message));

            phone?.Read(speechText.Format(message));
        }

        private async Task ShowMapAsync()
        {
            MapSnapshot map = Map;

            Displays.ShowMap(map);

            if (phone != null)
            {
                await phone.ShowMapAsync(map);
            }
        }

        private async Task ShowUpperWindowAsync()
        {
            string lines = UpperWindow;

            Displays.ShowUpperWindow(lines);

            if (phone != null)
            {
                await phone.ShowUpperWindowAsync(lines);
            }
        }

        private void NoteRoom()
        {
            if (session.Game.Location is ZLocation room)
            {
                speechText.AddHeading(room.Name);
            }

            foreach (PassedRoom passed in session.Game.RoomsPassed)
            {
                speechText.AddHeading(passed.Room.Name);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await session.DisposeAsync();
            await interpreter.DisposeAsync();
        }
    }
}
