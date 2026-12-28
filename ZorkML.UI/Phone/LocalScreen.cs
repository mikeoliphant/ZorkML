using UILayout;

namespace ZorkML.UI
{
    /// <summary>
    /// Playing on the device itself: the bar, and the game's text and map. The player types, and can talk if there's an
    /// <see cref="IGameVoice"/>: what's said is shown as if it had been typed. On a phone, the app has a text box under this for the
    /// player's lines. Each frame it takes the <see cref="GameRunner"/>'s new output.
    /// </summary>
    public class LocalScreen : StoryScreen
    {
        // a line takes less than this, mostly: nothing is said about it then
        private static readonly TimeSpan ShortWait = TimeSpan.FromMilliseconds(500);

        private readonly LocalGame game;
        private readonly GameRunner? runner;
        private readonly Action gameEnded;
        private readonly IGameVoice? voice;
        private readonly Func<SaveQuestion, bool> askForSave;

        // whether the runner can take speech
        private bool isSpeechEnabled;

        private DateTime busySince = DateTime.MaxValue;

        // the file name that the player is asked for, for a save
        private Task<string>? askingName;
        private SaveQuestion? saveQuestion;

        /// <param name="game">The game being played, if there is one. For another one, there's another screen.</param>
        /// <param name="gameEnded">Called when it's over.</param>
        /// <param name="voice">Reads and listens. Null if nothing does.</param>
        /// <param name="askForSave">Asks which file to save to or to restore from, in the system's way. False if it has none: then
        /// this asks.</param>
        public LocalScreen(GameBar bar, LocalGame game, Action gameEnded, GameColors colors, StoryOptions options, IGameVoice? voice,
            Func<SaveQuestion, bool> askForSave)
            : base(bar, colors, options)
        {
            this.game = game;
            this.gameEnded = gameEnded;
            this.voice = voice;
            this.askForSave = askForSave;

            runner = game.Runner;

            if (voice != null)
            {
                voice.Prompt = () => runner?.SpeechPrompt ?? "";
            }

            Map.RoomMoved = (room, dx, dy) =>
            {
                runner?.MoveRoom(room, dx, dy);
                ShowMap();
            };

            Map.RoomUnpinned = room =>
            {
                runner?.UnpinRoom(room);
                ShowMap();
            };

            if (runner == null)
            {
                Story.AddNote(game.Library.GetGames().Count > 0
                    ? "Choose a game at the top."
                    : "There are no games here yet. Press the magnifying glass at the top to find and download some, or to open one that you have.");
            }
        }

        protected override bool CanType => game.TakesInput;

        protected override bool WantsKey => game.WantsKey;

        protected override void SendLine(string line)
        {
            voice?.StopReading();

            game.Send(line);
        }

        protected override void SendKey(string key) => game.Send(key);

        private void ShowMap() => Map.SetMap(runner?.Map ?? MapSnapshot.Empty);

        public override void HandleInput(InputManager inputManager)
        {
            base.HandleInput(inputManager);

            UpdateVoice(inputManager);

            if (runner == null)
            {
                return;
            }

            Story.TakeOutput(runner, Prompt, entry =>
            {
                if (entry.Speech.Length > 0)
                {
                    voice?.Read(entry.Speech);
                }
            });

            ShowUpperWindow(runner.UpperWindow);
            ShowMap();

            ShowTail();
            AskForSave(inputManager);

            // once it has ended, it can be chosen again
            if (runner.IsFinished && Bar.Games.Shown != null)
            {
                Bar.Games.ShowGame(null);

                gameEnded();
            }
        }

        public override bool HandleTextInput(char c)
        {
            voice?.NoteTyping();

            return base.HandleTextInput(c);
        }

        /// <summary>Takes what the player said, and shows how it's going.</summary>
        private void UpdateVoice(InputManager inputManager)
        {
            if (voice == null)
            {
                return;
            }

            if (inputManager.WasPressed("Cancel"))
            {
                voice.StopReading();
            }

            while (voice.TryTakeMessage(out string? message))
            {
                AddNote($"({message})");
            }

            // they go off by themselves if something is missing
            Bar.IsReadingOn = voice.IsReading;
            Bar.IsListeningOn = voice.IsListening;

            if (!isSpeechEnabled && runner != null && voice.Vocabulary is Vocabulary vocabulary)
            {
                isSpeechEnabled = true;

                runner.EnableSpeech(vocabulary);
            }

            while (voice.TryTakeHeard(out HeardText? heard))
            {
                // without a game, it's for nobody
                runner?.SubmitSpeech(heard.Text, heard.WhileSpeaking, () =>
                {
                    // as entering a command does
                    voice.StopReading();

                    heard.Learn();
                });
            }
        }

        /// <summary>Says at the end of the text if the game wants a key, or takes long. Otherwise the prompt is there, if there is
        /// one.</summary>
        private void ShowTail()
        {
            if (!runner!.IsBusy)
            {
                busySince = DateTime.MaxValue;
            }
            else if (busySince == DateTime.MaxValue)
            {
                busySince = DateTime.UtcNow;
            }

            if (runner.IsFinished)
            {
                Story.ShowNoPrompt();
            }
            else if (runner.WantsKey)
            {
                Story.ShowKeyWanted();
            }
            else if (runner.IsBusy && DateTime.UtcNow - busySince > ShortWait)
            {
                Story.ShowThinking();
            }
            else if (voice is { IsHearing: true } && Prompt?.IsEmpty != false)
            {
                Story.ShowHearing();
            }
            else if (Prompt != null)
            {
                Story.ShowPrompt(Prompt);
            }
            else
            {
                Story.ShowNoPrompt();
            }
        }

        /// <summary>Asks which file the game is to save to or to restore from, when it wants to know.</summary>
        private void AskForSave(InputManager inputManager)
        {
            if (askingName is { IsCompleted: true })
            {
                string? name = askingName.IsCompletedSuccessfully ? askingName.Result : null;
                SaveQuestion asked = saveQuestion!;

                askingName = null;
                saveQuestion = null;

                Save(asked, name);
            }

            // Not while Enter is still down from the command: a dialog would take it for its own
            if (saveQuestion != null || inputManager.IsKeyDown(InputKey.Enter) || !runner!.TryTakeSaveQuestion(out SaveQuestion? question))
            {
                return;
            }

            if (askForSave(question))
            {
                return;
            }

            if (question.Request.IsSaving)
            {
                string suggested = Path.GetFileNameWithoutExtension(question.Request.SuggestedName);

                if (Prompt != null)
                {
                    Layout.Current.ShowPopup(new TextDialog("Save as:", suggested, name => Save(question, name)));

                    return;
                }

                saveQuestion = question;

                askingName = Layout.Current.GetKeyboardInputAsync("Save as:", suggested);

                return;
            }

            Layout.Current.ShowPopup(new RestoreDialog(question));
        }

        private static void Save(SaveQuestion question, string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                question.Answer(null);

                return;
            }

            string path = Path.Combine(question.Request.Folder, FileNames.MakeSafe(name.Trim()) + SaveFile.Extension);

            if (!File.Exists(path))
            {
                question.Answer(path);

                return;
            }

            TextBlock message = new("There is a save with that name already.");

            Layout.Current.ShowPopup(new InputDialog(message,
                new DialogInput { Text = "Replace It", CloseOnInput = true, Action = () => question.Answer(path) },
                new DialogInput { Text = "Cancel", CloseOnInput = true, IsPrimary = true, IsCancel = true, Action = () => question.Answer(null) }));
        }
    }
}
