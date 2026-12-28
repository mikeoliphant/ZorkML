using UILayout;
using ZorkML.UILayout;

namespace ZorkML.Android
{
    /// <summary>
    /// Playing on the phone itself, by typing: the bar, and the game's text and map. The app has a text box under this for the
    /// player's lines. Each frame it takes the <see cref="GameRunner"/>'s new output.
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
        public LocalScreen(PhoneBar bar, GameLibrary library, GameRunner? runner, Action gameEnded, bool isLightMode, Func<bool, float?> getMapShare,
            Action<bool, float?> setMapShare)
            : base(bar, getMapShare, setMapShare)
        {
            this.runner = runner;
            this.gameEnded = gameEnded;

            colors = GameColors.For(ThemeColors.Of(Layout.Current.Theme), isLightMode);

            if (runner == null)
            {
                StoryConsole.AddText(library.GetGames().Count > 0
                    ? "Choose a game at the top."
                    : "There are no games here yet. Press the magnifying glass at the top to find and download some, or the button beside it to add one that you have.",
                    colors.Info);
            }
        }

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
            AskForSave();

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

        /// <summary>Says at the end of the text if the game wants a key, or takes long.</summary>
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

            string tail = runner.IsFinished ? ""
                        : runner.WantsKey ? KeyText
                        : runner.IsBusy && DateTime.UtcNow - busySince > ShortWait ? ThinkingText
                        : "";

            if (tail == shownTail)
            {
                return;
            }

            shownTail = tail;

            StoryConsole.SetTail(tail.Length == 0 ? null : [new ConsoleSegment("\n" + tail, colors.Info)]);
        }

        /// <summary>Asks which file the game is to save to or to restore from, when it wants to know.</summary>
        private void AskForSave()
        {
            if (askingName is { IsCompleted: true })
            {
                string? name = askingName.IsCompletedSuccessfully ? askingName.Result : null;
                SaveQuestion asked = saveQuestion!;

                askingName = null;
                saveQuestion = null;

                Save(asked, name);
            }

            if (saveQuestion != null || !runner!.TryTakeSaveQuestion(out SaveQuestion? question))
            {
                return;
            }

            if (question.Request.IsSaving)
            {
                saveQuestion = question;

                askingName = Layout.Current.GetKeyboardInputAsync("Save as:", Path.GetFileNameWithoutExtension(question.Request.SuggestedName));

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
