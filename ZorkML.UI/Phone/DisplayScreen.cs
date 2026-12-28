using UILayout;
using ZorkML.Remote;

namespace ZorkML.UI
{
    /// <summary>
    /// The screen of a device that only shows the game, such as a TV: the text, and the map beside it. It works without
    /// being touched, and with a remote control: up and down scroll the text.
    /// </summary>
    public class DisplayScreen : VerticalStack
    {
        // the text's part of the width
        private const float TextShare = 0.45f;

        // TVs may cut off the edges of the picture
        private const float TvSideMargin = 48;
        private const float TvTopMargin = 27;

        private const float PageMargin = 12;

        private readonly VoiceClient client;
        private readonly Func<string> getAddress;

        private readonly FittedTextBlock status;
        private readonly UpperWindowView upperWindow;
        private readonly ConsoleView console;
        private readonly GameText story;
        private readonly MapView map;

        /// <param name="isTv">Whether it's a TV, with a remote control and no touch.</param>
        /// <param name="getAddress">The PC's address, or nothing if it isn't known yet.</param>
        /// <param name="askConnection">Asks for the PC's address, and what the device is for.</param>
        public DisplayScreen(VoiceClient client, GameColors colors, bool isTv, Func<string> getAddress, Action askConnection)
        {
            this.client = client;
            this.getAddress = getAddress;

            Layout layout = Layout.Current;
            UITheme theme = layout.Theme;

            HorizontalAlignment = EHorizontalAlignment.Stretch;
            VerticalAlignment = EVerticalAlignment.Stretch;
            BackgroundColor = theme.Background;
            Padding = isTv ? new LayoutPadding(TvSideMargin, TvTopMargin) : new LayoutPadding(PageMargin);
            ChildSpacing = 8;

            HorizontalStack top = new()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                ChildSpacing = 8,
            };
            Children.Add(top);

            status = new FittedTextBlock
            {
                RequestTextWidth = false,
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Center,
            };
            top.Children.Add(status);

            // a remote control can't get to it: its OK button does the same
            if (isTv)
            {
                top.Children.Add(new TextBlock("OK: PC's address")
                {
                    TextColor = theme.MutedText,
                    HorizontalAlignment = EHorizontalAlignment.Right,
                    VerticalAlignment = EVerticalAlignment.Center,
                });
            }
            else
            {
                top.Children.Add(new TextButton("PC...", askConnection) { HorizontalAlignment = EHorizontalAlignment.Right });
            }

            console = new ConsoleView
            {
                ScrollsByDragging = true,
                TextFont = layout.GetFont("GameFont"),
                PausesForUnread = false,
            };

            story = new GameText(console, colors);

            map = new MapView();

            // the game's status line; hidden while there's none
            upperWindow = new UpperWindowView(layout.GetFont("MonoFont"), layout.GetFont("SmallMonoFont"))
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                Padding = new LayoutPadding(8, 4),
                BackgroundColor = theme.Surface,
                Visible = false,
            };
            Children.Add(upperWindow);

            // nothing can drag it on a TV
            Children.Add(new HorizontalSplitPanel(console, map) { DefaultShare = TextShare, ShowGrip = !isTv });

            if (getAddress().Length == 0)
            {
                console.AddText("Start ZorkML.Server on your PC with a game. If it isn't found, press " + (isTv ? "OK" : "\"PC...\"") +
                    ", and enter the address it shows.", theme.MutedText);
            }
        }

        public override void HandleInput(InputManager inputManager)
        {
            base.HandleInput(inputManager);

            while (client.TryTakeText(out (VoiceText Kind, ZText? Text) text))
            {
                if (text.Text == null)
                {
                    console.Clear();

                    continue;
                }

                story.Add(PhoneScreen.KindOf(text.Kind), text.Text);

                console.ScrollToEnd();
            }

            story.ShowPrompt(client.IsWaitingForSpeech);

            map.SetMap(client.Map);

            // a change in its height moves everything below it
            if (upperWindow.SetLines(client.UpperWindow))
            {
                UpdateContentLayout();
                InvalidateVisual();
            }

            if (inputManager.WasPressed("NavUp"))
            {
                console.ScrollBackward();
            }
            else if (inputManager.WasPressed("NavDown"))
            {
                console.ScrollForward();
            }

            ShowStatus();
        }

        private void ShowStatus()
        {
            UITheme theme = Layout.Current.Theme;

            (string shown, UIColor color) = client.IsConnected ? ("Connected", theme.MutedText)
                                          : ConnectionProblem.Describe(client, getAddress());

            if (status.Text == shown)
            {
                return;
            }

            status.Text = shown;
            status.TextColor = color;

            UpdateContentLayout();
            InvalidateVisual();
        }
    }
}
