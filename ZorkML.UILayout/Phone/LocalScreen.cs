using UILayout;

namespace ZorkML.UILayout
{
    /// <summary>
    /// Playing on the device itself, by typing: the bar, and the game's text and map. On a phone, the app has a text box under this
    /// for the player's lines. Each frame it takes the <see cref="GameRunner"/>'s new output.
    /// </summary>
    public class LocalScreen : StoryScreen
    {
        private const string KeyText = "Press a key";
        private const string ThinkingText = "...";

        // a line takes less than this, mostly: nothing is said about it then
        private static readonly TimeSpan ShortWait = TimeSpan.FromMilliseconds(500);

        private readonly GameRunner? runner;
        private readonly Action gameEnded;
        private readonly GameColors colors;

        private DateTime busySince = DateTime.MaxValue;
        private string shownTail = "";

        // the file name that the player is asked for, for a save
        private Task<string>? askingName;
        private SaveQuestion? saveQuestion;

        /// <param name="runner">The game being played, or null for none.</param>
        /// <param name="gameEnded">Called when it's over.</param>
        public LocalScreen(PhoneBar bar, GameLibrary library, GameRunner? runner, Action gameEnded, bool isLight, bool isTypedInto, Func<bool, float?> getMapShare,
            Action<bool, float?> setMapShare)
            : base(bar, isTypedInto, getMapShare, setMapShare)
        {
            this.runner = runner;
            this.gameEnded = gameEnded;

            colors = GameColors.For(ThemeColors.Of(Layout.Current.Theme), isLight);

            if (runner == null)
            {
                StoryConsole.AddText(library.GetGames().Count > 0
                    ? "Choose a game at the top."
                    : "There are no games here yet. Press the magnifying glass at the top to find and download some, or to open one that you have.",
                    colors.Info);
            }
        }

        protected override bool CanType => runner is { IsBusy: false, IsFinished: false };

        protected override bool WantsKey => runner is { WantsKey: true };

        protected override void SendLine(string line) => runner!.Submit(line);

        protected override void SendKey(string key) => runner!.Submit(key);

        public override void HandleInput(InputManager inputManager)
        {
            base.HandleInput(inputManager);

            if (runner == null)
            {
                return;
            }

            if (runner.TryTakeEarlier(out IReadOnlyList<OutputEntry>? earlier))
            {
                foreach (OutputEntry entry in earlier)
                {
                    Show(entry);
                }

                // the player has seen all of it
                StoryConsole.MarkRead();
                StoryConsole.ScrollToEnd();
            }

            while (runner.TryTakeOutput(out OutputEntry entry))
            {
                if (entry.Kind == OutputKind.Player)
                {
                    // what came before has been read: a long answer starts at the top
                    StoryConsole.MarkRead();
                    StoryConsole.ScrollToEnd();
                }

                Show(entry);
            }

            ShowUpperWindow(runner.UpperWindow);
            Map.SetMap(runner.Map);

            ShowTail();
            AskForSave(inputManager);

            // once it has ended, it can be chosen again
            if (runner.IsFinished && Bar.Games.Shown != null)
            {
                Bar.Games.ShowGame(null);

                gameEnded();
            }
        }

        private void Show(OutputEntry entry)
        {
            if (entry.Kind == OutputKind.Player)
            {
                StoryConsole.AddText($"\n> {entry.Text}", colors.Player);

                return;
            }

            UIColor color = entry.Kind switch
            {
                OutputKind.Game => colors.Game,
                OutputKind.Error => colors.Error,
                _ => colors.Info,
            };

            // bold is shown by color alone, as in the window
            StoryConsole.AddText(entry.Text.Runs.Select(run => new ConsoleSegment(entry.Text.Text.Substring(run.Start, run.Length),
                run.Style.HasFlag(ZTextStyle.Bold) ? colors.Heading : color)));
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

            string tail = "";
            int cursor = -1;
            UIColor color = colors.Info;

            string message = runner.IsFinished ? ""
                        : runner.WantsKey ? KeyText
                        : runner.IsBusy && DateTime.UtcNow - busySince > ShortWait ? ThinkingText
                        : "";

            if (message.Length > 0)
            {
                tail = "\n" + message;
            }
            else if (Prompt != null && !runner.IsFinished)
            {
                tail = "\n" + Prompt.Text;
                cursor = 1 + Prompt.Cursor;
                color = colors.Player;
            }

            string shown = $"{tail}|{cursor}";

            if (shown == shownTail)
            {
                return;
            }

            shownTail = shown;

            StoryConsole.SetTail(tail.Length == 0 ? null : [new ConsoleSegment(tail, color)], cursor);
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
