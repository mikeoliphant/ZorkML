using UILayout;

namespace ZorkML.UI
{
    /// <summary>
    /// The rows of a dialog for how the text is read: the speech model, and what goes with it. Every change counts at once, so that it
    /// can be tried out during a game. The dialog has to call <see cref="Update"/> for each frame.
    /// </summary>
    public class VoiceOptions : VerticalStack
    {
        // fits the narrowest phones, upright
        private const float Width = 280;

        private const float ListWidth = 170;

        // for the longer one: the button doesn't grow with its text
        private const float ProcessorWidth = 140;

        private readonly Func<VoiceModel, IReadOnlyList<string>> getNarrators;
        private readonly Func<VoiceModel, string> describeNone;

        private readonly DropDown<string> narrators;
        private readonly HorizontalStack processorRow;

        private VoiceSettings settings;

        // what the list of narrators has now
        private IReadOnlyList<string> shownNarrators = [];
        private string shownNone = "";

        /// <param name="models">What the player can choose from.</param>
        /// <param name="getNarrators">Who a model can speak as. That can change, as when there's a connection.</param>
        /// <param name="describeNone">What to show as the narrator if none is chosen.</param>
        /// <param name="change">Remembers how to read, and changes to it.</param>
        public VoiceOptions(IReadOnlyList<(string Name, VoiceModel Model)> models, VoiceSettings settings,
            Func<VoiceModel, IReadOnlyList<string>> getNarrators, Func<VoiceModel, string> describeNone, Action<VoiceSettings> change)
        {
            this.settings = settings;
            this.getNarrators = getNarrators;
            this.describeNone = describeNone;

            DesiredWidth = Width;
            ChildSpacing = 8;

            narrators = new DropDown<string> { DesiredWidth = ListWidth, ItemPadding = GameBar.TouchItemPadding };

            narrators.SelectAction = () => Change(this.settings with { Narrator = narrators.Value });

            DropDown<VoiceModel> modelList = new() { DesiredWidth = ListWidth, ItemPadding = GameBar.TouchItemPadding };

            modelList.SetItems(models, models.ToList().FindIndex(item => item.Model == settings.Model));
            modelList.SelectAction = () =>
            {
                Change(this.settings with { Model = modelList.Value });

                ShowNarrators();
                ShowProcessor();

                // there may be a row more or less
                Layout.Current.UpdateLayout();
            };

            // neither is "on"
            TextToggleButton processor = CreateToggle("Graphics Card", "CPU", settings.IsOnGraphicsCard,
                isOnGraphicsCard => Change(this.settings with { IsOnGraphicsCard = isOnGraphicsCard }));
            processor.HighlightOn = false;
            processor.DesiredWidth = ProcessorWidth;

            processorRow = CreateRow("Runs on:", processor);

            Children.Add(CreateRow("Voice:", modelList));
            Children.Add(processorRow);
            Children.Add(CreateRow("Narrator:", narrators));

            Children.Add(CreateRow("Join sentences:", CreateToggle("On", "Off", settings.IsJoined,
                isOn => Change(this.settings with { IsJoined = isOn }))));

            ShowNarrators();
            ShowProcessor();

            void Change(VoiceSettings changed)
            {
                this.settings = changed;

                change(changed);
            }
        }

        /// <summary>Shows the narrators that are there by now.</summary>
        public void Update()
        {
            if (describeNone(settings.Model) != shownNone || !getNarrators(settings.Model).SequenceEqual(shownNarrators))
            {
                ShowNarrators();
            }
        }

        private void ShowNarrators()
        {
            shownNarrators = getNarrators(settings.Model);
            shownNone = describeNone(settings.Model);

            narrators.NoSelectionText = shownNone;
            narrators.SetItems(shownNarrators.Select(name => (name, name)), shownNarrators.ToList().IndexOf(settings.Narrator));
        }

        private void ShowProcessor() => processorRow.Visible = !settings.IsPhonesOwn;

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
