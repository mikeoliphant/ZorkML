using UILayout;

namespace ZorkML.UILayout
{
    /// <summary>
    /// The window's contents: the game's status line and upper window at the top, and the game's text in a
    /// <see cref="ConsoleView"/>, which ends with a "> " prompt to type at, as in a traditional console, with the map
    /// beside it. Each frame it takes the <see cref="GameRunner"/>'s new output.
    /// </summary>
    /// <remarks>
    /// Typed text comes here (<see cref="HandleTextInput"/>): nothing in the window takes the keyboard focus, so the
    /// layout gives it to the root. The line being typed is the console's tail; while the game or the model is busy,
    /// or the game wants a single key, the tail says so instead. When there's more new text than fits, the console
    /// pauses at each screenful, and the next key only continues.
    /// </remarks>
    public class GameScreen : VerticalStack
    {
        private const string Prompt = "> ";
        private const string ThinkingText = "Thinking...";
        private const string KeyText = "Press a key";

        // the console's part of the width, until the divider is dragged
        private const float ConsoleShare = 0.6f;

        private readonly GameRunner runner;
        private readonly UpperWindowView upperWindow;
        private readonly ConsoleView console;
        private readonly MapView map;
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

        // the line being typed, and where in it the cursor is
        private string input = "";
        private int cursor;

        // what the console's tail shows, so it's set only when that changes
        private string? shownTail;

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

            HorizontalStack top = new()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                BackgroundColor = theme.Surface,
            };
            Children.Add(top);

