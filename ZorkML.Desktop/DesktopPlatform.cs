using UILayout;
using ZorkML.LanguageModel;
using ZorkML.UI;

namespace ZorkML.Desktop
{
    /// <summary>
    /// The app in its usual window: with a mouse, the system's own dialogs, the voice, and the models that it and the language model
    /// need.
    /// </summary>
    /// <param name="server">Runs the language model. Null to play without one.</param>
    public class DesktopPlatform(Layout layout, AppSettings settings, VoiceControl voice, ModelStore store, ModelDownloads downloads,
                                 LlamaServer? server) : WindowPlatform(layout, settings)
    {
        private const string SaveFilesName = "Saved Games";
        private static readonly string SaveFilesPattern = SaveFile.Extension.TrimStart('.');

        // the game that the title was set for
        private string? shownGame;

        public override bool IsForTouch => false;

        public override IGameVoice? GameVoice => voice;

        public override Action<string>? ShowFolder => folder => Layout.OpenExternal(folder);

        /// <summary>Called with the name of the game when another one is played here, or null when none is.</summary>
        public Action<string?>? GameChanged { get; set; }

        public override void Start()
        {
            downloads.Completed += kind => Run(() =>
            {
                App?.AddNote($"({ModelStore.NameOf(kind)} has been downloaded.)");

                UseModel(kind);
            });

            // while the player chooses a game
            PreloadModel();
        }

        public override void Update()
        {
            base.Update();

            string? game = App?.Game.StoryPath;

            if (game == shownGame)
            {
                return;
            }

            shownGame = game;

            GameChanged?.Invoke(game != null ? App!.Game.Library.NameOf(game) : null);
        }

        public override InputDialog? CreateSettings() => App is PhoneApp app
            ? new SettingsDialog(Settings, voice, store, downloads, app.Game.Library.Folder, app.SetGamesFolder, app.SetTheme, UseModel,
                                 app.Game.SaveSettings)
            : null;

        /// <summary>Uses a model that wasn't there before, or is another one now.</summary>
        private void UseModel(ModelKind kind)
        {
            App?.Game.SaveSettings();

            if (kind != ModelKind.LanguageModel)
            {
                voice.UseNewModel(kind);

                return;
            }

            PreloadModel();
        }

        /// <summary>Loads the language model in the background, so that it's ready for the first question. A PC's game has its own.</summary>
        private void PreloadModel()
        {
            if (server != null && !Settings.IsFromPC)
            {
                _ = Task.Run(server.PreloadAsync);
            }
        }

        public override bool AskForSave(SaveQuestion question)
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
                question.Answer(Layout.GetSaveFile(request.Folder, request.SuggestedName, SaveFilesName, SaveFilesPattern));

                return true;
            }

            if (request.Latest == null)
            {
                question.Answer(ChooseSave(request.Folder));

                return true;
            }

            // The system's dialog can't start with a file chosen, so the latest is offered first
            string name = Path.GetFileNameWithoutExtension(request.Latest);
            DateTime time = File.GetLastWriteTime(request.Latest);

            VerticalStack contents = new() { ChildSpacing = 4 };
            contents.Children.Add(new TextBlock("Restore your latest save?"));
            contents.Children.Add(new TextBlock(name));
            contents.Children.Add(new TextBlock($"{time:f}"));

            Layout.ShowPopup(new InputDialog(contents,
                new DialogInput { Text = "Restore", CloseOnInput = true, IsPrimary = true, Action = () => question.Answer(request.Latest) },
                new DialogInput { Text = "Choose Another", CloseOnInput = true, Action = () => question.Answer(ChooseSave(request.Folder)) },
                new DialogInput { Text = "Cancel", CloseOnInput = true, IsCancel = true, Action = () => question.Answer(null) }));

            return true;
        }

        private string? ChooseSave(string folder)
        {
            string? path = Layout.GetFile(folder, SaveFilesName, SaveFilesPattern);

            return string.IsNullOrEmpty(path) ? null : path;
        }
    }
}
