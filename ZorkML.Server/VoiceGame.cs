using ZorkML.Voice;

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
        private readonly WhisperRecognizer recognizer;
        private readonly SpeechText speechText = new();

        // the phone, while there is one
        private PhoneLink? phone;

        // what the game printed for the line being handled
        private ZText printed = ZText.Empty;

        private ZText lastSaid;
        private bool hasBegun;

        private VoiceGame(GameSession session, string storyPath, WhisperRecognizer recognizer, Vocabulary vocabulary)
        {
            this.session = session;
            this.recognizer = recognizer;

            interpreter = new LineInterpreter(session.Game, storyPath, vocabulary);
            interpreter.Add(session.IntroText.Text);

            lastSaid = session.IntroText;

            Displays.Show(VoiceText.Game, lastSaid);
            Displays.ShowMap(Map);
            Displays.ShowUpperWindow(UpperWindow);

            session.Agent.CommandExecuted += (_, reply, _) =>
            {
                printed = printed.Append(reply.Trim()).Append("\n");

                // for each: a line can have commands for several rooms
                NoteRoom();
            };
            session.Agent.Notice += message => _ = TellAsync(message);
            session.Agent.FileProblem += message => _ = TellAsync(message);
        }

        /// <summary>The clients that only show the game.</summary>
        public Displays Displays { get; } = new();

        /// <summary>Another one each time a game is started.</summary>
        public string Id { get; } = $"{Guid.NewGuid()}";

        public bool IsFinished => session.Game.IsFinished;

        public string LogPath => session.LogPath;

        // the status line, and what else the game shows at the top
        private string UpperWindow => string.Join("\n", session.Game.UpperWindow);

        private MapSnapshot Map => session.Agent.Map.Snapshot(session.Game.Location);

        public static async Task<VoiceGame> StartAsync(string storyPath, LlamaServer server, WhisperRecognizer recognizer,
            Vocabulary vocabulary)
        {
            GameSession session = await GameSession.StartAsync(storyPath, server);

            return new VoiceGame(session, storyPath, recognizer, vocabulary);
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
            string heard = await recognizer.RecognizeAsync(utterance.Samples, interpreter.Prompt);

            return (heard, await interpreter.InterpretAsync(heard, session.Agent.IsOfferOpen));
        }

        /// <summary>Notes something that was heard, also if it's ignored: it's the only way to find out later what goes wrong.</summary>
        public void NoteHeard(string heard, SpokenLine line, Utterance utterance, string? whyIgnored)
        {
            string ignored = whyIgnored != null ? $", ignored: {whyIgnored}" : "";

            Console.WriteLine($"{DateTime.Now:HH:mm:ss} {line.Kind}: {(line.Text.Length > 0 ? line.Text : heard)}" +
                (line.Kind == SpokenKind.Command && !IsSame(heard, line.Text) ? $" (heard: {heard})" : "") + ignored);

            string overVoice = utterance.WhileSpeaking ? $", over the voice, level {utterance.Level:0.0000}" : "";

            session.Agent.Log($"HEARD: {heard} ({line.Kind}{overVoice}{ignored})");
        }

        /// <summary>Handles a line. The answer is still being read after this.</summary>
        public async Task HandleAsync(SpokenLine line)
        {
            if (line.Text.Length > 0)
            {
                await ShowAsync(VoiceText.Player, ZText.Plain(line.Text));
            }

            printed = ZText.Empty;

            string reply = await ActAsync(line);

            if (session.Game.WasRestored)
            {
                // the names from before, which the player still knows
                foreach (string earlier in session.Agent.HistoryTexts)
                {
                    interpreter.Add(earlier);
                }
            }

            interpreter.Add(printed.Text);

            NoteRoom();
            await ShowMapAsync();
            await ShowUpperWindowAsync();

            ZText text = printed.Append($"\n{reply}").Trim();

            if (text.Text.Length == 0)
            {
                return;
            }

            if (line.Kind is not (SpokenKind.Rejected or SpokenKind.Repeat))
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

            if (session.Game.InputMode == ZInputMode.Key)
            {
                // whatever was said: most games want Space
                printed = await session.Agent.SendKeyAsync(" ");

                return "";
            }

            // for half a command, the game's own question is all that's wanted, and not the model's idea of the rest
            string input = line.Kind == SpokenKind.Incomplete ? "!" + line.Text : line.Text;

            try
            {
                return await session.RespondAsync(input);
            }
            catch (HttpRequestException ex)
            {
                Console.WriteLine($"The model failed: {ex.Message}");

                return "The model isn't answering.";
            }
        }

        private static bool IsSame(string heard, string line) =>
            GameWords.SplitWords(heard).SequenceEqual(GameWords.SplitWords(line));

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
                speechText.AddRoom(room.Name);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await session.DisposeAsync();
            await interpreter.DisposeAsync();
        }
    }
}
