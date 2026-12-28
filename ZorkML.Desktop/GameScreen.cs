using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using UILayout;
using ZorkML.UI;
using ZorkML.Voice;

namespace ZorkML.Desktop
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
    /// which have what the player sees of the game (<see cref="UpdateColors"/>).</para>
    /// </remarks>
    public class GameScreen : VerticalStack
    {
        private const string SaveFilesName = "Saved Games";
        private static readonly string SaveFilesPattern = SaveFile.Extension.TrimStart('.');

        // the console's part of the width, until the divider is dragged
        private const float ConsoleShare = 0.6f;

        private readonly AppSettings settings;
        private readonly PlayOptions options;
        private readonly VoiceControl voice;
        private readonly ModelStore store;
        private readonly ModelDownloads downloads;
        private readonly LlamaServer server;
        private readonly LocalGame game;

        // models that have been downloaded, to be used from now on
        private readonly ConcurrentQueue<ModelKind> newModels = new();

        private readonly ConsoleView console;
        private readonly GameText story;
        private readonly MapView map;
        private readonly PromptLine prompt;

        // made again for other colors
        private GameBar bar;
        private UpperWindowView upperWindow;
        private Section mapPanel;
        private HorizontalSplitPanel split;

        private bool isLight;

        // whether this game's runner can take speech
        private bool isSpeechEnabled;

        public GameScreen(AppSettings settings, GameLibrary library, PlayOptions options, VoiceControl voice, ModelStore store,
                          ModelDownloads downloads, LlamaServer server)
        {
            this.settings = settings;
            this.options = options;
            this.voice = voice;
            this.store = store;
            this.downloads = downloads;
            this.server = server;

            game = new LocalGame(settings, library, options.IsDirect ? null : server, options.IsCheating) { Started = ShowGame };

            downloads.Completed += newModels.Enqueue;

            voice.Prompt = () => game.Runner?.SpeechPrompt ?? "";

            HorizontalAlignment = EHorizontalAlignment.Stretch;
            VerticalAlignment = EVerticalAlignment.Stretch;

            console = new ConsoleView
            {
                Margin = new LayoutPadding(0, 0, 8, 0),
                TextFont = Layout.Current.GetFont("GameFont"),
                SelectsText = true,
                TapAction = () => prompt!.Click(),
            };

            story = new GameText(console, WantedColors);

            prompt = new PromptLine(console)
            {
                CanType = () => game.TakesInput,
                WantsKey = () => game.WantsKey,
                SendKey = key => game.Send(key),
                SendLine = line =>
                {
                    voice.StopReading();

                    game.Send(line);
                },
            };

            map = new MapView
            {
                RoomMoved = (room, dx, dy) =>
                {
                    game.Runner?.MoveRoom(room, dx, dy);
                    ShowMapOf(game.Runner);
                },
                RoomUnpinned = room =>
                {
                    game.Runner?.UnpinRoom(room);
                    ShowMapOf(game.Runner);
                },
            };

            Build();

            story.AddNote(WelcomeText);

            voice.SetReading(settings.IsReadingAloud);
            voice.SetListening(settings.IsListening);

            // while the player chooses a game
            PreloadModel();
        }

        /// <summary>Makes everything but the console and the map, and puts those in it, in the colors that are set.</summary>
        [MemberNotNull(nameof(bar), nameof(upperWindow), nameof(mapPanel), nameof(split))]
        private void Build()
        {
            Layout layout = Layout.Current;
            UITheme theme = layout.Theme;

            // from before, if this isn't the first time
            string? shownGame = bar?.Games.Shown;
            float? share = split?.Share;

            isLight = IsLightWanted;

            // first: what's made below takes them
            WantedTheme.ApplyTo(theme);

            story.SetColors(WantedColors);

            BackgroundColor = theme.Background;

            map.BackgroundColor = theme.Background;

            Children.Clear();

            bar = new GameBar(game.Library, shownGame,
                new BarActions(game.Start, FindGames, ShowMap, ShowSettings)
                {
                    OpenFolder = OpenGameFolder,
                    SetReading = SetReading,
                    SetListening = SetListening,
                },
                isForTouch: false, canPlayFromPC: false)
            {
                IsMapOn = map.Visible,
                IsReadingOn = voice.IsReading,
                IsListeningOn = voice.IsListening,
            };
            Children.Add(bar);

            // the game's status line and upper window, at the top as in any interpreter; hidden while there's none
            upperWindow = new UpperWindowView(layout.GetFont("MonoFont"), layout.GetFont("SmallMonoFont"))
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                Padding = new LayoutPadding(8, 4),
                BackgroundColor = theme.Surface,
                Visible = false,
            };
            upperWindow.SetLines(game.Runner?.UpperWindow ?? []);
            Children.Add(upperWindow);

            HorizontalStack middle = new()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Stretch,
            };

            Section textPanel = new(middle) { VerticalAlignment = EVerticalAlignment.Stretch };

            // it fills its panel, up to the outline
            mapPanel = new Section(map)
            {
                VerticalAlignment = EVerticalAlignment.Stretch,
                ContentPadding = new LayoutPadding(2),
                Visible = map.Visible,
            };

            split = new HorizontalSplitPanel(textPanel, mapPanel)
            {
                Margin = new LayoutPadding(8, 0, 8, 8),
                DefaultShare = ConsoleShare,
                MinFirstSize = 300,
                MinSecondSize = 150,
            };
            if (share != null)
            {
                split.Share = share;
            }

            Children.Add(split);

            middle.Children.Add(console);

            VerticalScrollBarWithArrows scrollBar = new();
            middle.Children.Add(scrollBar);
            console.SetScrollBar(scrollBar.ScrollBar);
        }

        private void ShowMapOf(GameRunner? runner) => map.SetMap(runner?.Map ?? MapSnapshot.Empty);

        private void ShowMap(bool isShown)
        {
            map.Visible = isShown;
            mapPanel.Visible = isShown;

            split.UpdateContentLayout();
            split.InvalidateVisual();
        }

        private bool IsLightWanted => settings.Theme == AppTheme.System ? SystemTheme.IsLight : settings.Theme == AppTheme.Light;

        private ThemeColors WantedTheme => IsLightWanted ? ThemeColors.Light : ThemeColors.Dark;

        private GameColors WantedColors => GameColors.For(WantedTheme, IsLightWanted);

        /// <summary>Changes to other colors, with the settings still open.</summary>
        private void SetTheme(AppTheme theme)
        {
            settings.Theme = theme;

            UpdateColors();

            game.SaveSettings();

            // the old one has the old colors
            ShowSettings();
        }

        /// <summary>Changes to the colors that are wanted now.</summary>
        private void UpdateColors()
        {
            Build();

            UpdateTail();

            Layout.Current.UpdateLayout();
        }

        private void ShowSettings() => Layout.Current.ShowPopup(
            new SettingsDialog(settings, voice, store, downloads, game.Library.Folder, SetGamesFolder, SetTheme, UseModel,
                               game.SaveSettings));

        /// <summary>Uses a model that wasn't there before, or is another one now.</summary>
        private void UseModel(ModelKind kind)
        {
            game.SaveSettings();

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

        private string WelcomeText => game.Library.GetGames().Count > 0
            ? "Choose a game at the top."
            : $"There are no games in {game.Library.Folder}. Press the magnifying glass at the top to find and download some, " +
              "or to open one that you have.";

        /// <summary>Starts a game, or goes on where the player left it (see <see cref="LocalGame.Start"/>).</summary>
        public void StartGame(string storyPath) => game.Start(storyPath);

        /// <summary>Goes on with the game that was played last, if it's still there.</summary>
        public void StartLastGame() => game.StartLast();

        /// <summary>Makes room for the game that has just been started.</summary>
        private void ShowGame()
        {
            string storyPath = game.StoryPath!;

            voice.StopReading();
            isSpeechEnabled = false;

            prompt.Clear();

            console.Clear();
            bar.Games.ShowGame(storyPath);

            GameStarted?.Invoke(game.Library.NameOf(storyPath));
        }

        /// <summary>Shows an error, while no game is being played.</summary>
        public void ShowError(string message)
        {
            console.Clear();

            story.Add(OutputKind.Error, ZText.Plain(message));
        }

        /// <summary>Winds down the game being played (see <see cref="GameRunner.Stop"/>).</summary>
        public void Stop(TimeSpan timeout) => game.Leave(timeout);

        private void OpenGame()
        {
            string? path = Layout.Current.GetFile(game.Library.Folder, "Story Files", string.Join(",", GameLibrary.Extensions));

            if (!string.IsNullOrEmpty(path))
            {
                game.Open(path);
            }
        }

        /// <summary>Shows the folder of the game being played, or of all games, in the system's file manager.</summary>
        private void OpenGameFolder() =>
            Layout.Current.OpenExternal(bar.Games.Shown is string path ? Path.GetDirectoryName(path)! : game.Library.Folder);

        private void FindGames() => game.Find(OpenGame);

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
            game.SetFolder(folder);

            bar.Games.Library = game.Library;
        }

        private void SetReading(bool isOn)
        {
            settings.IsReadingAloud = isOn;

            voice.SetReading(isOn);

            game.SaveSettings();
        }

        private void SetListening(bool isOn)
        {
            settings.IsListening = isOn;

            voice.SetListening(isOn);

            game.SaveSettings();
        }

        public override void HandleInput(InputManager inputManager)
        {
            // not under a dialog, which has the old ones
            if (isLight != IsLightWanted && Layout.Current.ActiveUIElement == this)
            {
                UpdateColors();
            }

            UpdateVoice();

            if (game.Runner is GameRunner runner)
            {
                ShowGameOf(runner, inputManager);
            }

            if (inputManager.WasPressed("Cancel"))
            {
                voice.StopReading();
            }

            prompt.HandleKeys(inputManager);

            base.HandleInput(inputManager);

            UpdateTail();
        }

        /// <summary>Shows what's new in the game, and asks the player for a file if it wants one.</summary>
        private void ShowGameOf(GameRunner runner, InputManager inputManager)
        {
            story.TakeOutput(runner, prompt, entry =>
            {
                if (entry.Speech.Length > 0)
                {
                    voice.Read(entry.Speech);
                }
            });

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

            ShowMapOf(runner);

            // once it has ended, it can be chosen again
            if (runner.IsFinished && bar.Games.Shown != null)
            {
                bar.Games.ShowGame(null);
            }
        }

        /// <summary>Takes what the player said, and shows how it's going.</summary>
        private void UpdateVoice()
        {
            while (newModels.TryDequeue(out ModelKind kind))
            {
                story.AddNote($"({ModelStore.NameOf(kind)} has been downloaded.)");

                UseModel(kind);
            }

            while (voice.TryTakeMessage(out string? message))
            {
                story.AddNote($"({message})");
            }

            // they go off by themselves if something is missing
            bar.IsReadingOn = voice.IsReading;
            bar.IsListeningOn = voice.IsListening;

            if (!isSpeechEnabled && game.Runner != null && voice.Vocabulary is Vocabulary vocabulary)
            {
                isSpeechEnabled = true;

                game.Runner.EnableSpeech(vocabulary);
            }

            while (voice.TryTakeHeard(out VoiceControl.HeardText? heard))
            {
                // without a game, it's for nobody
                game.Runner?.SubmitSpeech(heard!.Text, heard.Utterance.WhileSpeaking, () =>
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

            prompt.HandleText(c);

            return true;
        }

        /// <summary>
        /// The console's last line, after a blank one: the prompt with what's being typed, or what the game is doing
        /// instead ("Thinking...", "Press a key"); nothing once the game has ended.
        /// </summary>
        private void UpdateTail()
        {
            if (game.Runner is not { IsFinished: false } runner)
            {
                story.ShowNoPrompt();
            }
            else if (runner.IsBusy)
            {
                story.ShowThinking();
            }
            else if (runner.WantsKey)
            {
                story.ShowKeyWanted();
            }
            else if (voice.IsHearing && prompt.IsEmpty)
            {
                story.ShowHearing();
            }
            else
            {
                story.ShowPrompt(prompt);
            }
        }
    }
}
