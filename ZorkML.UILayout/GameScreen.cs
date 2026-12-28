using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using UILayout;
using ZorkML.Voice;

namespace ZorkML.UILayout
{
    /// <summary>
    /// The window's contents: a bar to choose a game with, the game's status line and upper window, and the game's text in
    /// a <see cref="ConsoleView"/>, which ends with a "> " prompt to type at, as in a traditional console, with the map
    /// beside it. Each frame it takes the <see cref="GameRunner"/>'s new output.
    /// </summary>
    /// <remarks>
    /// Typed text comes here (<see cref="HandleTextInput"/>): nothing in the window takes the keyboard focus, so the
    /// layout gives it to the root. The line being typed is the console's tail; while the game or the model is busy,
    /// or the game wants a single key, the tail says so instead. When there's more new text than fits, the console
    /// pauses at each screenful, and the next key only continues. What's said (<see cref="VoiceControl"/>) is shown as if it
    /// had been typed.
    /// <para>For other colors, everything is made again but the <see cref="ConsoleView"/> and the <see cref="MapView"/>,
    /// which have what the player sees of the game (<see cref="SetLightMode"/>).</para>
    /// </remarks>
    public class GameScreen : VerticalStack
    {
        private const string Prompt = "> ";
        private const string ThinkingText = "Thinking...";
        private const string KeyText = "Press a key";
        private const string HearingText = "...";

        private const string SaveFilesName = "Saved Games";
        private static readonly string SaveFilesPattern = SaveFile.Extension.TrimStart('.');

        // the console's part of the width, until the divider is dragged
        private const float ConsoleShare = 0.6f;

        // fits most file names; longer ones are cut short
        private const float GameListWidth = 300;

        private readonly AppSettings settings;
        private readonly PlayOptions options;
        private readonly VoiceControl voice;
        private readonly ModelStore store;
        private readonly ModelDownloads downloads;
        private readonly LlamaServer server;
        private readonly IfdbClient ifdb = new();

        // models that have been downloaded, to be used from now on
        private readonly ConcurrentQueue<ModelKind> newModels = new();

        private readonly ConsoleView console;
        private readonly MapView map;
        private readonly CommandHistory history = new();

        // made again for other colors
        private GameList gameList;
        private ImageToggleButton readButton;
        private ImageToggleButton listenButton;
        private UpperWindowView upperWindow;
        private HorizontalSplitPanel split;

        private GameColors colors;

        // the game text's fonts (Inter regular and italic, from our image sheets; see the project file)
        private readonly UIFont gameFont;
        private readonly UIFont italicFont;

        // one for each game played: a new one is started when another game is chosen
        private GameRunner runner = new();

        // the line being typed, and where in it the cursor is
        private string input = "";
        private int cursor;

        // whether this game's runner can take speech
        private bool isSpeechEnabled;

        // what the console's tail shows, so it's set only when that changes
        private string? shownTail;

        public GameScreen(AppSettings settings, GameLibrary library, PlayOptions options, VoiceControl voice, ModelStore store,
                          ModelDownloads downloads, LlamaServer server)
        {
            this.settings = settings;
            this.options = options;
            this.voice = voice;
            this.store = store;
            this.downloads = downloads;
            this.server = server;

            downloads.Completed += newModels.Enqueue;

            voice.Prompt = () => runner.SpeechPrompt;

            Layout layout = Layout.Current;

            gameFont = layout.GetFont("GameFont");
            italicFont = layout.GetFont("GameFontItalic");

            HorizontalAlignment = EHorizontalAlignment.Stretch;
            VerticalAlignment = EVerticalAlignment.Stretch;

            console = new ConsoleView
            {
                Margin = new LayoutPadding(8, 4),
                TextFont = gameFont,
            };

            map = new MapView
            {
                RoomMoved = (room, dx, dy) =>
                {
                    runner.MoveRoom(room, dx, dy);
                    map!.SetMap(runner.Map);
                },
                RoomUnpinned = room =>
                {
                    runner.UnpinRoom(room);
                    map!.SetMap(runner.Map);
                },
            };

            Build(library);

            runner.ShowMessage(OutputKind.Info, WelcomeText);

            voice.SetReading(settings.IsReadingAloud);
            voice.SetListening(settings.IsListening);

            // while the player chooses a game
            PreloadModel();
        }

