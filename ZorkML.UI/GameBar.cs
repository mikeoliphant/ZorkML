using UILayout;
using ImageButton = UILayout.ImageButton;

namespace ZorkML.UI
{
    /// <summary>What the list and the buttons of a <see cref="GameBar"/> do. All are called on the UI thread.</summary>
    /// <param name="ChangeGame">Plays the game with this path, or the PC's (<see cref="GameList.FirstValue"/>).</param>
    /// <param name="ShowMap">Shows the map, or hides it.</param>
    public record BarActions(Action<string> ChangeGame, Action FindGames, Action<bool> ShowMap, Action ShowSettings)
    {
        /// <summary>Shows the game's files. Without it, there's no button for that; the same goes for the next two.</summary>
        public Action? OpenFolder { get; init; }

        /// <summary>Reads the text aloud, or stops that.</summary>
        public Action<bool>? SetReading { get; init; }

        /// <summary>Listens to the player, or stops that.</summary>
        public Action<bool>? SetListening { get; init; }
    }

    /// <summary>
    /// The bar at the top: which game is played, and buttons for the rest. For a finger, everything is bigger, and the list takes the
    /// room that the buttons leave. For a mouse, there are tool tips.
    /// </summary>
    public class GameBar : HorizontalStack
    {
        /// <summary>Around the items of a drop-down, for a finger.</summary>
        public const float TouchItemPadding = 10;

        private const float TouchHeight = 44;
        private const float TouchButtonWidth = 44;

        // fits most file names; longer ones are cut short
        private const float ListWidth = 300;

        private const string PCText = "Play from PC...";

        private readonly bool isForTouch;

        private readonly ImageToggleButton mapButton;
        private readonly ImageToggleButton? readButton;
        private readonly ImageToggleButton? listenButton;

        /// <param name="shownGame">The game being played, as for <see cref="BarActions.ChangeGame"/>; null for none.</param>
        /// <param name="canPlayFromPC">Whether the list has an entry for another PC's game.</param>
        public GameBar(GameLibrary library, string? shownGame, BarActions actions, bool isForTouch, bool canPlayFromPC)
        {
            this.isForTouch = isForTouch;

            HorizontalAlignment = EHorizontalAlignment.Stretch;

            if (isForTouch)
            {
                DesiredHeight = TouchHeight;
                ChildSpacing = 6;
            }
            else
            {
                Padding = new LayoutPadding(8, 4);
                ChildSpacing = 8;

                Children.Add(new TextBlock("Game:") { VerticalAlignment = EVerticalAlignment.Center });
            }

            Games = CreateList(library);
            Games.FirstText = canPlayFromPC ? PCText : null;
            Games.ShowGame(shownGame);
            Games.SelectAction = () => actions.ChangeGame(Games.Value);
            Children.Add(Games);

            AddButton(new ImageButton("IconSearch") { ClickAction = actions.FindGames }, "Find and download games, or open a file");

            if (actions.OpenFolder is Action openFolder)
            {
                AddButton(new ImageButton(Icons.Folder) { ClickAction = openFolder },
                    "Open the game's folder, with its saves and what else came with it");
            }

            if (!isForTouch)
            {
                // the rest are at the right edge
                Children.Add(new UIElement { HorizontalAlignment = EHorizontalAlignment.Stretch });
            }

            if (actions.SetReading is Action<bool> setReading)
            {
                readButton = AddToggle("IconSpeaker", setReading, "Read the text aloud (Esc stops)");
            }

            if (actions.SetListening is Action<bool> setListening)
            {
                listenButton = AddToggle("IconMicrophone", setListening, "Listen for what you say");
            }

            mapButton = AddToggle("IconMap", actions.ShowMap, "Show or hide the map of where you've been");

            AddButton(new ImageButton(Icons.Settings) { ClickAction = actions.ShowSettings }, "Settings");
        }

        public GameList Games { get; }

        /// <summary>Whether the button shows that the map is there. Setting it only changes the button, as for the next two.</summary>
        public bool IsMapOn
        {
            get => mapButton.IsPressed;
            set => Show(mapButton, value);
        }

        public bool IsReadingOn
        {
            get => readButton is { IsPressed: true };
            set => Show(readButton, value);
        }

        public bool IsListeningOn
        {
            get => listenButton is { IsPressed: true };
            set => Show(listenButton, value);
        }

        private static void Show(ImageToggleButton? button, bool isOn)
        {
            if (button != null && button.IsPressed != isOn)
            {
                button.SetPressed(isOn);
            }
        }

        private GameList CreateList(GameLibrary library)
        {
            if (!isForTouch)
            {
                return new GameList(library)
                {
                    HorizontalAlignment = EHorizontalAlignment.Left,
                    DesiredWidth = ListWidth,
                };
            }

            return new GameList(library)
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Stretch,
                ItemPadding = TouchItemPadding,
            };
        }

        private ImageToggleButton AddToggle(string icon, Action<bool> set, string toolTip)
        {
            ImageToggleButton button = new(icon, icon);

            button.ClickAction = () => set(button.IsPressed);

            AddButton(button, toolTip);

            return button;
        }

        private void AddButton(ImageButton button, string toolTip)
        {
            if (isForTouch)
            {
                button.DesiredWidth = TouchButtonWidth;
                button.VerticalAlignment = EVerticalAlignment.Stretch;
            }
            else
            {
                button.ToolTip = toolTip;
            }

            Children.Add(button);
        }
    }
}
