using UILayout;
using ZorkML.Remote;

namespace ZorkML.UI
{
    /// <summary>
    /// The app, the same on a phone and in a window on the PC: what differs is up to the <see cref="IPhonePlatform"/>. It plays games
    /// itself, and goes on where the player left them. It can also play from a PC: then, on a phone, it listens as long as it's on the
    /// screen, and in the background it hears nothing. The player can also type there, and then it doesn't listen at all. On a TV, or
    /// if the player wants, it only shows the PC's game: the text and the map.
    /// </summary>
    public class PhoneApp
    {
        // for a game to end, when the app does
        private static readonly TimeSpan MaxEndTime = TimeSpan.FromSeconds(2);

        private readonly IPhonePlatform platform;
        private readonly Layout layout;
        private readonly AppSettings settings;

        // null while the device only shows the game
        private StoryScreen? screen;


        private bool isLight;
        private bool isVisible;
        private bool isClosed;

        // whether the platform's voice does what the settings say: not while the PC plays the game
        private bool isGameVoiceOn;

        // the player drags all the time: that's not the time to write a file
        private bool isMapShareSaved = true;

        // the servers that the player was asked to choose from, by their ids
        private string offeredServers = "";

        /// <param name="layout">With its images loaded, which the screens need.</param>
        /// <param name="game">Plays the games here. None has been started yet.</param>
        /// <param name="storyPath">A game to play, or null to go on with the last one.</param>
        public PhoneApp(IPhonePlatform platform, Layout layout, AppSettings settings, LocalGame game, string? storyPath = null)
        {
            this.platform = platform;
            this.layout = layout;
            this.settings = settings;

            Game = game;

            if (storyPath != null)
            {
                Game.Start(storyPath);
            }
            else if (!IsFromPC)
            {
                Game.StartLast();
            }

            Client = CreateScreen();

            // from now on, there's a screen to change
            Game.Started = ShowGame;
        }

        /// <summary>The game that's played here, if there is one.</summary>
        public LocalGame Game { get; }

        /// <summary>The connection to the PC, if that plays the Game.</summary>
        public VoiceClient Client { get; private set; }

        /// <summary>Whether this device only shows the game: a TV, unless the player wants something else.</summary>
        public bool IsDisplayOnly => settings.IsDisplayOnly ?? platform.IsTv;

        /// <summary>Whether it's a PC that plays the Game.</summary>
        private bool IsFromPC => IsDisplayOnly || settings.IsFromPC;

        /// <summary>Whether the player types, and doesn't talk, while playing from the PC.</summary>
        private bool IsTypingToPC => IsFromPC && !IsDisplayOnly && (settings.IsTyping || !platform.CanTalk);

        /// <summary>Whether there's something to type into.</summary>
        private bool IsTyping => IsFromPC ? IsTypingToPC : Game.Runner is { IsFinished: false };

        /// <summary>Whether the game waits for a single key, and not for a line.</summary>
        public bool WantsKey => IsFromPC ? Client.WantsKey : Game.WantsKey;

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
            platform.GameVoice?.StopReading();
            Client.Disconnect();

            SaveMapShare();
        }

        /// <summary>Ends everything. The game's place is kept.</summary>
        /// <param name="maxTime">For the game to end; null for the usual, short time.</param>
        public void Close(TimeSpan? maxTime = null)
        {
            isClosed = true;

            SaveMapShare();

            Client.Disconnect();
            Game.Leave(maxTime ?? MaxEndTime);
        }

        /// <summary>The player has typed something of a line in the app's text box: they don't need help with their last one any
        /// more.</summary>
        public void DropHelp()
        {
            if (IsFromPC)
            {
                Client.DropHelp();

                return;
            }

            Game.Runner?.DropHelp();
        }

        /// <summary>Sends a line that the player typed.</summary>
        /// <returns>Whether the game took it.</returns>
        public bool SendLine(string line)
        {
            if (IsFromPC)
            {
                return Client.SendLine(line);
            }

            platform.GameVoice?.StopReading();

            return Game.Send(line);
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

            platform.GameVoice?.StopReading();

            Game.Send(key);
        }

