using UILayout;

namespace ZorkML.UILayout
{
    /// <summary>The settings that there are on a phone. Every change counts at once.</summary>
    public class PhoneSettingsDialog : InputDialog
    {
        private const float Width = 260;

        public PhoneSettingsDialog(AppTheme theme, Action<AppTheme> setTheme)
            : base(null, new DialogInput { Text = "Close", CloseOnInput = true, IsPrimary = true, IsCancel = true })
        {
            HorizontalStack row = new()
            {
                DesiredWidth = Width,
                ChildSpacing = 8,
            };

            row.Children.Add(new TextBlock("Theme:")
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Center,
            });
            row.Children.Add(new ThemeList(theme, setTheme)
            {
                HorizontalAlignment = EHorizontalAlignment.Right,
                ItemPadding = PhoneBar.ItemPadding,
            });

            SetContents(row);
        }
    }
}