            // the game's status line and upper window, at the top as in any interpreter; hidden while there's none
            upperWindow = new UpperWindowView(layout.GetFont("MonoFont"))
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Center,
                Padding = new LayoutPadding(8, 4),
                Visible = false,
            };
            top.Children.Add(upperWindow);

            TextToggleButton mapButton = new("Map", "Map")
            {
                HorizontalAlignment = EHorizontalAlignment.Right,
                VerticalAlignment = EVerticalAlignment.Center,
                Margin = new LayoutPadding(4, 2),
                ToolTip = "Show or hide the map of where you've been",
            };
            mapButton.SetPressed(true);
            top.Children.Add(mapButton);

            HorizontalStack middle = new()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Stretch,
            };

            map = new MapView
            {
                RoomMoved = (room, dx, dy) =>
                {
                    runner.MoveRoom(room, dx, dy);
                    map!.SetMap(runner.Map);
                },
                RoomUnpinned = room =>
                {
                    runner.UnpinRoom(room);
                    map!.SetMap(runner.Map);
                },
            };

            HorizontalSplitPanel split = new(middle, map)
            {
                DefaultShare = ConsoleShare,
                MinFirstSize = 300,
                MinSecondSize = 150,
            };
            Children.Add(split);

            mapButton.ClickAction = () =>
            {
                map.Visible = mapButton.IsPressed;

                split.UpdateContentLayout();
                split.InvalidateVisual();
            };

            console = new ConsoleView
            {
                Margin = new LayoutPadding(8, 4),
                TextFont = gameFont,
                CursorColor = playerColor,
            };
            middle.Children.Add(console);

            VerticalScrollBarWithArrows scrollBar = new();
            middle.Children.Add(scrollBar);
            console.SetScrollBar(scrollBar.ScrollBar);
        }

        public override void HandleInput(InputManager inputManager)
        {
            while (runner.TryTakeOutput(out OutputEntry entry))
            {
                ShowOutput(entry);
            }

            // a change in its height moves everything below it
            if (upperWindow.SetLines(runner.UpperWindow))
            {
                Layout.Current.UpdateLayout();
            }

            map.SetMap(runner.Map);

            HandleEditingKeys(inputManager);

            base.HandleInput(inputManager);

            UpdateTail();
        }

        public override bool HandleTextInput(char c)
        {
            // control characters (backspace, enter and so on) come as keys, in HandleEditingKeys
            if (char.IsControl(c))
            {
                return true;
            }

            // first, whatever the game is doing: its last text can be long too
            if (console.IsPaused)
            {
                console.Continue();

                return true;
            }

            if (runner.IsFinished || runner.IsBusy)
            {
                return true;
            }

            // a single key goes at once
            if (runner.WantsKey)
            {
                console.MarkRead();

                runner.Submit(c.ToString());

                return true;
            }

            if (!gameFont.HasGlyph(c))
            {
                return true;
            }

            input = input.Insert(cursor, c.ToString());
            cursor++;

            console.MarkRead();
            console.ScrollToEnd();

            return true;
        }

        // Editing the line at the prompt: the cursor keys, Home and End, Backspace and Delete, Up and Down for the
        // lines entered before, and Enter. Home and End come first: on a Mac they're also Cmd with Left and Right
        private void HandleEditingKeys(InputManager inputManager)
        {
            if (console.IsPaused)
            {
                // Enter (others come as text)
                if (inputManager.WasPressed("TextEnter"))
                {
                    console.Continue();
                }

                return;
            }

            if (runner.IsFinished || runner.IsBusy)
            {
                return;
            }

            if (runner.WantsKey)
            {
                // Enter as the key (others come as text)
                if (inputManager.WasPressed("TextEnter"))
                {
                    console.MarkRead();

                    runner.Submit("");
                }

                return;
            }

            if (inputManager.WasPressed("TextEnter"))
            {
                SubmitInput();
            }
            else if (inputManager.WasPressed("TextHome"))
            {
                cursor = 0;
            }
            else if (inputManager.WasPressed("TextEnd"))
            {
                cursor = input.Length;
            }
            else if (inputManager.WasPressed("TextLeft"))
            {
                cursor = Math.Max(0, cursor - 1);
            }
            else if (inputManager.WasPressed("TextRight"))
            {
                cursor = Math.Min(input.Length, cursor + 1);
            }
            else if (inputManager.WasPressed("TextDelete"))
            {
                if (cursor > 0)
                {
                    input = input.Remove(cursor - 1, 1);
                    cursor--;
                }
            }
            else if (inputManager.WasPressed("TextDeleteForward"))
            {
                if (cursor < input.Length)
                {
                    input = input.Remove(cursor, 1);
                }
            }
            else if (inputManager.WasPressed("NavUp"))
            {
                SetInput(history.Previous(input));
            }
            else if (inputManager.WasPressed("NavDown"))
            {
                SetInput(history.Next());
            }
        }

        private void SetInput(string? text)
        {
            if (text == null)
            {
                return;
            }

            input = text;
            cursor = text.Length;

            console.MarkRead();
            console.ScrollToEnd();
        }

        private void SubmitInput()
        {
            string line = input.Trim();

            input = "";
            cursor = 0;

            console.ScrollToEnd();

            if (line.Length == 0)
            {
                return;
            }

            history.Add(line);

            // what was typed stays as it was shown, prompt and all
            console.AddText("", gameColor);

            // a long answer pauses with what was typed at the top
            console.MarkRead();
            console.AddText(Prompt + line, playerColor);

            runner.Submit(line);
        }

        /// <summary>
        /// The console's last line, after a blank one: the prompt with what's being typed, or what the game is doing
        /// instead ("Thinking...", "Press a key"); nothing once the game has ended.
        /// </summary>
        private void UpdateTail()
        {
            string? text = null;
            int at = -1;
            UIColor color = playerColor;

            if (runner.IsFinished)
            {
                text = null;
            }
            else if (runner.IsBusy || runner.WantsKey)
            {
                text = "\n" + (runner.IsBusy ? ThinkingText : KeyText);
                color = infoColor;
            }
            else
            {
                text = "\n" + Prompt + input;
                at = 1 + Prompt.Length + cursor;
            }

            string shown = $"{text}|{at}";

            if (shown == shownTail)
            {
                return;
            }

            shownTail = shown;

            console.SetTail(text == null ? null : [new ConsoleSegment(text, color)], at);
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
