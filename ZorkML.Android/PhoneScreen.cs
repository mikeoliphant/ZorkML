using UILayout;
using ZorkML.UILayout;
using ZorkML.Voice;

namespace ZorkML.Android
{
    /// <summary>
    /// The app's screen: what's going on at the top, the map and the story so far under it, and big buttons at the bottom for
    /// when talking won't do. The map is above the story, or beside it when the phone is held sideways. While the player types, the
    /// app has a text box in place of the buttons, and the map is hidden to make room for the keyboard.
    /// </summary>
    public class PhoneScreen : VerticalStack
    {
        // for a thumb, in the dark
        private const float BigButtonHeight = 64;

        // the strip between the map and the story, to drag with a finger
        private const float DividerSize = 24;

        // the map's part of the height, or of the width
        private const float MapShareAbove = 0.35f;
        private const float MapShareBeside = 0.45f;

        private readonly VoiceClient client;
        private readonly Func<string> getAddress;
        private readonly Action<VoiceSettings> setVoice;

        private readonly FittedTextBlock status;
        private readonly Func<bool, float?> getMapShare;
        private readonly Action<bool, float?> setMapShare;
        private readonly UpperWindowView upperWindow;
        private readonly TouchConsoleView console;
        private readonly MapView map;
        private readonly TextButton stopButton;
        private readonly HorizontalStack buttons;

        private SplitPanel split;
        private bool isMapBeside;

        // the last thing shown, if it's the game's
        private ZText? lastGameText;

        /// <param name="getAddress">The PC's address, or nothing if it isn't known yet.</param>
        /// <param name="askConnection">Asks for the PC's address, and what the device is for.</param>
        /// <param name="startTyping">Changes to typing.</param>
        /// <param name="setVoice">Remembers how to read, and changes to it.</param>
        /// <param name="getMapShare">How much of the room the player gave the map, or null if they left it: beside the story (true),
        /// or above it.</param>
        /// <param name="setMapShare">Remembers that.</param>
        public PhoneScreen(VoiceClient client, Func<string> getAddress, Action askConnection, Action startTyping,
            Action<VoiceSettings> setVoice, Func<bool, float?> getMapShare, Action<bool, float?> setMapShare)
        {
            this.getMapShare = getMapShare;
            this.setMapShare = setMapShare;

            this.client = client;
            this.getAddress = getAddress;
            this.setVoice = setVoice;

            Layout layout = Layout.Current;
            UITheme theme = layout.Theme;

            HorizontalAlignment = EHorizontalAlignment.Stretch;
            VerticalAlignment = EVerticalAlignment.Stretch;
            BackgroundColor = theme.Background;
            Padding = new LayoutPadding(12);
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

            top.Children.Add(new TextButton("Voice...", ShowVoiceDialog) { HorizontalAlignment = EHorizontalAlignment.Right });

            top.Children.Add(new TextButton("PC...", askConnection) { HorizontalAlignment = EHorizontalAlignment.Right });

            console = new TouchConsoleView
            {
                TextFont = layout.GetFont("GameFont"),
                PauseText = "Swipe up for more",
            };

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

            split = CreateSplit();
            Children.Add(split);

            buttons = new HorizontalStack
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                DesiredHeight = BigButtonHeight,
                ChildSpacing = 8,
            };
            Children.Add(buttons);

            stopButton = new TextButton("Stop", client.Stop)
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Stretch,
            };
            buttons.Children.Add(stopButton);