        /// <summary>Makes everything but the console and the map, and puts those in it, in the colors that are set.</summary>
        [MemberNotNull(nameof(gameList), nameof(readButton), nameof(listenButton), nameof(upperWindow), nameof(split), nameof(colors))]
        private void Build(GameLibrary library)
        {
            Layout layout = Layout.Current;
            UITheme theme = layout.Theme;

            // from before, if this isn't the first time
            string? shownGame = gameList?.Shown;
            float? share = split?.Share;

            ThemeColors themeColors = settings.IsLightMode ? ThemeColors.Light : ThemeColors.Dark;

            // first: what's made below takes them
            themeColors.ApplyTo(theme);

            colors = GameColors.For(themeColors, settings.IsLightMode);

            BackgroundColor = theme.Background;

            console.PauseColor = theme.Accent;
            console.CursorColor = colors.Player;
            map.BackgroundColor = theme.Background;

            Children.Clear();

            HorizontalStack bar = new()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                Padding = new LayoutPadding(8, 4),
                ChildSpacing = 8,
            };
            Children.Add(bar);

            bar.Children.Add(new TextBlock("Game:") { VerticalAlignment = EVerticalAlignment.Center });

            gameList = new GameList(library)
            {
                HorizontalAlignment = EHorizontalAlignment.Left,
                DesiredWidth = GameListWidth,
            };
            gameList.ShowGame(shownGame);
            gameList.SelectAction = () => ChangeGame(gameList.Value);
            bar.Children.Add(gameList);

            bar.Children.Add(new ImageButton(Icons.FileOpen)
            {
                ToolTip = "Open a game from another folder",
                ClickAction = OpenGame,
            });

            bar.Children.Add(new ImageButton(Icons.Folder)
            {
                ToolTip = "Open the game's folder, with its saves and what else came with it",
                ClickAction = OpenGameFolder,
            });

            bar.Children.Add(new TextButton("Find Games...", FindGames)
            {
                ToolTip = "Find and download games from the Interactive Fiction Database",
                VerticalAlignment = EVerticalAlignment.Stretch,
            });

            // the rest are at the right edge
            bar.Children.Add(new UIElement { HorizontalAlignment = EHorizontalAlignment.Stretch });

            // the game's status line and upper window, at the top as in any interpreter; hidden while there's none
            upperWindow = new UpperWindowView(layout.GetFont("MonoFont"), layout.GetFont("SmallMonoFont"))
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                Padding = new LayoutPadding(8, 4),
                BackgroundColor = theme.Surface,
                Visible = false,
            };
            upperWindow.SetLines(runner.UpperWindow);
            Children.Add(upperWindow);

            readButton = new ImageToggleButton("IconSpeaker", "IconSpeaker")
            {
                ToolTip = "Read the text aloud (Esc stops)",
            };
            readButton.SetPressed(voice.IsReading);
            readButton.ClickAction = () => SetReading(readButton.IsPressed);
            bar.Children.Add(readButton);

            listenButton = new ImageToggleButton("IconMicrophone", "IconMicrophone")
            {
                ToolTip = "Listen for what you say",
            };
            listenButton.SetPressed(voice.IsListening);
            listenButton.ClickAction = () => SetListening(listenButton.IsPressed);
            bar.Children.Add(listenButton);

            TextToggleButton mapButton = new("Map", "Map")
            {
                ToolTip = "Show or hide the map of where you've been",
            };
            mapButton.SetPressed(map.Visible);
            bar.Children.Add(mapButton);

            bar.Children.Add(new ImageButton(Icons.Settings)
            {
                ToolTip = "Settings",
                ClickAction = ShowSettings,
            });

