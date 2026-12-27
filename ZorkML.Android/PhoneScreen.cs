using UILayout;
using ZorkML.UILayout;
using ZorkML.Voice;

namespace ZorkML.Android
{
    /// <summary>
    /// The app's screen: what's going on at the top, the story so far under it, and big buttons at the bottom for when
    /// talking won't do.
    /// </summary>
    public class PhoneScreen : VerticalStack
    {
        // for a thumb, in the dark
        private const float BigButtonHeight = 64;

        private readonly VoiceClient client;
        private readonly Func<string> getAddress;
        private readonly Action<string> setAddress;
        private readonly Action<VoiceSettings> setVoice;

        private readonly FittedTextBlock status;
        private readonly TouchConsoleView console;
        private readonly TextButton stopButton;

        // the last thing shown, if it's the game's
        private string? lastGameText;

        /// <param name="getAddress">The PC's address, or nothing if it isn't known yet.</param>
        /// <param name="setAddress">Remembers a new address, and connects to it.</param>
        /// <param name="setVoice">Remembers how to read, and changes to it.</param>
        public PhoneScreen(VoiceClient client, Func<string> getAddress, Action<string> setAddress, Action<VoiceSettings> setVoice)
        {
            this.client = client;
            this.getAddress = getAddress;
            this.setAddress = setAddress;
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

            top.Children.Add(new TextButton("PC...", AskAddress) { HorizontalAlignment = EHorizontalAlignment.Right });

            console = new TouchConsoleView
            {
                TextFont = layout.GetFont("GameFont"),
                PauseText = "Swipe up for more",
            };
            Children.Add(console);

            HorizontalStack bottom = new()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                DesiredHeight = BigButtonHeight,
                ChildSpacing = 8,
            };
            Children.Add(bottom);

            stopButton = new TextButton("Stop", client.Stop)
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Stretch,
            };
            bottom.Children.Add(stopButton);

            TextToggleButton muteButton = new("Mute", "Mute")
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Stretch,
            };
            muteButton.ClickAction = () => client.IsMuted = muteButton.IsPressed;
            bottom.Children.Add(muteButton);

            if (getAddress().Length == 0)
            {
                console.AddText("Start ZorkML.Server on your PC with a game. Then press \"PC...\", and enter the address it shows.",
                    theme.MutedText);
            }
        }

        /// <summary>Asks the player for the PC's address.</summary>
        public void AskAddress() =>
            Layout.Current.ShowTextInputPopup("The PC's address, as ZorkML.Server shows it:", getAddress(), address =>
            {
                if (!string.IsNullOrWhiteSpace(address))
                {
                    setAddress(address.Trim());
                }
            });

        private void ShowVoiceDialog() => Layout.Current.ShowPopup(new VoiceDialog(client, setVoice));

        public override void HandleInput(InputManager inputManager)
        {
            base.HandleInput(inputManager);

            while (client.TryTakeText(out (VoiceText Kind, string Text) text))
            {
                ShowText(text.Kind, text.Text);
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
                if (getAddress().Length == 0)
                {
                    return ("Not connected", theme.MutedText);
                }

                return client.Problem.Length > 0 ? ($"{client.Problem}. Trying again...", theme.Warning)
                                                 : ("Connecting...", theme.MutedText);
            }

            if (isSpeaking)
            {
                return ("Say \"stop\" to interrupt", theme.MutedText);
            }

            if (client.IsMuted)
            {
                return ("Muted", theme.Warning);
            }

            return client.State switch
            {
                VoiceState.Hearing => ("Hearing you", theme.Accent),
                VoiceState.Thinking => ("Thinking...", theme.MutedText),
                _ => ("Listening", theme.Text),
            };
        }

        private void ShowText(VoiceText kind, string text)
        {
            UITheme theme = Layout.Current.Theme;

            // the PC sends it again after a lost connection, for an app that has just started
            if (kind == VoiceText.Game && text == lastGameText)
            {
                return;
            }

            lastGameText = kind == VoiceText.Game ? text : null;

            if (kind == VoiceText.Player)
            {
                // what came before has been heard: a long answer starts at the top
                console.MarkRead();

                console.AddText($"\n> {text}", theme.Accent);

                return;
            }

            console.AddText(text, kind switch
            {
                VoiceText.Game => theme.Text,
                VoiceText.Reply => theme.Warning,
                _ => theme.MutedText,
            });
        }
    }
}