            TextToggleButton muteButton = new("Mute", "Mute")
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Stretch,
            };
            muteButton.ClickAction = () => client.IsMuted = muteButton.IsPressed;
            buttons.Children.Add(muteButton);

            buttons.Children.Add(new TextButton("Type", startTyping)
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Stretch,
            });

            if (getAddress().Length == 0)
            {
                console.AddText("Start ZorkML.Server on your PC with a game. If it isn't found, press \"PC...\", and enter the address it shows.",
                    theme.MutedText);
            }
        }

        /// <summary>Makes room for the app's text box and the keyboard, or takes it back.</summary>
        /// <param name="isTyping">Whether the text box is shown, in place of the buttons.</param>
        /// <param name="isKeyboardOpen">Whether the keyboard is, in place of the map.</param>
        public void SetTyping(bool isTyping, bool isKeyboardOpen)
        {
            if (buttons.Visible == !isTyping && map.Visible == !isKeyboardOpen)
            {
                return;
            }

            buttons.Visible = !isTyping;
            map.Visible = !isKeyboardOpen;

            UpdateContentLayout();
            split.UpdateContentLayout();
            InvalidateVisual();
        }

        private SplitPanel CreateSplit()
        {
            // reading goes from left to right, and from the map to the story below it
            SplitPanel panel = isMapBeside ? new HorizontalSplitPanel(console, map) : new VerticalSplitPanel(map, console);
            bool isBeside = isMapBeside;

            // the panel counts from the left, where the story is
            float? toPanel(float? share) => isBeside ? 1 - share : share;

            panel.DividerSize = DividerSize;
            panel.DefaultShare = toPanel(isBeside ? MapShareBeside : MapShareAbove);
            panel.Share = toPanel(getMapShare(isBeside));
            panel.ShareChanged = () => setMapShare(isBeside, toPanel(panel.Share));

            return panel;
        }

        /// <summary>Puts the map where there's room for it, when the phone was turned.</summary>
        private void PlaceMap()
        {
            bool isWide = LayoutBounds.Width > LayoutBounds.Height;

            // hidden, it's because of the keyboard, which can make any screen wide
            if (isWide == isMapBeside || !map.Visible)
            {
                return;
            }

            isMapBeside = isWide;

            int index = Children.IndexOf(split);

            split = CreateSplit();
            Children[index] = split;

            UpdateContentLayout();
            InvalidateVisual();
        }

        private void ShowVoiceDialog() => Layout.Current.ShowPopup(new VoiceDialog(client, setVoice));

        public override void HandleInput(InputManager inputManager)
        {
            base.HandleInput(inputManager);

            PlaceMap();

            while (client.TryTakeText(out (VoiceText Kind, ZText? Text) text))
            {
                if (text.Text == null)
                {
                    console.Clear();
                    lastGameText = null;

                    continue;
                }

                ShowText(text.Kind, text.Text);
            }

            console.ShowPrompt(client.IsWaitingForSpeech);

            map.SetMap(client.Map);

            // a change in its height moves everything below it
            if (upperWindow.SetLines(client.UpperWindow))
            {
                UpdateContentLayout();
                InvalidateVisual();
            }

            bool isSpeaking = client.IsSpeaking;

            stopButton.Enabled = isSpeaking;

            (string shown, UIColor color) = Describe(isSpeaking);

            if (status.Text != shown)
            {
                status.Text = shown;
                status.TextColor = color;

                UpdateContentLayout();
                InvalidateVisual();
            }
        }

        private (string Text, UIColor Color) Describe(bool isSpeaking)
        {
            UITheme theme = Layout.Current.Theme;

            if (!client.IsConnected)
            {
                return ConnectionProblem.Describe(client, getAddress());
            }

            if (client.IsTyping)
            {
                return !client.CanType ? ("To type, update ZorkML.Server on the PC", theme.Warning)
                     : client.State == VoiceState.Thinking ? ("Thinking...", theme.MutedText)
                     : client.WantsKey ? ("Press a key", theme.Text)
                     : ("Ready", theme.Text);
            }

            if (client.IsMuted)
            {
                return ("Muted", theme.Warning);
            }

            if (isSpeaking && client.State != VoiceState.Hearing)
            {
                return ("Say a command, or \"stop\"", theme.MutedText);
            }

            return client.State switch
            {
                VoiceState.Hearing => ("Hearing you", theme.Accent),
                VoiceState.Thinking => ("Thinking...", theme.MutedText),
                _ => ("Listening", theme.Text),
            };
        }

        private void ShowText(VoiceText kind, ZText text)
        {
            // the PC sends it again after a lost connection, for an app that has just started
            if (kind == VoiceText.Game && text.Text == lastGameText?.Text)
            {
                return;
            }

            lastGameText = kind == VoiceText.Game ? text : null;

            if (kind == VoiceText.Player)
            {
                // what came before has been heard: a long answer starts at the top
                console.MarkRead();
            }

            StoryText.Add(console, kind, text);
        }
    }
}
