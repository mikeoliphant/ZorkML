using UILayout;

namespace ZorkML.UI
{
    /// <summary>The parts of the settings on a phone: a label, and a control at the right.</summary>
    public static class SettingsRow
    {
        public static HorizontalStack Create(string label, UIElement control)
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

        public static TextToggleButton CreateToggle(string onText, string offText, bool isOn, Action<bool> change)
        {
            TextToggleButton toggle = new(onText, offText);

            toggle.SetPressed(isOn);
            toggle.ClickAction = () => change(toggle.IsPressed);

            return toggle;
        }
    }
}
