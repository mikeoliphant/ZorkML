using UILayout;
using ZorkML.Voice;

namespace ZorkML.UILayout
{
    /// <summary>The app's settings. A change counts at once, and is saved.</summary>
    public class SettingsDialog : InputDialog
    {
        // room for most paths
        private const float Width = 560;

        private const float LabelWidth = 150;
        private const float NarratorWidth = 220;

        // for the longer one: the button doesn't grow with its text
        private const float ProcessorWidth = 140;

        private readonly AppSettings settings;
        private readonly VoiceControl voice;
        private readonly Action save;
        private readonly Action<string?> setGamesFolder;
        private readonly FileRow folderRow;
        private readonly TextBlock note;

        // where the models are; the voice's options are only there when its model is
        private readonly ModelRow modelRow;
        private readonly ModelRow[] modelRows;
        private readonly HorizontalStack[] modelOptions;

        private readonly DropDown<VoiceModel> models;
        private readonly DropDown<string> narrators;

        // the last folder that was set
        private string folder;

        /// <param name="gamesFolder">The games folder now. It can be another one than in the settings, for one run.</param>
        /// <param name="setGamesFolder">Changes to another games folder, and remembers it; null for the default one.</param>
        /// <param name="setLightMode">Changes to light or dark colors, remembers it, and shows the settings again in them.</param>
        /// <param name="useModel">Uses a model that the player chose the file of, and saves the settings.</param>
        /// <param name="save">Saves the settings.</param>
        public SettingsDialog(AppSettings settings, VoiceControl voice, ModelStore store, ModelDownloads downloads,
                              string gamesFolder, Action<string?> setGamesFolder, Action<bool> setLightMode,
                              Action<ModelKind> useModel, Action save)
        {
            this.settings = settings;
            this.voice = voice;
            this.save = save;
            this.setGamesFolder = setGamesFolder;

            folder = gamesFolder;

            folderRow = new FileRow("Games folder:", gamesFolder, null, null)
            {
                LabelWidth = LabelWidth,
                ChangedAction = () => ApplyFolder(),
            };

            note = new TextBlock(DefaultNote) { TextColor = Layout.Current.Theme.MutedText };

            VerticalStack rows = new()
            {
                DesiredWidth = Width,
                ChildSpacing = 8,
            };
            rows.Children.Add(folderRow);
            rows.Children.Add(note);

            // neither is "on"
            TextToggleButton mode = new("Light", "Dark", highlightOn: false);

            mode.SetPressed(settings.IsLightMode);
            mode.ClickAction = () =>
            {
                // a path typed but not entered would be gone
                ApplyFolder();
                ApplyModelPaths();

                Exit();

                setLightMode(mode.IsPressed);
            };
            rows.Children.Add(CreateRow("Colors:", mode));

            narrators = new DropDown<string>
            {
                DesiredWidth = NarratorWidth,
                NoSelectionText = "Default",
            };

            narrators.SelectAction = () => ChangeVoice(() => settings.Narrator = narrators.Value);

            TextToggleButton processor = new("Graphics Card", "CPU", highlightOn: false)
            {
                DesiredWidth = ProcessorWidth,
                ToolTip = "What the voice runs on",
            };

            processor.SetPressed(settings.IsVoiceOnGraphicsCard);
            processor.ClickAction = () => ChangeVoice(() => settings.IsVoiceOnGraphicsCard = processor.IsPressed);

            models = new DropDown<VoiceModel> { DesiredWidth = NarratorWidth };

            models.SetItems(VoiceProtocol.Models, VoiceProtocol.Models.ToList().FindIndex(item => item.Model == VoiceControl.ModelOf(settings)));
            models.SelectAction = () =>
            {
                ChangeVoice(() => settings.VoiceModel = $"{models.Value}");

                modelRow!.Show(VoiceModels.KindOf(models.Value));
            };

            ModelRow createModelRow(ModelKind kind, string label, string purpose) =>
                new(kind, label, LabelWidth, purpose, store, downloads, useModel);

            modelRow = createModelRow(VoiceModels.KindOf(models.Value), "Voice path:", "");

            modelRows =
            [
                createModelRow(ModelKind.LanguageModel, "LLM path:", "To ask questions."),
                modelRow,
                createModelRow(ModelKind.Whisper, "Whisper path:", "To talk to the game."),
                createModelRow(ModelKind.Vosk, "Vosk path:", "To say \"stop\"."),
            ];

            modelOptions =
            [
                CreateRow("Voice runs on:", processor),
                CreateRow("Narrator:", narrators),
                CreateRow("Join sentences:", CreateToggle(settings.AreSentencesJoined,
                    "Read several sentences in one go",
                    isOn => ChangeVoice(() => settings.AreSentencesJoined = isOn))),
            ];

            rows.Children.Add(modelRows[0]);
            rows.Children.Add(CreateRow("Voice:", models));
            rows.Children.Add(modelRow);

            foreach (UIElement option in modelOptions)
            {
                rows.Children.Add(option);
            }

            modelRow.ChangedAction = ShowModelOptions;

            ShowModelOptions();

            rows.Children.Add(modelRows[2]);
            rows.Children.Add(modelRows[3]);

            rows.Children.Add(CreateRow("Sound:", new TextButton("Audio Settings...")
            {
                ClickAction = () => Layout.Current.ShowPopup(new AudioSettingsDialog(voice), false, dimBehind: true),
            }));

            SetContents(rows);

            void ChangeVoice(Action change)
            {
                change();

                voice.ApplySettings();

                save();
            }

            // a path typed without Enter counts too, unless there's something wrong with it
            AddInput(new DialogInput
            {
                Text = "Close",
                IsPrimary = true,
                IsCancel = true,
                Action = () =>
                {
                    if (ApplyFolder() && ApplyModelPaths())
                    {
                        Exit();
                    }
                },
            });
        }

