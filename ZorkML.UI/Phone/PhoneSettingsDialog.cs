using UILayout;

namespace ZorkML.UI
{
    /// <summary>The settings that there are everywhere. Every change counts at once.</summary>
    public class PhoneSettingsDialog : InputDialog
    {
        private const float Width = 260;

        /// <param name="setTheme">Changes to other colors, remembers them, and shows the settings again in them.</param>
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
            row.Children.Add(new ThemeList(theme, chosen =>
            {
                Exit();

                setTheme(chosen);
            })
            {
                HorizontalAlignment = EHorizontalAlignment.Right,
                ItemPadding = GameBar.TouchItemPadding,
            });

            SetContents(row);
        }
    }
}
