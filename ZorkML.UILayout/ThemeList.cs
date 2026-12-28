using UILayout;

namespace ZorkML.UILayout
{
    /// <summary>The drop-down to choose the colors with.</summary>
    public class ThemeList : DropDown<AppTheme>
    {
        private const float Width = 140;

        /// <param name="select">Called with the one that's chosen.</param>
        public ThemeList(AppTheme theme, Action<AppTheme> select)
        {
            AppTheme[] themes = Enum.GetValues<AppTheme>();

            DesiredWidth = Width;

            SetItems(themes.Select(item => ($"{item}", item)), Array.IndexOf(themes, theme));

            SelectAction = () => select(Value);
        }
    }
}
