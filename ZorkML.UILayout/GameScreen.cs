using UILayout;

namespace ZorkML.UILayout
{
    /// <summary>
    /// The window's contents: the status line at the top, the game's text in a <see cref="ConsoleView"/>, and a box
    /// to type in at the bottom. Each frame it takes the <see cref="GameRunner"/>'s new output.
    /// </summary>
    public class GameScreen : VerticalStack
    {
        private const string ThinkingText = "Thinking...";
        private const string KeyText = "Press a key";

        private readonly GameRunner runner;
        private readonly FittedTextBlock statusText;
        private readonly UpperWindowView upperWindow;
        private readonly ConsoleView console;
        private readonly TextBox inputBox;
        private readonly CommandHistory history = new();

        private readonly UIColor gameColor;
        private readonly UIColor headingColor;
        private readonly UIColor commandColor;
        private readonly UIColor playerColor;
        private readonly UIColor replyColor;
        private readonly UIColor infoColor;
        private readonly UIColor errorColor;

        // the game text's fonts (Inter regular and italic, from our image sheets; see the project file)
        private readonly UIFont gameFont;
        private readonly UIFont italicFont;

        public GameScreen(GameRunner runner)
        {
            this.runner = runner;

            Layout layout = Layout.Current;
            UITheme theme = layout.Theme;

            gameFont = layout.GetFont("GameFont");
            italicFont = layout.GetFont("GameFontItalic");

            gameColor = theme.Text;
            headingColor = new UIColor(110, 205, 170);
            commandColor = theme.MutedText;
            playerColor = theme.Accent;
            replyColor = theme.Warning;
            infoColor = theme.MutedText;
            errorColor = new UIColor(255, 90, 90);

            HorizontalAlignment = EHorizontalAlignment.Stretch;
            VerticalAlignment = EVerticalAlignment.Stretch;
            BackgroundColor = theme.Background;

            // the game's status line and upper window, at the top as in any interpreter; hidden while there's none
            upperWindow = new UpperWindowView(layout.GetFont("MonoFont"))
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                BackgroundColor = theme.Surface,
                Padding = new LayoutPadding(8, 4),
                Visible = false,
            };
            Children.Add(upperWindow);

            HorizontalStack middle = new()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Stretch,
            };
            Children.Add(middle);

            console = new ConsoleView { Margin = new LayoutPadding(8, 4), TextFont = gameFont };
            middle.Children.Add(console);

            VerticalScrollBarWithArrows scrollBar = new();
            middle.Children.Add(scrollBar);
            console.SetScrollBar(scrollBar.ScrollBar);

            HorizontalStack bottom = new() { HorizontalAlignment = EHorizontalAlignment.Stretch };
            Children.Add(bottom);

            // in the game's font, as what's typed shows in the console
            inputBox = new TextBox(500)
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                Margin = new LayoutPadding(4),
                EnterAction = SubmitInput,
                TextFont = gameFont,
            };
            bottom.Children.Add(inputBox);

            // what the game is doing ("Thinking...", "Press a key"), beside where you type; a fixed width, so that a
            // new text is only redrawn
            gameFont.MeasureString(ThinkingText, out float statusWidth, out _);

            statusText = new FittedTextBlock
            {
                VerticalAlignment = EVerticalAlignment.Center,
                RequestTextWidth = false,
                DesiredWidth = statusWidth + 16,
                Margin = new LayoutPadding(4, 0, 8, 0),
                TextColor = theme.MutedText,
                TextFont = gameFont,
            };
            bottom.Children.Add(statusText);
        }

        public override void HandleInput(InputManager inputManager)
        {
            while (runner.TryTakeOutput(out OutputEntry entry))
            {
                ShowOutput(entry);
            }

            UpdateStatus();

            // a change in its height moves everything below it
            if (upperWindow.SetLines(runner.UpperWindow))
            {
                Layout.Current.UpdateLayout();
            }

            // the box is the only place to type: keep the focus there, also after a click elsewhere
            if (!inputBox.HasFocus && !runner.IsFinished)
            {
                inputBox.Focus();
            }

            if (inputBox.HasFocus)
            {
                HandleHistoryKeys(inputManager);
            }

            base.HandleInput(inputManager);

            SendTypedKey();
        }

        // When the game waits for a key, the first character typed goes at once, with no Enter needed (Enter alone
        // is sent by SubmitInput).
        private void SendTypedKey()
        {
            if (!runner.WantsKey || runner.IsBusy)
            {
                return;
            }

            string text = inputBox.GetText();

            if (text.Length == 0)
            {
                return;
            }

            inputBox.SetText("");

            runner.Submit(text[..1]);
        }

        // Up and down step through the lines entered before (the text box itself doesn't use them)
        private void HandleHistoryKeys(InputManager inputManager)
        {
            string? text = null;

            if (inputManager.WasPressed("UpArrow"))
            {
                text = history.Previous(inputBox.GetText());
            }
            else if (inputManager.WasPressed("DownArrow"))
            {
                text = history.Next();
            }

            if (text != null)
            {
                inputBox.SetText(text);
            }
        }

        private void SubmitInput()
        {
            string line = inputBox.GetText().Trim();

            inputBox.SetText("");
            inputBox.Focus();

            // Enter when the game waits for a key (any other key is sent as it's typed)
            if (runner.WantsKey && !runner.IsBusy)
            {
                runner.Submit("");

                return;
            }

            if (line.Length == 0 || runner.IsFinished)
            {
                return;
            }

            history.Add(line);

            console.AddText("", gameColor);
            console.AddText(line, playerColor);

            runner.Submit(line);
        }

        private void UpdateStatus()
        {
            // (the game's own status, room, score and so on, is in the upper window)
            statusText.Text = runner.IsBusy ? ThinkingText : runner.WantsKey ? KeyText : "";
        }

        /// <summary>
        /// Adds output to the console: in its kind's colour, with the game's bold text (such as room headings) in the
        /// heading colour, and its italic text in the italic font.
        /// </summary>
        private void ShowOutput(OutputEntry entry)
        {
            UIColor color = ColorFor(entry.Kind);
            ZText text = entry.Text;

            if (text.Runs.Count == 0)
            {
                console.AddText(text.Text, color);

                return;
            }

            List<ConsoleSegment> segments = new(text.Runs.Count);

            foreach (ZTextRun run in text.Runs)
            {
                bool isBold = (run.Style & ZTextStyle.Bold) != 0;
                bool isItalic = (run.Style & ZTextStyle.Italic) != 0;

                // bold (room headings, mostly) is shown by colour alone; bold and italic, as italic in that colour
                UIFont font = isItalic ? italicFont : gameFont;

                segments.Add(new ConsoleSegment(text.Text.Substring(run.Start, run.Length),
                    isBold ? headingColor : color, font));
            }

            console.AddText(segments);
        }

        private UIColor ColorFor(OutputKind kind) => kind switch
        {
            OutputKind.Game => gameColor,
            OutputKind.Command => commandColor,
            OutputKind.Reply => replyColor,
            OutputKind.Error => errorColor,
            _ => infoColor,
        };
    }
}
