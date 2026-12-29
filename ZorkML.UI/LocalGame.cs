using UILayout;

namespace ZorkML.UI
{
    /// <summary>
    /// The game that's played on this device, if there is one: starts it, leaves it for another, goes on with the last one, and adds
    /// games to the games folder. The same for every app; what a game looks like on the screen is up to the app (<see cref="Started"/>).
    /// </summary>
    /// <param name="createAssistant">Makes the assistant for a game. Null to play without one.</param>
    /// <param name="fillsMap">Start with the whole map filled in, for testing it (see <see cref="StoryMap"/>).</param>
    public class LocalGame(AppSettings settings, GameLibrary library, Func<GameSession, IGameAssistant>? createAssistant = null, bool fillsMap = false)
    {
        private readonly IfdbClient ifdb = new();

        /// <summary>The games that there are.</summary>
        public GameLibrary Library { get; private set; } = library;

        /// <summary>Plays the game. There's a new one for each game that's started, and it stays when the game is over. Null if there was none yet.</summary>
        public GameRunner? Runner { get; private set; }

        /// <summary>The story file that was started last. Null if none is played.</summary>
        public string? StoryPath { get; private set; }

        /// <summary>Whether the game takes a line or a key now.</summary>
        public bool TakesInput => Runner is { IsBusy: false, IsFinished: false };

        /// <summary>Whether the game waits for a single key, and not for a line.</summary>
        public bool WantsKey => Runner is { WantsKey: true };

        /// <summary>Called when a game has been started, to show it.</summary>
        public Action? Started { get; set; }

        /// <summary>Starts a game, where the player left it. The one that's being played is left first; its place is kept.</summary>
        public void Start(string storyPath)
        {
            GameRunner? previous = Runner;

            StoryPath = storyPath;

            Runner = new GameRunner();
            Runner.Start(storyPath, createAssistant, fillsMap, previous);

            if (settings.LastGame != storyPath || settings.IsFromPC)
            {
                settings.LastGame = storyPath;
                settings.IsFromPC = false;

                SaveSettings();
            }

            Started?.Invoke();
        }

        /// <summary>Goes on with the game that was played last, if it's still there.</summary>
        public void StartLast()
        {
            if (settings.LastGame is string lastGame && File.Exists(lastGame))
            {
                Start(lastGame);
            }
        }

        /// <summary>Sends a line, or the key that the game waits for.</summary>
        /// <returns>Whether the game took it.</returns>
        public bool Send(string line)
        {
            if (!TakesInput)
            {
                return false;
            }

            Runner!.Submit(line);

            return true;
        }

        /// <summary>Walks to a room on the map. Not while the game waits for a key.</summary>
        /// <returns>Whether the game took it.</returns>
        public bool GoTo(MapRoom room)
        {
            if (!TakesInput || WantsKey)
            {
                return false;
            }

            Runner!.GoTo(room);

            return true;
        }

        /// <summary>Leaves the game, if there is one, and waits for it to wind down (see <see cref="GameRunner.Stop"/>).</summary>
        public void Leave(TimeSpan timeout)
        {
            Runner?.Stop(timeout);

            Runner = null;
            StoryPath = null;
        }

        /// <summary>Uses another games folder from now on. Null for the usual one.</summary>
        public void SetFolder(string? folder)
        {
            settings.GamesFolder = folder;

            Library = new GameLibrary(folder);

            SaveSettings();
        }

        /// <summary>Has the player find games to download, and to play.</summary>
        /// <param name="openFile">Has the player choose a file of their own.</param>
        public void Find(Action openFile) => Layout.Current.ShowPopup(new FindGamesDialog(ifdb, Library, Start, openFile));

        /// <summary>
        /// Plays a story file that the player chose. If it's from another folder, it asks whether to add it to the games folder, and
        /// starts it there or where it is. If it's in the games folder already, it only offers to play that one.
        /// </summary>
        public void Open(string storyPath)
        {
            if (Library.Contains(storyPath))
            {
                Start(storyPath);

                return;
            }

            if (FindSame(storyPath) is LibraryGame same)
            {
                Layout.Current.ShowPopup(new InputDialog(new TextBlock($"This game is already in your games, as {same.Name}."),
                    new DialogInput { Text = "Play", CloseOnInput = true, IsPrimary = true, Action = () => Start(same.Path) },
                    new DialogInput { Text = "Cancel", CloseOnInput = true, IsCancel = true }));

                return;
            }

            VerticalStack question = new() { ChildSpacing = 4 };
            question.Children.Add(new TextBlock($"Add {Path.GetFileNameWithoutExtension(storyPath)} to your games?"));
            question.Children.Add(new TextBlock("It will be copied to your games folder, with any saves it has."));

            Layout.Current.ShowPopup(new InputDialog(question,
                new DialogInput
                {
                    Text = "Add and Play",
                    CloseOnInput = true,
                    IsPrimary = true,
                    Action = () => Add(() => [new GameInstaller(Library).InstallCopy(storyPath)]),
                },
                new DialogInput { Text = "Only Play", CloseOnInput = true, Action = () => Start(storyPath) },
                new DialogInput { Text = "Cancel", CloseOnInput = true, IsCancel = true }));
        }

        private LibraryGame? FindSame(string storyPath)
        {
            try
            {
                return Library.FindSame(storyPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // if that's a problem, adding or playing it says so
                return null;
            }
        }

        /// <summary>Adds games, and plays it if it's one. If that fails, it says why.</summary>
        /// <param name="install">Adds them and returns their paths. It throws an <see cref="IOException"/> or an
        /// <see cref="UnauthorizedAccessException"/> if it can't.</param>
        public void Add(Func<IReadOnlyList<string>> install)
        {
            IReadOnlyList<string> stories;

            try
            {
                stories = install();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Layout.Current.ShowContinuePopup($"The game couldn't be added.\n{ex.Message}");

                return;
            }

            if (stories.Count != 1)
            {
                Layout.Current.ShowContinuePopup($"{stories.Count} games were added. Choose one at the top.");

                return;
            }

            Start(stories[0]);
        }

        /// <summary>Saves the settings. If that fails, it says why.</summary>
        public void SaveSettings()
        {
            try
            {
                settings.Save();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Layout.Current.ShowContinuePopup($"The settings can't be saved.\n{ex.Message}");
            }
        }
    }
}
