using System.Diagnostics.CodeAnalysis;
using UILayout;
using ZorkML.Remote;

namespace ZorkML.UI
{
    /// <summary>
    /// Playing from a PC: what's going on under the bar, then the map and the story so far, and big buttons at the bottom for when
    /// talking won't do. While the player types, there's a text box or a prompt in place of the buttons.
    /// </summary>
    public class PhoneScreen : StoryScreen
    {
        // for a thumb, in the dark
        private const float BigButtonHeight = 64;

        private readonly VoiceClient client;
        private readonly Func<string> getAddress;
        private readonly Action askConnection;
        private readonly Action startTyping;
        private readonly Action<VoiceSettings> setVoice;
        private readonly bool canTalk;

        // made again for other colors
        private FittedTextBlock status;
        private TextButton stopButton;
        private HorizontalStack buttons;

        private bool isTyping;

        // what was at the prompt the last time
        private string? promptText;

        // the last thing shown, if it's the game's
        private ZText? lastGameText;

        /// <param name="getAddress">The PC's address, or nothing if it isn't known yet.</param>
        /// <param name="askConnection">Asks for the PC's address, and what the device is for.</param>
        /// <param name="startTyping">Changes to typing.</param>
        /// <param name="setVoice">Remembers how to read, and changes to it.</param>
        /// <param name="canTalk">Whether the device can listen and speak: otherwise the player only types.</param>
        public PhoneScreen(GameBar bar, VoiceClient client, GameColors colors, StoryOptions options, Func<string> getAddress, Action askConnection,
            Action startTyping, Action<VoiceSettings> setVoice, bool canTalk)
            : base(bar, colors, options)
        {
            this.client = client;
            this.getAddress = getAddress;
            this.askConnection = askConnection;
            this.startTyping = startTyping;
            this.setVoice = setVoice;
            this.canTalk = canTalk;

            AddControls();

            if (getAddress().Length == 0)
            {
                StoryConsole.AddText("Start ZorkML.Server on your PC with a game. If it isn't found, press \"PC...\", and enter the address it shows.",
                    colors.Info);
            }
        }

        [MemberNotNull(nameof(status), nameof(stopButton), nameof(buttons))]
        protected override void AddControls()
        {
            HorizontalStack top = new()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                ChildSpacing = 8,
            };

            if (!IsForTouch)
            {
                // as the bar above it
                top.Padding = new LayoutPadding(8, 0, 8, 4);
            }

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
                Visible = !isTyping,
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
            muteButton.SetPressed(client.IsMuted);
            muteButton.ClickAction = () => client.IsMuted = muteButton.IsPressed;
            buttons.Children.Add(muteButton);

            buttons.Children.Add(new TextButton("Type", startTyping)
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Stretch,
            });
        }

        /// <summary>Takes the buttons away while the player types, or puts them back.</summary>
        public void SetTyping(bool isTyping)
        {
            if (this.isTyping == isTyping)
            {
                return;
            }

            this.isTyping = isTyping;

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

            if (Prompt != null && Prompt.Text != promptText)
            {
                promptText = Prompt.Text;

                if (!Prompt.IsEmpty)
                {
                    client.DropHelp();
                }
            }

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
