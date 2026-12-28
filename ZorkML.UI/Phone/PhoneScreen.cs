using UILayout;
using ZorkML.Remote;

namespace ZorkML.UI
{
    /// <summary>
    /// Playing from the PC: what's going on under the bar, then the map and the story so far, and big buttons at the bottom for
    /// when talking won't do. While the player types, the app has a text box in place of the buttons.
    /// </summary>
    public class PhoneScreen : StoryScreen
    {
        // for a thumb, in the dark
        private const float BigButtonHeight = 64;

        private readonly VoiceClient client;
        private readonly Func<string> getAddress;
        private readonly Action<VoiceSettings> setVoice;

        private readonly FittedTextBlock status;
        private readonly TextButton stopButton;
        private readonly HorizontalStack buttons;

        // the last thing shown, if it's the game's
        private ZText? lastGameText;

        /// <param name="getAddress">The PC's address, or nothing if it isn't known yet.</param>
        /// <param name="askConnection">Asks for the PC's address, and what the device is for.</param>
        /// <param name="startTyping">Changes to typing.</param>
        /// <param name="setVoice">Remembers how to read, and changes to it.</param>
        /// <param name="canTalk">Whether the device can listen and speak: otherwise the player only types.</param>
        public PhoneScreen(GameBar bar, VoiceClient client, GameColors colors, Func<string> getAddress, Action askConnection, Action startTyping,
            Action<VoiceSettings> setVoice, bool canTalk, bool isTypedInto, Func<bool, float?> getMapShare, Action<bool, float?> setMapShare)
            : base(bar, colors, isTypedInto, getMapShare, setMapShare)
        {
            this.client = client;
            this.getAddress = getAddress;
            this.setVoice = setVoice;

            HorizontalStack top = new()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                ChildSpacing = 8,
            };
            Children.Insert(1, top);

            status = new FittedTextBlock
            {
                RequestTextWidth = false,
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Center,
            };
            top.Children.Add(status);

            if (canTalk)
            {
                top.Children.Add(new TextButton("Voice...", ShowVoiceDialog) { HorizontalAlignment = EHorizontalAlignment.Right });
            }

            top.Children.Add(new TextButton("PC...", askConnection) { HorizontalAlignment = EHorizontalAlignment.Right });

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
                StoryConsole.AddText("Start ZorkML.Server on your PC with a game. If it isn't found, press \"PC...\", and enter the address it shows.",
                    Layout.Current.Theme.MutedText);
            }
        }

        /// <summary>Makes room for the app's text box, which is there in place of the buttons, or takes it back.</summary>
        public void SetTyping(bool isTyping)
        {
            if (buttons.Visible == !isTyping)
            {
                return;
            }

            buttons.Visible = !isTyping;

            UpdateContentLayout();
            InvalidateVisual();
        }

        protected override bool CanType => client.IsConnected && client.CanType && client.State != VoiceState.Thinking;

        protected override bool WantsKey => client.WantsKey;

        protected override void SendLine(string line) => client.SendLine(line);

        protected override void SendKey(string key) => client.SendKey(key);

        private void ShowVoiceDialog() => Layout.Current.ShowPopup(new VoiceDialog(client, setVoice));

        public override void HandleInput(InputManager inputManager)
        {
            base.HandleInput(inputManager);

            while (client.TryTakeText(out (VoiceText Kind, ZText? Text) text))
            {
                if (text.Text == null)
                {
                    StoryConsole.Clear();
                    lastGameText = null;

                    continue;
                }

                ShowText(text.Kind, text.Text);
            }

            if (Prompt != null && CanType && !WantsKey)
            {
                Story.ShowPrompt(Prompt);
            }
            else
            {
                Story.ShowPrompt(client.IsWaitingForSpeech);
            }

            Map.SetMap(client.Map);

            ShowUpperWindow(client.UpperWindow);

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

            Story.Add(KindOf(kind), text);
        }

        /// <summary>What a text from the PC is.</summary>
        public static OutputKind KindOf(VoiceText kind) => kind switch
        {
            VoiceText.Player => OutputKind.Player,
            VoiceText.Game => OutputKind.Game,
            VoiceText.Reply => OutputKind.Reply,
            _ => OutputKind.Info,
        };
    }
}
