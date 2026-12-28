using UILayout;
using ZorkML.Remote;

namespace ZorkML.UI
{
    /// <summary>
    /// The app as it is on a phone, wherever it runs (<see cref="IPhonePlatform"/>). It plays games itself, by typing, and goes on
    /// where the player left them. It can also play from a PC: then it listens as long as it's on the screen, and in the background
    /// it hears nothing. The player can also type there, and then it doesn't listen at all. On a TV, or if the player wants, it only
    /// shows the PC's game: the text and the map.
    /// </summary>
    public class PhoneApp
    {
        // for a game to end, when the app does
        private static readonly TimeSpan MaxEndTime = TimeSpan.FromSeconds(2);

        private readonly IPhonePlatform platform;
        private readonly Layout layout;
        private readonly AppSettings settings;
        private readonly GameLibrary library;
        private readonly IfdbClient ifdb = new();

        // null while the device only shows the game
        private StoryScreen? screen;

        // the game that's played here, if there is one, and its path
        private GameRunner? runner;
        private string? gamePath;

        // the device's own voice, while a PC's game can be heard
        private IPhoneVoice? voice;

        private bool isLight;
        private bool isVisible;
        private bool isClosed;

        // the servers that the player was asked to choose from, by their ids
        private string offeredServers = "";

        /// <param name="layout">With its images loaded, which the screens need.</param>
        /// <param name="storyPath">A game to play, or null to go on with the last one.</param>
        public PhoneApp(IPhonePlatform platform, Layout layout, AppSettings settings, GameLibrary library, string? storyPath = null)
        {
            this.platform = platform;
            this.layout = layout;
            this.settings = settings;
            this.library = library;

            if (storyPath != null)
            {
                settings.IsFromPC = false;
                settings.LastGame = storyPath;
            }

            if (!IsFromPC && settings.LastGame is string lastGame && File.Exists(lastGame))
            {
                StartRunner(lastGame);
            }

            Client = CreateScreen();
        }

        /// <summary>The connection to the PC, if that plays the game.</summary>
        public VoiceClient Client { get; private set; }

        /// <summary>Whether this device only shows the game: a TV, unless the player wants something else.</summary>
        public bool IsDisplayOnly => settings.IsDisplayOnly ?? platform.IsTv;

        /// <summary>Whether it's a PC that plays the game.</summary>
        private bool IsFromPC => IsDisplayOnly || settings.IsFromPC;

        /// <summary>Whether the player types, and doesn't talk, while playing from the PC.</summary>
        private bool IsTypingToPC => IsFromPC && !IsDisplayOnly && (settings.IsTyping || !platform.CanTalk);

        /// <summary>Whether there's something to type into.</summary>
        private bool IsTyping => IsFromPC ? IsTypingToPC : runner is { IsFinished: false };

        /// <summary>Whether the game waits for a single key, and not for a line.</summary>
        public bool WantsKey => IsFromPC ? Client.WantsKey : runner is { WantsKey: true };

        private bool IsLightWanted => settings.Theme == AppTheme.System ? platform.IsSystemLight : settings.Theme == AppTheme.Light;

        /// <summary>The colors of the text, in the theme there is now.</summary>
        private GameColors Colors => GameColors.For(ThemeColors.Of(layout.Theme), isLight);

        /// <summary>To be called when the app is on the screen.</summary>
        public void Show()
        {
            isVisible = true;

            StartMicrophone();

            Connect();
        }

        /// <summary>To be called when it isn't any more.</summary>
        public void Hide()
        {
            isVisible = false;

            platform.StopMicrophone();
            Client.Disconnect();
        }

        /// <summary>Ends everything. The game's place is kept.</summary>
        public void Close()
        {
            isClosed = true;

            Client.Disconnect();
            runner?.Stop(MaxEndTime);
            voice?.Dispose();
        }

        /// <summary>Sends a line that the player typed.</summary>
        /// <returns>Whether the game took it.</returns>
        public bool SendLine(string line)
        {
            if (IsFromPC)
            {
                return Client.SendLine(line);
            }

            if (runner is not { IsBusy: false, IsFinished: false })
            {
                return false;
            }

            runner.Submit(line);

            return true;
        }

        /// <summary>
        /// Sends the key that the game waits for: a character, or empty for Enter. While there's text that the player hasn't seen,
        /// it goes on with that instead.
        /// </summary>
        public void SendKey(string key)
        {
            if (screen?.ContinueText() == true)
            {
                return;
            }

            screen?.MarkRead();

            if (IsFromPC)
            {
                Client.SendKey(key);

                return;
            }

            runner?.Submit(key);
        }

        /// <summary>Changes between typing and talking to the PC, and remembers it.</summary>
        public void SetTyping(bool isTyping)
        {
            settings.IsTyping = isTyping;

            SaveSettings();

            if (isTyping)
            {
                platform.StopMicrophone();
            }

            Client.IsTyping = isTyping;

            ShowTextBox();

            if (!isTyping)
            {
                platform.AskForMicrophone();
                StartMicrophone();
            }
        }

