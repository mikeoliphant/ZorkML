using UILayout;

namespace ZorkML.UI
{
    /// <summary>The settings on a phone. Every change counts at once.</summary>
    public class PhoneSettingsDialog : InputDialog
    {
        private const float Width = 280;

        private readonly VoiceOptions? voiceOptions;

        /// <param name="setTheme">Changes to other colors, remembers them, and shows the settings again in them.</param>
        /// <param name="voiceOptions">How the text is read. Null if nothing reads it.</param>
        public PhoneSettingsDialog(AppTheme theme, Action<AppTheme> setTheme, VoiceOptions? voiceOptions)
            : base(null, new DialogInput { Text = "Close", CloseOnInput = true, IsPrimary = true, IsCancel = true })
        {
            this.voiceOptions = voiceOptions;

            VerticalStack rows = new()
            {
                DesiredWidth = Width,
                ChildSpacing = 8,
            };

            HorizontalStack themeRow = new()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                ChildSpacing = 8,
            };
            rows.Children.Add(themeRow);

            themeRow.Children.Add(new TextBlock("Theme:")
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Center,
            });
            themeRow.Children.Add(new ThemeList(theme, chosen =>
            {
                Exit();

                setTheme(chosen);
            })
            {
                HorizontalAlignment = EHorizontalAlignment.Right,
                ItemPadding = GameBar.TouchItemPadding,
            });

            if (voiceOptions != null)
            {
                rows.Children.Add(voiceOptions);
            }

            SetContents(rows);
        }

        public override void HandleInput(InputManager inputManager)
        {
            base.HandleInput(inputManager);

            voiceOptions?.Update();
        }
    }
}
