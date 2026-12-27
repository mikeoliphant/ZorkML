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
        private string printed = "";

        private string lastSaid;
        private bool isOfferOpen;
        private bool hasBegun;

        private VoiceGame(GameSession session, string storyPath, WhisperRecognizer recognizer, Vocabulary vocabulary)
        {
            this.session = session;
            this.recognizer = recognizer;

            interpreter = new LineInterpreter(session.Game, storyPath, vocabulary);
            interpreter.Add(session.IntroText.Text);

            lastSaid = session.IntroText.Text;

            session.Agent.CommandExecuted += (_, reply, _) =>
            {
                printed += reply.Text.Trim() + "\n";

                // for each: a line can have commands for several rooms
                NoteRoom();
            };
            session.Agent.Notice += message => _ = TellAsync(message);
            session.Agent.FileProblem += message => _ = TellAsync(message);
        }

        public bool IsFinished => session.Game.IsFinished;

        public string LogPath => session.LogPath;

        public static async Task<VoiceGame> StartAsync(string storyPath, string? modelName, WhisperRecognizer recognizer,
            Vocabulary vocabulary)
        {
            GameSession session = await GameSession.StartAsync(storyPath, modelName);

            // now, so that the first question doesn't have to wait for it
            _ = session.LoadModelAsync();

            return new VoiceGame(session, storyPath, recognizer, vocabulary);
        }

        /// <summary>A phone has connected: it's told where the game is.</summary>
        public async Task WelcomeAsync(PhoneLink phone)
        {
            this.phone = phone;

            await phone.ShowAsync(VoiceText.Game, lastSaid);

            // read only once: after a lost connection, the player knows where they were
            NoteRoom();

            string welcome = hasBegun ? "Ready." : speechText.Format(lastSaid);

            hasBegun = true;

            await phone.SayAsync(welcome);
        }

        /// <summary>Handles something that was heard, up to the end of saying the answer.</summary>
        /// <returns>What it was taken for.</returns>
        public async Task<SpokenLine> HandleAsync(Utterance utterance)
        {
            string heard = await recognizer.RecognizeAsync(utterance.Samples, interpreter.Prompt);

            SpokenLine line = await interpreter.InterpretAsync(heard, isOfferOpen);

            Console.WriteLine($"{DateTime.Now:HH:mm:ss} {line.Kind}: {(line.Text.Length > 0 ? line.Text : heard)}" +
                (line.Kind == SpokenKind.Command && !IsSame(heard, line.Text) ? $" (heard: {heard})" : ""));

            // also what was rejected: it's the only way to find out later what goes wrong
            session.Agent.Log($"HEARD: {heard} ({line.Kind})");

            if (line.Text.Length > 0 && phone != null)
            {
                await phone.ShowAsync(VoiceText.Player, line.Text);
            }

            printed = "";

            string reply = await ActAsync(line);

            if (session.Game.WasRestored)
            {
                // the names from before, which the player still knows
                foreach (string earlier in session.Agent.HistoryTexts)
                {
                    interpreter.Add(earlier);
                }
            }

            interpreter.Add(printed);

            NoteRoom();

            string text = $"{printed}\n{reply}".Trim();

            if (text.Length == 0)
            {
                return line;
            }

            if (line.Kind is not (SpokenKind.Rejected or SpokenKind.Repeat))
            {
                lastSaid = text;
            }

            if (phone != null)
            {
                if (printed.Length > 0)
                {
                    await phone.ShowAsync(VoiceText.Game, printed.Trim());
                }

                if (reply.Length > 0)
                {
                    await phone.ShowAsync(VoiceText.Reply, reply);
                }

                await phone.SayAsync(speechText.Format(text));
            }

            return line;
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
                    return lastSaid;
            }

            if (session.Game.InputMode == ZInputMode.Key)
            {
                // whatever was said: most games want Space
                printed = (await session.Agent.SendKeyAsync(" ")).Text;

                return "";
            }

            // silence would seem broken
            bool isForModel = line.Kind is SpokenKind.Question or SpokenKind.Unclear;
            Task filler = (isForModel && phone != null) ? phone.SayAsync("Let me think.") : Task.CompletedTask;

            // for half a command, the game's own question is all that's wanted, and not the model's idea of the rest
            string input = line.Kind == SpokenKind.Incomplete ? "!" + line.Text : line.Text;

            string reply;

            try
            {
                reply = await session.RespondAsync(input);
            }
            catch (HttpRequestException ex)
            {
                Console.WriteLine($"The model failed: {ex.Message}");

                reply = "The model isn't answering.";
            }

            await filler;

            isOfferOpen = LineInterpreter.IsOffer(reply);

            return reply;
        }

        private static bool IsSame(string heard, string line) =>
            GameWords.SplitWords(heard).SequenceEqual(GameWords.SplitWords(line));

        /// <summary>Something for the player that isn't an answer.</summary>
        private async Task TellAsync(string message)
        {
            if (phone == null)
            {
                return;
            }

            await phone.ShowAsync(VoiceText.Info, message);

            await phone.SayAsync(speechText.Format(message));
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