        public override void HandleInput(InputManager inputManager)
        {
            base.HandleInput(inputManager);

            foreach (ModelRow row in modelRows)
            {
                row.Update();
            }
        }

        /// <summary>Shows the voice's options, if its model is there.</summary>
        private void ShowModelOptions()
        {
            List<string> names = [.. voice.NarratorsOf(models.Value)];

            narrators.SetItems(names.Select(name => (name, name)), names.IndexOf(settings.Narrator ?? ""));

            foreach (UIElement option in modelOptions)
            {
                option.Visible = modelRow.IsReady;
            }
        }

        /// <summary>Uses the models at the paths in the boxes. False if there's something wrong with one of them.</summary>
        private bool ApplyModelPaths() => modelRows.All(row => row.Apply());

        private static HorizontalStack CreateRow(string label, UIElement control)
        {
            HorizontalStack row = new() { ChildSpacing = 8 };

            row.Children.Add(new TextBlock(label) { DesiredWidth = LabelWidth });
            row.Children.Add(control);

            return row;
        }

        private static TextToggleButton CreateToggle(bool isOn, string toolTip, Action<bool> change)
        {
            TextToggleButton toggle = new("On", "Off") { ToolTip = toolTip };

            toggle.SetPressed(isOn);
            toggle.ClickAction = () => change(toggle.IsPressed);

            return toggle;
        }

        private static string DefaultNote => "Saved games go there too. Empty means the default folder.";

        /// <summary>Changes to the folder in the box. False if there's no such folder, which the note then says.</summary>
        private bool ApplyFolder()
        {
            string path = folderRow.FilePath;

            // back to the one before is always possible, also when it's gone
            if (path == folder)
            {
                ShowNote(note, DefaultNote, isWarning: false);

                return true;
            }

            bool isDefault = path.Length == 0 || path == GameLibrary.DefaultFolder;

            if (!isDefault && !(Path.IsPathFullyQualified(path) && Directory.Exists(path)))
            {
                ShowNote(note, "There's no such folder.", isWarning: true);

                return false;
            }

            setGamesFolder(isDefault ? null : path);

            folder = isDefault ? GameLibrary.DefaultFolder : path;

            folderRow.FilePath = folder;

            ShowNote(note, DefaultNote, isWarning: false);

            return true;
        }

        private static void ShowNote(TextBlock note, string text, bool isWarning)
        {
            UITheme theme = Layout.Current.Theme;

            note.Text = text;
            note.TextColor = isWarning ? theme.Warning : theme.MutedText;
        }
    }
}
