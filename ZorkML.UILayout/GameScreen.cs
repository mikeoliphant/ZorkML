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

        private readonly GameRunner runner;
        private readonly FittedTextBlock statusText;
        private readonly ConsoleView console;
        private readonly TextBox inputBox;
        private readonly CommandHistory history = new();

        private readonly UIColor gameColor;
        private readonly UIColor commandColor;
        private readonly UIColor playerColor;
        private readonly UIColor replyColor;
        private readonly UIColor infoColor;
        private readonly UIColor errorColor;

        public GameScreen(GameRunner runner)
        {
            this.runner = runner;

            UITheme theme = Layout.Current.Theme;

            gameColor = theme.Text;
            commandColor = theme.MutedText;
            playerColor = theme.Accent;
            replyColor = theme.Warning;
            infoColor = theme.MutedText;
            errorColor = new UIColor(255, 90, 90);

            HorizontalAlignment = EHorizontalAlignment.Stretch;
            VerticalAlignment = EVerticalAlignment.Stretch;
            BackgroundColor = theme.Background;

            statusText = new FittedTextBlock
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                RequestTextWidth = false,
                BackgroundColor = theme.Surface,
                Padding = new LayoutPadding(8, 4),
            };
            Children.Add(statusText);

            HorizontalStack middle = new()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Stretch,
            };
            Children.Add(middle);

            console = new ConsoleView { Margin = new LayoutPadding(8, 4) };
            middle.Children.Add(console);

            VerticalScrollBarWithArrows scrollBar = new();
            middle.Children.Add(scrollBar);
            console.SetScrollBar(scrollBar.ScrollBar);

            inputBox = new TextBox(500)
            {
                Margin = new LayoutPadding(4),
                EnterAction = SubmitInput,
            };
            Children.Add(inputBox);
        }

        public override void HandleInput(InputManager inputManager)
        {
            while (runner.TryTakeOutput(out OutputEntry entry))
            {
                console.AddText(entry.Text, ColorFor(entry.Kind));
            }

            UpdateStatus();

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
            string text = runner.Status?.ToString() ?? "";

            if (runner.IsBusy)
            {
                text = (text.Length > 0) ? $"{text}  -  {ThinkingText}" : ThinkingText;
            }

            // a stretched FittedTextBlock: a new text is redrawn, with nothing to lay out
            statusText.Text = text;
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
