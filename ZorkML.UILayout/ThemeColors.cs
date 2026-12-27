using UILayout;

// Meant to move to UILayout: nothing here is about this app
namespace ZorkML.UILayout
{
    /// <summary>
    /// The colors of a <see cref="UITheme"/>, apart from its fonts and images, which any colors go with. Controls take their
    /// colors from the theme when they're created: to change them in a running app, apply others and make its controls
    /// again.
    /// </summary>
    public record ThemeColors
    {
        /// <summary>The colors UILayout's theme starts with.</summary>
        public static ThemeColors Dark { get; } = Of(new UITheme());

        /// <summary>
        /// The accent and warning colors are darker than the dark theme's, as they're also used for text: all of the text
        /// colors have a contrast of at least 5 to 1 with the background and the surface.
        /// </summary>
        public static ThemeColors Light { get; } = new()
        {
            Background = new UIColor(244, 245, 247),
            Surface = new UIColor(255, 255, 255),
            Border = new UIColor(184, 190, 199),
            Accent = new UIColor(20, 100, 200),
            AccentFill = new UIColor(20, 100, 200),
            Active = new UIColor(204, 224, 248),
            Text = new UIColor(30, 33, 38),
            MutedText = new UIColor(92, 99, 110),
            Warning = new UIColor(156, 84, 0),
            PopupDim = new UIColor(0, 0, 0, 80),
        };

        public required UIColor Background { get; init; }
        public required UIColor Surface { get; init; }
        public required UIColor Border { get; init; }
        public required UIColor Accent { get; init; }
        public required UIColor AccentFill { get; init; }
        public required UIColor Active { get; init; }
        public required UIColor Text { get; init; }
        public required UIColor MutedText { get; init; }
        public required UIColor Warning { get; init; }
        public required UIColor PopupDim { get; init; }

        /// <summary>The colors a theme has now.</summary>
        public static ThemeColors Of(UITheme theme) => new()
        {
            Background = theme.Background,
            Surface = theme.Surface,
            Border = theme.Border,
            Accent = theme.Accent,
            AccentFill = theme.AccentFill,
            Active = theme.Active,
            Text = theme.Text,
            MutedText = theme.MutedText,
            Warning = theme.Warning,
            PopupDim = theme.PopupDim,
        };

        /// <summary>Gives a theme these colors, for the controls created from then on.</summary>
        public void ApplyTo(UITheme theme)
        {
            theme.Background = Background;
            theme.Surface = Surface;
            theme.Border = Border;
            theme.Accent = Accent;
            theme.AccentFill = AccentFill;
            theme.Active = Active;
            theme.Text = Text;
            theme.MutedText = MutedText;
            theme.Warning = Warning;
            theme.PopupDim = PopupDim;
        }
    }
}
