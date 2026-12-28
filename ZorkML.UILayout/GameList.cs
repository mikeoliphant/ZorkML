using UILayout;

namespace ZorkML.UILayout
{
    /// <summary>
    /// The drop-down to choose a game with: those in the games folder, and the one being played if it's from somewhere else.
    /// A game's value is its path. There can be one more entry at the end, which isn't a game here (<see cref="LastText"/>).
    /// </summary>
    public class GameList : DropDown<string>
    {
        /// <summary>The value of the entry that <see cref="LastText"/> adds.</summary>
        public const string LastValue = "";

        private GameLibrary library;
        private string? lastText;

        public GameList(GameLibrary library)
        {
            this.library = library;

            NoSelectionText = "Choose a game";

            ReadGames();
        }

        public GameLibrary Library
        {
            get => library;

            set
            {
                library = value;

                ReadGames();
            }
        }

        /// <summary>The text of one more entry after the games, or null for none.</summary>
        public string? LastText
        {
            get => lastText;

            set
            {
                lastText = value;

                ReadGames();
            }
        }

        /// <summary>The path of the game that's shown as the one being played, <see cref="LastValue"/>, or null.</summary>
        public string? Shown { get; private set; }

        /// <summary>Shows a game as the one being played; null for none.</summary>
        public void ShowGame(string? path)
        {
            // spelled as in the list, to be recognized there
            Shown = string.IsNullOrEmpty(path) ? path : Path.GetFullPath(path);

            ReadGames();
        }

        public override bool HandleTouch(in Touch touch)
        {
            // it opens on the release: games may have been added since it was last read
            if (touch.TouchState == ETouchState.Pressed)
            {
                ReadGames();
            }

            return base.HandleTouch(touch);
        }

        private void ReadGames()
        {
            List<LibraryGame> games = [.. library.GetGames()];

            if (lastText != null)
            {
                games.Add(new LibraryGame(LastValue, lastText));
            }

            int shown = games.FindIndex(game => string.Equals(game.Path, Shown, StringComparison.OrdinalIgnoreCase));

            if (!string.IsNullOrEmpty(Shown) && shown < 0)
            {
                games.Insert(0, new LibraryGame(Shown, Path.GetFileNameWithoutExtension(Shown)));

                shown = 0;
            }

            SetItems(games.Select(game => (game.Name, game.Path)), shown);
        }
    }
}