        /// <summary>To be called when the keyboard on the screen was opened or closed.</summary>
        public void UpdateScreen()
        {
            (screen as PhoneScreen)?.SetTyping(IsTyping);

            screen?.ArrangeMap(settings.IsMapShown, IsTyping && platform.IsKeyboardOpen);
        }

        /// <summary>Listens, if this is the time for it. To be called when the app is allowed to, too.</summary>
        public void StartMicrophone()
        {
            if (isVisible && IsFromPC && !IsDisplayOnly && !IsTyping)
            {
                platform.StartMicrophone();
            }
        }

        /// <summary>To be called when the system's colors may have changed.</summary>
        public void UpdateTheme()
        {
            if (IsLightWanted != isLight)
            {
                ChangeUse();
            }
        }

        /// <summary>Copies a story file, or a zip with one, to the games, and plays it.</summary>
        /// <param name="name">What the file is called.</param>
        /// <param name="read">Reads it, on another thread. It throws an <see cref="IOException"/> or an
        /// <see cref="UnauthorizedAccessException"/> if it can't.</param>
        public async void AddGame(string name, Func<byte[]> read)
        {
            IReadOnlyList<string> stories = [];
            string? problem = null;

            try
            {
                stories = await Task.Run(() => Install(name, read()));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problem = ex.Message;
            }

            platform.Run(() =>
            {
                if (isClosed)
                {
                    return;
                }

                if (problem != null)
                {
                    layout.ShowContinuePopup($"The game couldn't be added.\n{problem}");
                }
                else if (stories.Count == 1)
                {
                    ChangeGame(stories[0]);
                }
                else
                {
                    layout.ShowContinuePopup($"{stories.Count} games were added. Choose one at the top.");
                }
            });
        }

