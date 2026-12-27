using UILayout;

namespace ZorkML.UILayout
{
    /// <summary>The colors of the text in the console: the theme's where it has them, and some of our own.</summary>
    /// <param name="Heading">The game's bold text, mostly room names.</param>
    /// <param name="Player">What the player entered.</param>
    /// <param name="Info">Notes from the app, and commands sent for the player.</param>
    public record GameColors(UIColor Game, UIColor Heading, UIColor Player, UIColor Reply, UIColor Info, UIColor Error)
    {
        /// <summary>The colors to go with a light or a dark theme.</summary>
        public static GameColors For(ThemeColors theme, bool isLight)
        {
            UIColor heading = isLight ? new UIColor(0, 115, 85) : new UIColor(110, 205, 170);
            UIColor error = isLight ? new UIColor(195, 30, 30) : new UIColor(255, 90, 90);

            return new GameColors(theme.Text, heading, theme.Accent, theme.Warning, theme.MutedText, error);
        }
    }
}
