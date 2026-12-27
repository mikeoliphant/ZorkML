using UILayout;
using ZorkML.Voice;

namespace ZorkML.Android
{
    /// <summary>How the text is read. Every change counts at once, so that it can be tried out during a game.</summary>
    public class VoiceDialog : InputDialog
    {
        // fits the narrowest phones, upright
        private const float Width = 280;

        private const float NarratorWidth = 170;

        // for the longer one: the button doesn't grow with its text
        private const float ProcessorWidth = 140;

        private readonly VoiceClient client;
        private readonly Action<VoiceSettings> setVoice;

        /// <param name="setVoice">Remembers how to read, and changes to it.</param>
        public VoiceDialog(VoiceClient client, Action<VoiceSettings> setVoice)
            : base(null, new DialogInput { Text = "Close", CloseOnInput = true, IsPrimary = true, IsCancel = true })
        {
            this.client = client;
            this.setVoice = setVoice;

            VoiceSettings settings = client.Settings;

            VerticalStack rows = new()
            {
                DesiredWidth = Width,
                ChildSpacing = 8,
            };

            // neither is "on"
            TextToggleButton source = CreateToggle("PC", "Phone", settings.Source == VoiceSource.PC,
                isPC => Change(settings => settings with { Source = isPC ? VoiceSource.PC : VoiceSource.Phone }));
            source.HighlightOn = false;

            rows.Children.Add(CreateRow("Voice:", source));

            rows.Children.Add(new TextBlock("For the PC's voice") { TextColor = Layout.Current.Theme.MutedText });

            DropDown<string> narrators = new() { DesiredWidth = NarratorWidth };

            narrators.SelectAction = () => Change(settings => settings with { Narrator = narrators.Value });

            // Pocket TTS always runs on the CPU
            TextToggleButton processor = CreateToggle("Graphics Card", "CPU", settings.IsOnGraphicsCard,
                isOnGraphicsCard => Change(settings => settings with { IsOnGraphicsCard = isOnGraphicsCard }));
            processor.HighlightOn = false;
            processor.DesiredWidth = ProcessorWidth;

            // only Pocket TTS needs it
            TextToggleButton warmUp = CreateToggle("On", "Off", settings.IsWarmedUp,
                isOn => Change(settings => settings with { IsWarmedUp = isOn }));

            DropDown<VoiceModel> models = new() { DesiredWidth = NarratorWidth };

            models.SetItems(VoiceProtocol.Models, VoiceProtocol.Models.ToList().FindIndex(item => item.Model == settings.Model));
            models.SelectAction = () =>
            {
                Change(settings => settings with { Model = models.Value });

                ShowModel();
            };

            ShowModel();

            rows.Children.Add(CreateRow("Model:", models));
            rows.Children.Add(CreateRow("Runs on:", processor));
            rows.Children.Add(CreateRow("Narrator:", narrators));
            rows.Children.Add(CreateRow("Warm up:", warmUp));

            rows.Children.Add(CreateRow("Join sentences:", CreateToggle("On", "Off", settings.IsJoined,
                isOn => Change(settings => settings with { IsJoined = isOn }))));

            SetContents(rows);

            // what goes with the speech model
            void ShowModel()
            {
                List<string> names = [.. client.NarratorsOf(models.Value)];

                narrators.NoSelectionText = names.Count > 0 ? "Default" : client.IsConnected ? "None on the PC" : "Not connected";
                narrators.SetItems(names.Select(name => (name, name)), names.IndexOf(client.Settings.Narrator));

                processor.Enabled = models.Value == VoiceModel.Kokoro;
                warmUp.Enabled = models.Value == VoiceModel.PocketTts;
            }
        }

        private void Change(Func<VoiceSettings, VoiceSettings> change) => setVoice(change(client.Settings));

        private static HorizontalStack CreateRow(string label, UIElement control)
        {
            control.HorizontalAlignment = EHorizontalAlignment.Right;

            HorizontalStack row = new()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                ChildSpacing = 8,
            };

            row.Children.Add(new TextBlock(label)
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Center,
            });
            row.Children.Add(control);

            return row;
        }

        private static TextToggleButton CreateToggle(string onText, string offText, bool isOn, Action<bool> change)
        {
            TextToggleButton toggle = new(onText, offText);

            toggle.SetPressed(isOn);
            toggle.ClickAction = () => change(toggle.IsPressed);

            return toggle;
        }

    }
}