            HorizontalStack middle = new()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Stretch,
            };

            split = new HorizontalSplitPanel(middle, map)
            {
                DefaultShare = ConsoleShare,
                MinFirstSize = 300,
                MinSecondSize = 150,
            };
            if (share != null)
            {
                split.Share = share;
            }

            Children.Add(split);

            mapButton.ClickAction = () =>
            {
                map.Visible = mapButton.IsPressed;

                split.UpdateContentLayout();
                split.InvalidateVisual();
            };

            middle.Children.Add(console);

            VerticalScrollBarWithArrows scrollBar = new();
            middle.Children.Add(scrollBar);
            console.SetScrollBar(scrollBar.ScrollBar);
        }

        /// <summary>Changes to light or dark colors, with the settings still open.</summary>
        private void SetLightMode(bool isLight)
        {
            GameColors before = colors;

            settings.IsLightMode = isLight;

            Build(gameList.Library);

            console.ReplaceColors(new Dictionary<UIColor, UIColor>
            {
                [before.Game] = colors.Game,
                [before.Heading] = colors.Heading,
                [before.Player] = colors.Player,
                [before.Reply] = colors.Reply,
                [before.Info] = colors.Info,
                [before.Error] = colors.Error,
            });

            shownTail = null;

            UpdateTail();

            Layout.Current.UpdateLayout();

            SaveSettings();

            // the old one has the old colors
            ShowSettings();
        }

        private void ShowSettings() => Layout.Current.ShowPopup(
            new SettingsDialog(settings, voice, store, downloads, gameList.Library.Folder, SetGamesFolder, SetLightMode, UseModel,
                               SaveSettings));

        /// <summary>Uses a model that wasn't there before, or is another one now.</summary>
        private void UseModel(ModelKind kind)
        {
            SaveSettings();

            if (kind != ModelKind.LanguageModel)
            {
                voice.UseNewModel(kind);

                return;
            }

            PreloadModel();
        }

        /// <summary>Loads the language model in the background, so that it's ready for the first question.</summary>
        private void PreloadModel()
        {
            if (!options.IsDirect)
            {
                _ = Task.Run(server.PreloadAsync);
            }
        }

        /// <summary>Called with the name of a game when it's started.</summary>
        public Action<string>? GameStarted { get; set; }

        private string WelcomeText => gameList.Library.GetGames().Count > 0
            ? "Choose a game at the top."
            : $"There are no games in {gameList.Library.Folder}. Press \"Find Games\" at the top to download one, " +
              "put story files (such as .z3 or .z5) there, or use the button beside the list to open one from another folder.";

        /// <summary>Leaves the game being played, if any, and starts another one.</summary>
        public void StartGame(string storyPath)
        {
            GameRunner previous = runner;

            runner = new GameRunner();
            runner.Start(storyPath, options.IsDirect ? null : server, options.IsCheating, previous);

            voice.StopReading();
            isSpeechEnabled = false;

            input = "";
            cursor = 0;

            console.Clear();
            gameList.ShowGame(storyPath);

            GameStarted?.Invoke(gameList.Library.NameOf(storyPath));
        }

        /// <summary>Shows an error, while no game is being played.</summary>
        public void ShowError(string message)
        {
            runner = new GameRunner();
            runner.ShowMessage(OutputKind.Error, message);
        }

        /// <summary>Winds down the game being played (see <see cref="GameRunner.Stop"/>).</summary>
        public void Stop(TimeSpan timeout) => runner.Stop(timeout);

        private void OpenGame()
        {
            string? path = Layout.Current.GetFile(gameList.Library.Folder, "Story Files", string.Join(",", GameLibrary.Extensions));

            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            if (gameList.Library.Contains(path))
            {
                ChangeGame(path);
            }
            else
            {
                AskToLeave(() => AskToAdd(path));
            }
        }

        /// <summary>
        /// Asks whether a game from another folder is to be added to the games folder, and starts it there or where it is. If it's
        /// in the games folder already, it only offers to play that one.
        /// </summary>
        private void AskToAdd(string storyPath)
        {
            if (FindSame(storyPath) is LibraryGame same)
            {
                Layout.Current.ShowPopup(new InputDialog(new TextBlock($"This game is already in your games, as {same.Name}."),
                    new DialogInput { Text = "Play", CloseOnInput = true, IsPrimary = true, Action = () => StartGame(same.Path) },
                    new DialogInput { Text = "Cancel", CloseOnInput = true, IsCancel = true }));

                return;
            }

            VerticalStack question = new() { ChildSpacing = 4 };
            question.Children.Add(new TextBlock($"Add {Path.GetFileNameWithoutExtension(storyPath)} to your games?"));
            question.Children.Add(new TextBlock("It will be copied to your games folder, with any saves it has."));

            Layout.Current.ShowPopup(new InputDialog(question,
                new DialogInput { Text = "Add and Play", CloseOnInput = true, IsPrimary = true, Action = () => AddAndStart(storyPath) },
                new DialogInput { Text = "Only Play", CloseOnInput = true, Action = () => StartGame(storyPath) },
                new DialogInput { Text = "Cancel", CloseOnInput = true, IsCancel = true }));
        }

        private LibraryGame? FindSame(string storyPath)
        {
            try
            {
                return gameList.Library.FindSame(storyPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // if that's a problem, adding or playing it says so
                return null;
            }
        }

        private void AddAndStart(string storyPath)
        {
            string path;

            try
            {
                path = new GameInstaller(gameList.Library).InstallCopy(storyPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                VerticalStack message = new() { ChildSpacing = 4 };
                message.Children.Add(new TextBlock("The game couldn't be added."));
                message.Children.Add(new TextBlock(ex.Message));

                Layout.Current.ShowPopup(new InputDialog(message,
                    new DialogInput { Text = "Close", CloseOnInput = true, IsPrimary = true, IsCancel = true }));

                return;
            }

            StartGame(path);
        }

        /// <summary>Shows the folder of the game being played, or of all games, in the system's file manager.</summary>
        private void OpenGameFolder() =>
            Layout.Current.OpenExternal(gameList.Shown is string path ? Path.GetDirectoryName(path)! : gameList.Library.Folder);

        private void FindGames() => Layout.Current.ShowPopup(new FindGamesDialog(ifdb, gameList.Library, ChangeGame));

        /// <summary>Starts a game that the player chose, after asking if that loses something.</summary>
        private void ChangeGame(string storyPath) => AskToLeave(() => StartGame(storyPath));

        /// <summary>Goes on to another game, after asking if that loses something.</summary>
        private void AskToLeave(Action goOn)
        {
            if (runner.IsFinished || !runner.HasInput)
            {
                goOn();

                return;
            }

            // until it's settled, the list shows what's being played
            string? current = gameList.Shown;

            gameList.ShowGame(current);

            TextBlock question = new($"Leave {gameList.Library.NameOf(current!)}? What you did since your last SAVE will be lost.");

            Layout.Current.ShowPopup(new InputDialog(question,
                new DialogInput { Text = "Leave Game", CloseOnInput = true, Action = goOn },
                new DialogInput { Text = "Cancel", CloseOnInput = true, IsPrimary = true, IsCancel = true }));
        }

        /// <summary>Asks for the file that the game wants to save to or to restore from.</summary>
        private static void AskForFile(SaveQuestion question)
        {
            SaveRequest request = question.Request;

            try
            {
                // the dialogs can only start in a folder that's there
                Directory.CreateDirectory(request.Folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // then they start somewhere else
            }

            if (request.IsSaving)
            {
                question.Answer(Layout.Current.GetSaveFile(request.Folder, request.SuggestedName, SaveFilesName, SaveFilesPattern));

                return;
            }

            if (request.Latest == null)
            {
                question.Answer(ChooseSave(request.Folder));

                return;
            }

            // The system's dialog can't start with a file chosen, so the latest is offered first
            string name = Path.GetFileNameWithoutExtension(request.Latest);
            DateTime time = File.GetLastWriteTime(request.Latest);

            VerticalStack contents = new() { ChildSpacing = 4 };
            contents.Children.Add(new TextBlock("Restore your latest save?"));
            contents.Children.Add(new TextBlock(name));
            contents.Children.Add(new TextBlock($"{time:f}"));

            Layout.Current.ShowPopup(new InputDialog(contents,
                new DialogInput { Text = "Restore", CloseOnInput = true, IsPrimary = true, Action = () => question.Answer(request.Latest) },
                new DialogInput { Text = "Choose Another", CloseOnInput = true, Action = () => question.Answer(ChooseSave(request.Folder)) },
                new DialogInput { Text = "Cancel", CloseOnInput = true, IsCancel = true, Action = () => question.Answer(null) }));
        }

        private static string? ChooseSave(string folder)
        {
            string? path = Layout.Current.GetFile(folder, SaveFilesName, SaveFilesPattern);

            return string.IsNullOrEmpty(path) ? null : path;
        }

        private void SetGamesFolder(string? folder)
        {
            settings.GamesFolder = folder;

            gameList.Library = new GameLibrary(folder);

            SaveSettings();
        }

        private void SetReading(bool isOn)
        {
            settings.IsReadingAloud = isOn;

            voice.SetReading(isOn);

            SaveSettings();
        }

        private void SetListening(bool isOn)
        {
            settings.IsListening = isOn;

            voice.SetListening(isOn);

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
                Layout.Current.ShowContinuePopup($"The settings can't be saved: {ex.Message}");
            }
        }

        public override void HandleInput(InputManager inputManager)
        {
            UpdateVoice();

            while (runner.TryTakeOutput(out OutputEntry entry))
            {
                ShowOutput(entry);

                if (entry.Speech.Length > 0)
                {
                    voice.Read(entry.Speech);
                }
            }

            // Not while Enter is still down from the command: a dialog of the system's would get the rest of that key press
            if (!inputManager.IsKeyDown(InputKey.Enter) && runner.TryTakeSaveQuestion(out SaveQuestion? question))
            {
                AskForFile(question);
            }

            // a change in its height moves everything below it
            if (upperWindow.SetLines(runner.UpperWindow))
            {
                Layout.Current.UpdateLayout();
            }

            map.SetMap(runner.Map);

            // once it has ended, it can be chosen again
            if (runner.IsFinished && gameList.Shown != null)
            {
                gameList.ShowGame(null);
            }

            HandleEditingKeys(inputManager);

            base.HandleInput(inputManager);

            UpdateTail();
        }

        /// <summary>Takes what the player said, and shows how it's going.</summary>
        private void UpdateVoice()
        {
            while (newModels.TryDequeue(out ModelKind kind))
            {
                console.AddText($"({ModelStore.NameOf(kind)} has been downloaded.)", colors.Info);

                UseModel(kind);
            }

            while (voice.TryTakeMessage(out string? message))
            {
                console.AddText($"({message})", colors.Info);
            }

            // they go off by themselves if something is missing
            if (readButton.IsPressed != voice.IsReading)
            {
                readButton.SetPressed(voice.IsReading);
            }

            if (listenButton.IsPressed != voice.IsListening)
            {
                listenButton.SetPressed(voice.IsListening);
            }

            if (!isSpeechEnabled && voice.Vocabulary is Vocabulary vocabulary)
            {
                isSpeechEnabled = true;

                runner.EnableSpeech(vocabulary);
            }

            while (voice.TryTakeHeard(out VoiceControl.HeardText? heard))
            {
                runner.SubmitSpeech(heard!.Text, heard.Utterance.WhileSpeaking, () =>
                {
                    // as entering a command does
                    voice.StopReading();

                    voice.LearnVoice(heard.Utterance);
                });
            }
        }

        public override bool HandleTextInput(char c)
        {
            voice.NoteTyping();

            // control characters (backspace, enter and so on) come as keys, in HandleEditingKeys
            if (char.IsControl(c))
            {
                return true;
            }

            // first, whatever the game is doing: its last text can be long too
            if (console.IsPaused)
            {
                console.Continue();

                return true;
            }

            if (runner.IsFinished || runner.IsBusy)
            {
                return true;
            }

            // a single key goes at once
            if (runner.WantsKey)
            {
                console.MarkRead();

                runner.Submit(c.ToString());

                return true;
            }

            if (!gameFont.HasGlyph(c))
            {
                return true;
            }

            input = input.Insert(cursor, c.ToString());
            cursor++;

            console.MarkRead();
            console.ScrollToEnd();

            return true;
        }

        // Editing the line at the prompt: the cursor keys, Home and End, Backspace and Delete, Up and Down for the
        // lines entered before, and Enter. Home and End come first: on a Mac they're also Cmd with Left and Right
        private void HandleEditingKeys(InputManager inputManager)
        {
            if (inputManager.WasPressed("Cancel"))
            {
                voice.StopReading();
            }

            if (console.IsPaused)
            {
                // Enter (others come as text)
                if (inputManager.WasPressed("TextEnter"))
                {
                    console.Continue();
                }

                return;
            }

            if (runner.IsFinished || runner.IsBusy)
            {
                return;
            }

            if (runner.WantsKey)
            {
                // Enter as the key (others come as text)
                if (inputManager.WasPressed("TextEnter"))
                {
                    console.MarkRead();

                    runner.Submit("");
                }

                return;
            }

            if (inputManager.WasPressed("TextEnter"))
            {
                SubmitInput();
            }
            else if (inputManager.WasPressed("TextHome"))
            {
                cursor = 0;
            }
            else if (inputManager.WasPressed("TextEnd"))
            {
                cursor = input.Length;
            }
            else if (inputManager.WasPressed("TextLeft"))
            {
                cursor = Math.Max(0, cursor - 1);
            }
            else if (inputManager.WasPressed("TextRight"))
            {
                cursor = Math.Min(input.Length, cursor + 1);
            }
            else if (inputManager.WasPressed("TextDelete"))
            {
                if (cursor > 0)
                {
                    input = input.Remove(cursor - 1, 1);
                    cursor--;
                }
            }
            else if (inputManager.WasPressed("TextDeleteForward"))
            {
                if (cursor < input.Length)
                {
                    input = input.Remove(cursor, 1);
                }
            }
            else if (inputManager.WasPressed("NavUp"))
            {
                SetInput(history.Previous(input));
            }
            else if (inputManager.WasPressed("NavDown"))
            {
                SetInput(history.Next());
            }
        }

        private void SetInput(string? text)
        {
            if (text == null)
            {
                return;
            }

            input = text;
            cursor = text.Length;

            console.MarkRead();
            console.ScrollToEnd();
        }

        private void SubmitInput()
        {
            string line = input.Trim();

            input = "";
            cursor = 0;

            console.ScrollToEnd();

            if (line.Length == 0)
            {
                return;
            }

            voice.StopReading();

            ShowPlayerLine(line);

            runner.Submit(line);
        }

        /// <summary>Adds a line of the player's as it looked at the prompt.</summary>
        private void ShowPlayerLine(string line)
        {
            history.Add(line);

            console.AddText("", colors.Game);

            // a long answer pauses with the line at the top
            console.MarkRead();
            console.AddText(Prompt + line, colors.Player);
        }

        /// <summary>
        /// The console's last line, after a blank one: the prompt with what's being typed, or what the game is doing
        /// instead ("Thinking...", "Press a key"); nothing once the game has ended.
        /// </summary>
        private void UpdateTail()
        {
            string? text = null;
            int at = -1;
            UIColor color = colors.Player;

            if (runner.IsFinished)
            {
                text = null;
            }
            else if (runner.IsBusy || runner.WantsKey)
            {
                text = "\n" + (runner.IsBusy ? ThinkingText : KeyText);
                color = colors.Info;
            }
            else if (voice.IsHearing && input.Length == 0)
            {
                text = "\n" + Prompt + HearingText;
                color = colors.Info;
            }
            else
            {
                text = "\n" + Prompt + input;
                at = 1 + Prompt.Length + cursor;
            }

            string shown = $"{text}|{at}";

            if (shown == shownTail)
            {
                return;
            }

            shownTail = shown;

            console.SetTail(text == null ? null : [new ConsoleSegment(text, color)], at);
        }

        /// <summary>
        /// Adds output to the console: in its kind's colour, with the game's bold text (such as room headings) in the
        /// heading colour, and its italic text in the italic font.
        /// </summary>
        private void ShowOutput(OutputEntry entry)
        {
            if (entry.Kind == OutputKind.Player)
            {
                console.ScrollToEnd();

                ShowPlayerLine(entry.Text.Text);

                return;
            }

            UIColor color = ColorFor(entry.Kind);
            ZText text = entry.Text;

            if (text.Runs.Count == 0)
            {
                console.AddText(text.Text, color);

                return;
            }

            List<ConsoleSegment> segments = new(text.Runs.Count);

            foreach (ZTextRun run in text.Runs)
            {
                bool isBold = (run.Style & ZTextStyle.Bold) != 0;
                bool isItalic = (run.Style & ZTextStyle.Italic) != 0;

                // bold (room headings, mostly) is shown by colour alone; bold and italic, as italic in that colour
                UIFont font = isItalic ? italicFont : gameFont;

                segments.Add(new ConsoleSegment(text.Text.Substring(run.Start, run.Length),
                    isBold ? colors.Heading : color, font));
            }

            console.AddText(segments);
        }

        private UIColor ColorFor(OutputKind kind) => kind switch
        {
            OutputKind.Game => colors.Game,
            OutputKind.Reply => colors.Reply,
            OutputKind.Error => colors.Error,
            _ => colors.Info,
        };
    }
}