        /// <summary>Changes between typing and talking to the PC, and remembers it.</summary>
        public void SetTyping(bool isTyping)
        {
            settings.IsTyping = isTyping;

            Game.SaveSettings();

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

        /// <summary>Whether what the player says is wanted: by the PC, or by the game here.</summary>
        private bool IsMicrophoneWanted => IsFromPC ? !IsDisplayOnly && !IsTyping : platform.GameVoice?.IsListening == true;

        /// <summary>Listens, if this is the time for it. To be called when the app is allowed to, too.</summary>
        public void StartMicrophone()
        {
            if (isVisible && IsMicrophoneWanted)
            {
                platform.StartMicrophone();
            }
        }

        /// <summary>To be called when the microphone can't be used.</summary>
        /// <param name="problem">What to tell the player.</param>
        public void ShowMicrophoneProblem(string problem)
        {
            if (IsFromPC)
            {
                Client.Show(problem);

                return;
            }

            SetListening(false);

            AddNote($"({problem})");
        }

        /// <summary>Passes on what the platform's microphone hears, on its thread.</summary>
        public void Listen(short[] samples)
        {
            if (IsFromPC)
            {
                Client.Write(samples);
            }
            else
            {
                (platform.GameVoice as PhoneVoice)?.Listen(samples);
            }
        }

        /// <summary>To be called when the system's colors may have changed.</summary>
        public void UpdateTheme()
        {
            if (IsLightWanted == isLight)
            {
                return;
            }

            if (screen == null)
            {
                ChangeUse();

                return;
            }

            ApplyTheme();

            screen.ChangeColors(CreateBar(screen.Bar.Games.Shown), Colors);

            UpdateScreen();

            layout.UpdateLayout();
        }

        /// <summary>Adds a note to the story, if there is one.</summary>
        public void AddNote(string note) => screen?.AddNote(note);

        /// <summary>Uses another games folder from now on. Null for the usual one.</summary>
        public void SetGamesFolder(string? folder)
        {
            Game.SetFolder(folder);

            if (screen != null)
            {
                screen.Bar.Games.Library = Game.Library;
            }
        }

        /// <summary>Changes to other colors, remembers them, and shows the settings again in them. The ones that are open have the old
        /// colors, and must be closed before.</summary>
        public void SetTheme(AppTheme theme)
        {
            settings.Theme = theme;

            Game.SaveSettings();

            UpdateTheme();

            ShowSettings();
        }

        /// <summary>Copies a story file, or a zip with one, to the games, and plays it.</summary>
        /// <param name="name">What the file is called.</param>
        /// <param name="read">Reads it, on another thread. It throws an <see cref="IOException"/> or an
        /// <see cref="UnauthorizedAccessException"/> if it can't.</param>
        public async void AddGame(string name, Func<byte[]> read)
        {
            GameInstaller installer = new(Game.Library);
            Task<IReadOnlyList<string>> installing = Task.Run(() => installer.InstallFile(name, read()));

            // what went wrong is told below
            await ((Task)installing).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

            platform.Run(() =>
            {
                if (!isClosed)
                {
                    Game.Add(() => installing.GetAwaiter().GetResult());
                }
            });
        }

        /// <summary>Asks for the PC's address, and what this device is for.</summary>
        public void AskConnection() => platform.AskConnection(settings.PCAddress ?? "", IsDisplayOnly, SetConnection);

        /// <summary>Makes the client and the screen for what the device is for.</summary>
        private VoiceClient CreateScreen()
        {
            // first: what's made below takes the colors
            ApplyTheme();

            // a screen for a game that's played here says more
            platform.ShowListening(ListeningState.Off);

            UpdateGameVoice();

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

            if (IsMicrophoneWanted)
            {
                platform.AskForMicrophone();
            }

            return Client;
        }

        private void ApplyTheme()
        {
            isLight = IsLightWanted;

            (isLight ? ThemeColors.Light : ThemeColors.Dark).ApplyTo(layout.Theme);

            platform.PrepareScreen(IsDisplayOnly, IsFromPC, isLight);
        }

        /// <summary>Has the platform's voice read and listen as the player wants it, but only to a game that's played here.</summary>
        private void UpdateGameVoice()
        {
            bool isWanted = !IsFromPC;

            // It isn't told again for every game: something may be missing, and it would say so each time
            if (platform.GameVoice is not IGameVoice gameVoice || isGameVoiceOn == isWanted)
            {
                return;
            }

            isGameVoiceOn = isWanted;

            gameVoice.SetReading(isWanted && settings.IsReadingAloud);
            gameVoice.SetListening(isWanted && settings.IsListening);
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

            IPhoneSpeaker? speaker = platform.CreateSpeaker();

            VoiceClient client = new(platform.OwnVoice, speaker)
            {
                Settings = VoiceSettings.Parse(settings.PhoneVoice ?? "") ?? new VoiceSettings(),
                IsTyping = IsTypingToPC,
            };

            if (speaker != null)
            {
                speaker.Failed += client.Show;
            }

            WatchConnection(client);

            return client;
        }

        private PhoneScreen CreatePCScreen() =>
            new(CreateBar(GameList.FirstValue), Client, Colors, Options, () => settings.PCAddress ?? "", AskConnection, () => SetTyping(true),
                SetVoice, platform.CanTalk);

        private LocalScreen CreateLocalScreen() =>
            new(CreateBar(Game.StoryPath), Game, ShowTextBox, Colors, Options, platform.GameVoice, platform.AskForSave,
                () => settings.IsDevMode, platform.ShowListening);

        private StoryOptions Options => new(platform.IsForTouch, !platform.HasTextBox, GetMapShare, SetMapShare, settings.MapZoom, SetMapZoom);

        private GameBar CreateBar(string? shownGame)
        {
            // the PC reads and listens itself
            bool hasVoice = platform.GameVoice != null && !IsFromPC;

            BarActions actions = new(ChangeGame, FindGames, ShowMap, ShowSettings)
            {
                OpenFolder = platform.ShowFolder != null ? OpenGameFolder : null,
                SetReading = hasVoice ? SetReading : null,
                SetListening = hasVoice && platform.GameVoice!.CanListen ? SetListening : null,
            };

            return new GameBar(Game.Library, shownGame, actions, platform.IsForTouch, canPlayFromPC: true)
            {
                IsReadingOn = platform.GameVoice?.IsReading == true,
                IsListeningOn = platform.GameVoice?.IsListening == true,
            };
        }

        /// <summary>Shows the folder of the game being played, or of all games.</summary>
        private void OpenGameFolder() =>
            platform.ShowFolder?.Invoke(Game.StoryPath is string path ? Path.GetDirectoryName(path)! : Game.Library.Folder);

        private void SetReading(bool isOn)
        {
            settings.IsReadingAloud = isOn;

            platform.GameVoice?.SetReading(isOn);

            Game.SaveSettings();
        }

        private void SetListening(bool isOn)
        {
            settings.IsListening = isOn;

            platform.GameVoice?.SetListening(isOn);

            Game.SaveSettings();

            if (IsMicrophoneWanted)
            {
                platform.AskForMicrophone();

                StartMicrophone();
            }
            else
            {
                platform.StopMicrophone();
            }
        }

        /// <summary>Plays a game here, or goes over to the PC's.</summary>
        private void ChangeGame(string path)
        {
            if (path != GameList.FirstValue)
            {
                Game.Start(path);

                return;
            }

            // its place is kept
            Game.Leave(MaxEndTime);

            settings.IsFromPC = true;

            Game.SaveSettings();

            ShowGame();
        }

        /// <summary>Shows the game that's played now, here or on the PC.</summary>
        private void ShowGame()
        {
            platform.ClearTextBox();
            platform.GameVoice?.StopReading();

            ChangeUse();
        }

        private void FindGames()
        {
            platform.CloseKeyboard();

            Game.Find(platform.ChooseStory);
        }

        /// <summary>Shows the map or hides it, and remembers it.</summary>
        private void ShowMap(bool isShown)
        {
            settings.IsMapShown = isShown;

            Game.SaveSettings();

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

            layout.ShowPopup(platform.CreateSettings() ?? new PhoneSettingsDialog(settings.Theme, SetTheme, CreateVoiceOptions(),
                settings.IsDevMode, SetDevMode));
        }

        private void SetDevMode(bool isOn)
        {
            settings.IsDevMode = isOn;

            Game.SaveSettings();
        }

        /// <summary>Makes the options for reading a game that's played here. A PC's game has its own.</summary>
        private VoiceOptions? CreateVoiceOptions()
        {
            if (IsFromPC || platform.GameVoice is not PhoneVoice reader)
            {
                return null;
            }

            return new VoiceOptions(reader.Models, reader.Settings, _ => reader.Narrators, _ => "Default", changed =>
            {
                changed.ApplyTo(settings);

                Game.SaveSettings();

                reader.Settings = changed;
            });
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

            Game.SaveSettings();

            Client.Settings = voiceSettings;
        }

        /// <summary>How much of the screen the player gave the map, or null if they left it.</summary>
        /// <param name="isBeside">On a screen that's wider than high.</param>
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

            isMapShareSaved = false;
        }

        private void SetMapZoom(float zoom)
        {
            settings.MapZoom = zoom;

            isMapShareSaved = false;
        }

        /// <summary>Saves how the player has the map, if that has changed.</summary>
        private void SaveMapShare()
        {
            if (isMapShareSaved)
            {
                return;
            }

            isMapShareSaved = true;

            Game.SaveSettings();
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

            Game.SaveSettings();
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

            Game.SaveSettings();

            ChangeUse();
        }

        /// <summary>Starts again as what the device is for now.</summary>
        private void ChangeUse()
        {
            platform.StopMicrophone();
            Client.Disconnect();

            CreateScreen();

            StartMicrophone();

            Connect();
        }
    }
}
