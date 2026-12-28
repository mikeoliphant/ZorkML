using UILayout;

namespace ZorkML.Android
{
    /// <summary>The settings that there are on a phone. Every change counts at once.</summary>
    public class PhoneSettingsDialog : InputDialog
    {
        private const float Width = 260;

        public PhoneSettingsDialog(bool isLightMode, Action<bool> setLightMode)
            : base(null, new DialogInput { Text = "Close", CloseOnInput = true, IsPrimary = true, IsCancel = true })
        {
            TextToggleButton lightMode = new("On", "Off") { HorizontalAlignment = EHorizontalAlignment.Right };

            lightMode.SetPressed(isLightMode);
            lightMode.ClickAction = () => setLightMode(lightMode.IsPressed);

            HorizontalStack row = new()
            {
                DesiredWidth = Width,
                ChildSpacing = 8,
            };

            row.Children.Add(new TextBlock("Light mode:")
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Center,
            });
            row.Children.Add(lightMode);

            SetContents(row);
        }
    }
}
