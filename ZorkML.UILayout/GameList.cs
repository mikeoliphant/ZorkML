using UILayout;

namespace ZorkML.UILayout
{
    /// <summary>
    /// The drop-down to choose a game with: those in the games folder, and the one being played if it's from somewhere else.
    /// A game's value is its path.
    /// </summary>
    public class GameList : DropDown<string>
    {
        private GameLibrary library;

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

        /// <summary>The path of the game that's shown as the one being played, or null.</summary>
        public string? Shown { get; private set; }

        /// <summary>Shows a game as the one being played; null for none.</summary>
        public void ShowGame(string? path)
        {
            // spelled as in the list, to be recognized there
            Shown = path == null ? null : Path.GetFullPath(path);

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
            List<string> games = [.. library.GetGames()];

            if (Shown != null && !games.Contains(Shown, StringComparer.OrdinalIgnoreCase))
            {
                games.Insert(0, Shown);
            }

            int shown = games.FindIndex(game => string.Equals(game, Shown, StringComparison.OrdinalIgnoreCase));

            SetItems(games.Select(game => (NameOf(game, games), game)), shown);
        }

        // with the extension only where it tells two games apart
        private static string NameOf(string path, List<string> games)
        {
            string name = Path.GetFileNameWithoutExtension(path);

            bool isUnique = games.Count(game =>
                Path.GetFileNameWithoutExtension(game).Equals(name, StringComparison.OrdinalIgnoreCase)) == 1;

            return isUnique ? name : Path.GetFileName(path);
        }
    }
}
