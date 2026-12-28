using UILayout;
using ImageButton = UILayout.ImageButton;

namespace ZorkML.UILayout
{
    /// <summary>What the buttons and the list at the top do. All are called on the UI thread.</summary>
    /// <param name="ChangeGame">Plays the game with this path, or the PC's (<see cref="GameList.FirstValue"/>).</param>
    /// <param name="ShowMap">Shows the map, or hides it.</param>
    public record PhoneActions(Action<string> ChangeGame, Action FindGames, Action<bool> ShowMap, Action ShowSettings);

    /// <summary>The bar at the top, like the one in ZorkML's window: which game is played, and buttons for the rest.</summary>
    public class PhoneBar : HorizontalStack
    {
        // for a finger
        private const float Height = 44;
        private const float ButtonWidth = 44;

        /// <summary>Around the items of a drop-down, for a finger too.</summary>
        public const float ItemPadding = 10;

        private const string PCText = "Play from PC...";

        private readonly ImageToggleButton mapButton;

        /// <param name="shownGame">The game being played, as for <see cref="PhoneActions.ChangeGame"/>; null for none.</param>
        public PhoneBar(GameLibrary library, string? shownGame, PhoneActions actions)
        {
            HorizontalAlignment = EHorizontalAlignment.Stretch;
            DesiredHeight = Height;
            ChildSpacing = 6;

            Games = new GameList(library)
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Stretch,
                ItemPadding = ItemPadding,
                FirstText = PCText,
            };
            Games.ShowGame(shownGame);
            Games.SelectAction = () => actions.ChangeGame(Games.Value);
            Children.Add(Games);

            Children.Add(Prepare(new ImageButton("IconSearch") { ClickAction = actions.FindGames }));

            mapButton = Prepare(new ImageToggleButton("IconMap", "IconMap"));
            mapButton.ClickAction = () => actions.ShowMap(mapButton.IsPressed);
            Children.Add(mapButton);

            Children.Add(Prepare(new ImageButton(Icons.Settings) { ClickAction = actions.ShowSettings }));
        }

        public GameList Games { get; }

        /// <summary>Shows on the button whether the map is there.</summary>
        public void SetMapShown(bool isShown)
        {
            if (mapButton.IsPressed != isShown)
            {
                mapButton.SetPressed(isShown);
            }
        }

        private static T Prepare<T>(T button) where T : ImageButton
        {
            button.DesiredWidth = ButtonWidth;
            button.VerticalAlignment = EVerticalAlignment.Stretch;

            return button;
        }
    }
}
