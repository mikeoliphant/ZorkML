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

        private readonly Action<string?> setGamesFolder;
        private readonly FileRow folderRow;
        private readonly TextBlock note;

        // the last folder that was set
        private string folder;

        /// <param name="gamesFolder">The games folder now. It can be another one than in the settings, for one run.</param>
        /// <param name="setGamesFolder">Changes to another games folder, and remembers it; null for the default one.</param>
        /// <param name="setLightMode">Changes to light or dark colors, remembers it, and shows the settings again in them.</param>
        /// <param name="save">Saves the settings.</param>
        public SettingsDialog(AppSettings settings, VoiceControl voice, string gamesFolder, Action<string?> setGamesFolder,
                              Action<bool> setLightMode, Action save)
        {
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

                Exit();

                setLightMode(mode.IsPressed);
            };
            rows.Children.Add(CreateRow("Colors:", mode));

            DropDown<string> narrators = new()
            {
                DesiredWidth = NarratorWidth,
                NoSelectionText = "Default",
            };

            narrators.SelectAction = () => ChangeVoice(() => settings.Narrator = narrators.Value);

            TextToggleButton processor = new("Graphics Card", "CPU", highlightOn: false)
            {
                DesiredWidth = ProcessorWidth,
                ToolTip = "What Kokoro runs on. Pocket TTS always runs on the CPU",
            };

            processor.SetPressed(settings.IsVoiceOnGraphicsCard);
            processor.ClickAction = () => ChangeVoice(() => settings.IsVoiceOnGraphicsCard = processor.IsPressed);

            TextToggleButton warmUp = CreateToggle(settings.IsVoiceWarmedUp,
                "For Pocket TTS: say something before each sentence that isn't heard, as the first word can come out wrong",
                isOn => ChangeVoice(() => settings.IsVoiceWarmedUp = isOn));

            DropDown<VoiceModel> models = new() { DesiredWidth = NarratorWidth };

            models.SetItems(VoiceProtocol.Models, VoiceProtocol.Models.ToList().FindIndex(item => item.Model == VoiceControl.ModelOf(settings)));
            models.SelectAction = () =>
            {
                ChangeVoice(() => settings.VoiceModel = $"{models.Value}");

                ShowModel();
            };

            ShowModel();

            rows.Children.Add(CreateRow("Voice:", models));
            rows.Children.Add(CreateRow("Voice runs on:", processor));
            rows.Children.Add(CreateRow("Narrator:", narrators));
            rows.Children.Add(CreateRow("Warm up voice:", warmUp));

            rows.Children.Add(CreateRow("Join sentences:", CreateToggle(settings.AreSentencesJoined,
                "Read several sentences in one go",
                isOn => ChangeVoice(() => settings.AreSentencesJoined = isOn))));

            rows.Children.Add(CreateRow("Sound:", new TextButton("Audio Settings...")
            {
                ClickAction = () => Layout.Current.ShowPopup(new AudioSettingsDialog(voice), false, dimBehind: true),
            }));

            SetContents(rows);

            // what goes with the speech model
            void ShowModel()
            {
                List<string> names = [.. voice.NarratorsOf(models.Value)];

                narrators.SetItems(names.Select(name => (name, name)), names.IndexOf(settings.Narrator ?? ""));

                processor.Enabled = models.Value == VoiceModel.Kokoro;
                warmUp.Enabled = models.Value == VoiceModel.PocketTts;
            }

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
                    if (ApplyFolder())
                    {
                        Exit();
                    }
                },
            });
        }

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
                ShowNote(DefaultNote, isWarning: false);

                return true;
            }

            bool isDefault = path.Length == 0 || path == GameLibrary.DefaultFolder;

            if (!isDefault && !(Path.IsPathFullyQualified(path) && Directory.Exists(path)))
            {
                ShowNote("There's no such folder.", isWarning: true);

                return false;
            }

            setGamesFolder(isDefault ? null : path);

            folder = isDefault ? GameLibrary.DefaultFolder : path;

            folderRow.FilePath = folder;

            ShowNote(DefaultNote, isWarning: false);

            return true;
        }

        private void ShowNote(string text, bool isWarning)
        {
            UITheme theme = Layout.Current.Theme;

            note.Text = text;
            note.TextColor = isWarning ? theme.Warning : theme.MutedText;
        }
    }
}