        private IReadOnlyList<string> Install(string name, byte[] contents)
        {
            GameInstaller installer = new(library);

            if (GameArchive.IsZip(contents))
            {
                return installer.Install(new GameInfo(Path.GetFileNameWithoutExtension(name), "", null), name, contents, null, null);
            }

            // for its name, and to find out whether it's there already
            string folder = Path.Combine(Path.GetTempPath(), $"add-{Guid.NewGuid():N}");
            string copy = Path.Combine(folder, FileNames.MakeSafe(name));

            Directory.CreateDirectory(folder);

            try
            {
                File.WriteAllBytes(copy, contents);

                return [installer.InstallCopy(copy)];
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }

        /// <summary>Asks for the PC's address, and what this device is for.</summary>
        public void AskConnection() => platform.AskConnection(settings.PCAddress ?? "", IsDisplayOnly, SetConnection);

        /// <summary>Makes the client and the screen for what the device is for.</summary>
        private VoiceClient CreateScreen()
        {
            isLight = IsLightWanted;

            // first: what's made below takes them
            (isLight ? ThemeColors.Light : ThemeColors.Dark).ApplyTo(layout.Theme);

            platform.PrepareScreen(IsDisplayOnly, IsFromPC, isLight);

            Client = CreateClient();

            if (IsDisplayOnly)
            {
                screen = null;
                layout.RootUIElement = new DisplayScreen(Client, Colors, platform.IsTv, () => settings.PCAddress ?? "", AskConnection);
            }
            else
            {
                screen = IsFromPC ? CreatePCScreen() : CreateLocalScreen();
                screen.TextTapped = platform.CloseKeyboard;

                layout.RootUIElement = screen;
            }

            ShowTextBox();

            if (IsFromPC && !IsDisplayOnly && !IsTyping)
            {
                platform.AskForMicrophone();
            }

            return Client;
        }

        private VoiceClient CreateClient()
        {
            // it stays unconnected if there's no PC
            if (IsDisplayOnly || !IsFromPC)
            {
                VoiceClient display = new();

                WatchConnection(display);

                return display;
            }

            (IPhoneVoice? own, IStreamedVoice? pc) = platform.CreateVoices();

            voice = own;

            VoiceClient client = new(own, pc)
            {
                Settings = VoiceSettings.Parse(settings.PhoneVoice ?? "") ?? new VoiceSettings(),
                IsTyping = IsTypingToPC,
            };

            if (own != null)
            {
                own.Failed += client.Show;
            }

            if (pc != null)
            {
                pc.Failed += client.Show;
            }

            WatchConnection(client);

            return client;
        }

        private PhoneScreen CreatePCScreen() =>
            new(CreateBar(GameList.FirstValue), Client, Colors, () => settings.PCAddress ?? "", AskConnection, () => SetTyping(true), SetVoice,
                platform.CanTalk, !platform.HasTextBox, GetMapShare, SetMapShare);

        private LocalScreen CreateLocalScreen()
        {
            // it may have been on another screen before
            runner?.ShowAgain();

            return new LocalScreen(CreateBar(gamePath), library, runner, ShowTextBox, Colors, !platform.HasTextBox, GetMapShare, SetMapShare);
        }

        private GameBar CreateBar(string? shownGame) =>
            new(library, shownGame, new BarActions(ChangeGame, FindGames, ShowMap, ShowSettings), isForTouch: true, canPlayFromPC: true);

        /// <summary>Plays a game here, or goes over to the PC's.</summary>
        private void ChangeGame(string path)
        {
            bool isFromPC = path == GameList.FirstValue;

            settings.IsFromPC = isFromPC;

            if (isFromPC)
            {
                // its place is kept
                runner?.Stop(MaxEndTime);
                runner = null;
                gamePath = null;
            }
            else
            {
                settings.LastGame = path;

                StartRunner(path);
            }

            SaveSettings();

            platform.ClearTextBox();

            ChangeUse();
        }

        private void StartRunner(string path)
        {
            GameRunner? previous = runner;

            gamePath = path;
            runner = new GameRunner();
            runner.Start(path, null, previous: previous);
        }

        private void FindGames()
        {
            platform.CloseKeyboard();

            layout.ShowPopup(new FindGamesDialog(ifdb, library, ChangeGame, platform.ChooseStory));
        }

        /// <summary>Shows the map or hides it, and remembers it.</summary>
        private void ShowMap(bool isShown)
        {
            settings.IsMapShown = isShown;

            SaveSettings();

            // there's no room for both; a tap on the text box brings the keyboard back
            if (isShown && platform.IsKeyboardOpen)
            {
                platform.CloseKeyboard();
            }

            UpdateScreen();
        }

        private void ShowSettings()
        {
            platform.CloseKeyboard();

            PhoneSettingsDialog? dialog = null;

            dialog = new PhoneSettingsDialog(settings.Theme, theme =>
            {
                settings.Theme = theme;

                SaveSettings();

                // everything is made again, in the other colors
                dialog!.Exit();

                UpdateTheme();

                ShowSettings();
            });

            layout.ShowPopup(dialog);
        }

        /// <summary>Shows the text box while the player types, if that's how they type here.</summary>
        private void ShowTextBox()
        {
            platform.ShowTextBox(IsTyping && platform.HasTextBox, canTalk: IsFromPC);

            UpdateScreen();
        }

        private void SetVoice(VoiceSettings voiceSettings)
        {
            settings.PhoneVoice = voiceSettings.ToString();

            SaveSettings();

            Client.Settings = voiceSettings;
        }

        /// <summary>How much of the screen the player gave the map, or null if they left it.</summary>
        /// <param name="isBeside">With the phone held sideways.</param>
        private float? GetMapShare(bool isBeside) => isBeside ? settings.MapShareBeside : settings.MapShareAbove;

        private void SetMapShare(bool isBeside, float? share)
        {
            if (isBeside)
            {
                settings.MapShareBeside = share;
            }
            else
            {
                settings.MapShareAbove = share;
            }

            SaveSettings();
        }

        private void SaveSettings()
        {
            try
            {
                settings.Save();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                layout.ShowContinuePopup($"The settings can't be saved.\n{ex.Message}");
            }
        }

        private void Connect()
        {
            if (!IsFromPC || !isVisible)
            {
                return;
            }

            offeredServers = "";

            Client.Connect(settings.PCAddress ?? "");
        }

        /// <summary>Follows what becomes of a client's connection.</summary>
        private void WatchConnection(VoiceClient watched)
        {
            watched.Connected += address => platform.Run(() =>
            {
                if (Client != watched || !watched.IsConnected)
                {
                    return;
                }

                // it may have been found, and not entered
                SaveAddress(address);

                platform.CloseServerOffer();
            });

            watched.SeveralFound += servers => platform.Run(() =>
            {
                if (Client == watched)
                {
                    OfferServers(servers);
                }
            });
        }

        /// <summary>Has the player choose a server, unless they're busy with that or didn't want any of these.</summary>
        private void OfferServers(IReadOnlyList<FoundServer> servers)
        {
            string offered = string.Join(' ', servers.Select(server => server.Id));

            if (!isVisible || Client.IsConnected || offered == offeredServers || platform.IsAskingConnection)
            {
                return;
            }

            offeredServers = offered;

            platform.CloseServerOffer();

            platform.OfferServers(servers, server =>
            {
                SaveAddress(server.Address);

                Connect();
            });
        }

        private void SaveAddress(string address)
        {
            string? known = address.Length > 0 ? address : null;

            if (settings.PCAddress == known)
            {
                return;
            }

            settings.PCAddress = known;

            SaveSettings();
        }

        /// <summary>Remembers the PC's address, if there is one, and what the device is for, and connects.</summary>
        private void SetConnection(string address, bool isDisplayOnly)
        {
            bool isOtherUse = isDisplayOnly != IsDisplayOnly;

            SaveAddress(address);

            if (!isOtherUse)
            {
                Connect();

                return;
            }

            settings.IsDisplayOnly = isDisplayOnly;

            // it was the PC's game before, and stays that
            settings.IsFromPC = true;

            SaveSettings();

            ChangeUse();
        }

        /// <summary>Starts again as what the device is for now.</summary>
        private void ChangeUse()
        {
            platform.StopMicrophone();
            Client.Disconnect();

            voice?.Dispose();
            voice = null;

            CreateScreen();

            StartMicrophone();

            Connect();
        }
    }
}
