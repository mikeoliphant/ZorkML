using UILayout;

namespace ZorkML.UILayout
{
    /// <summary>Where a model is, which can be changed, and a download when it isn't there.</summary>
    public class ModelRow : VerticalStack
    {
        private const string DownloadIcon = "IconDownload";

        private const double BytesPerMegabyte = 1e6;
        private const double BytesPerGigabyte = 1e9;

        private readonly ModelStore store;
        private readonly ModelDownloads downloads;
        private readonly Action<ModelKind> useModel;
        private readonly string purpose;
        private readonly FileRow pathRow;
        private readonly ImageButton downloadButton;
        private readonly TextBlock note;

        private bool isDownloading;

        // the path in the box, before the player changes it
        private string shownPath = "";

        /// <param name="purpose">What it's for, a short sentence to start the note with, or empty.</param>
        /// <param name="useModel">Called when the player has chosen another model: saves the settings, and uses it.</param>
        public ModelRow(ModelKind kind, string label, float labelWidth, string purpose, ModelStore store,
                        ModelDownloads downloads, Action<ModelKind> useModel)
        {
            this.store = store;
            this.downloads = downloads;
            this.useModel = useModel;
            this.purpose = purpose;

            HorizontalAlignment = EHorizontalAlignment.Stretch;
            ChildSpacing = 8;

            // Vosk's is a folder
            string? typeName = kind == ModelKind.Vosk ? null : "Models";

            pathRow = new FileRow(label, "", typeName, kind == ModelKind.Whisper ? "bin" : "gguf")
            {
                LabelWidth = labelWidth,
                DefaultFolder = () => FolderToStartIn,
                ChangedAction = () => Apply(),
            };

            pathRow.Children.Add(downloadButton = new ImageButton(DownloadIcon) { ClickAction = Download });

            note = new TextBlock("");

            Children.Add(pathRow);
            Children.Add(note);

            Show(kind);
        }

        /// <summary>Called when another model is shown, or it's somewhere else.</summary>
        public Action? ChangedAction { get; set; }

        public ModelKind Kind { get; private set; }

        /// <summary>Whether the model is there, with what it needs.</summary>
        public bool IsReady { get; private set; }

        /// <summary>Changes to a model.</summary>
        public void Show(ModelKind kind)
        {
            Kind = kind;

            IsReady = store.IsReady(kind);

            // also where a download went; or where it should have been
            shownPath = store.Find(kind) ?? store.PathSetFor(kind) ?? "";
            pathRow.FilePath = shownPath;

            ShowDownloading(downloads.Of(kind) != null);

            ModelDownload download = new(kind, store);

            // it can have been chosen without the recordings that it needs
            string text = store.Find(kind) != null
                        ? $"It has no recordings of narrators beside it. Download some ({SizeOf(download)})."
                        : purpose.Length == 0
                        ? $"Download it ({SizeOf(download)}), or choose where you have it."
                        : $"{purpose} Download ({SizeOf(download)}) or choose it.";

            ShowNote(text, isWarning: false);

            note.Visible = !IsReady;

            ChangedAction?.Invoke();

            Layout.Current.UpdateLayout();
        }

        /// <summary>Uses the model at the path in the box, or where downloads go if it's empty. False if there's something wrong with it, which the note then says.</summary>
        public bool Apply()
        {
            string path = pathRow.FilePath;

            if (path == shownPath)
            {
                // there may be a warning about another one
                if (IsReady && note.Visible)
                {
                    Show(Kind);
                }

                return true;
            }

            if (path.Length > 0 && ModelStore.FindProblem(Kind, path) is string problem)
            {
                ShowNote(problem, isWarning: true);

                return false;
            }

            store.SetPath(Kind, path.Length > 0 ? path : null);

            Show(Kind);

            if (IsReady)
            {
                useModel(Kind);
            }

            return true;
        }

        /// <summary>Shows how the download is going. It goes on when the settings are closed.</summary>
        public void Update()
        {
            ModelDownload? download = downloads.Of(Kind);

            if (download != null)
            {
                ShowNote($"Downloading: {download.Progress:0%} of {SizeOf(download)}", isWarning: false);
            }

            if ((download != null) == isDownloading)
            {
                return;
            }

            if (download != null)
            {
                ShowDownloading(true);

                return;
            }

            Show(Kind);

            if (downloads.ProblemOf(Kind) is string problem)
            {
                ShowNote($"The download failed. {problem}", isWarning: true);
            }
        }

        /// <summary>Starts downloading the model, or stops it.</summary>
        private void Download()
        {
            if (downloads.Of(Kind) is ModelDownload download)
            {
                download.Stop();

                return;
            }

            _ = downloads.StartAsync(Kind);

            // even if it has failed already
            ShowDownloading(true);
        }

        private void ShowDownloading(bool isDownloading)
        {
            this.isDownloading = isDownloading;

            downloadButton.Visible = isDownloading || !IsReady;

            downloadButton.Image = Layout.Current.GetImage(isDownloading ? Icons.Close : DownloadIcon);
            downloadButton.ToolTip = isDownloading ? "Stop the Download" : $"Download to {ModelStore.FolderFor(Kind)}";
        }

        private void ShowNote(string text, bool isWarning)
        {
            UITheme theme = Layout.Current.Theme;

            note.Text = text;
            note.TextColor = isWarning ? theme.Warning : theme.MutedText;

            if (!note.Visible)
            {
                note.Visible = true;

                Layout.Current.UpdateLayout();
            }
        }

        private static string SizeOf(ModelDownload download) => download.Size >= BytesPerGigabyte
            ? $"{download.Size / BytesPerGigabyte:0.0} GB"
            : $"{Math.Ceiling(download.Size / BytesPerMegabyte)} MB";

        // there's none until something was downloaded
        private string FolderToStartIn => Directory.Exists(ModelStore.FolderFor(Kind)) ? ModelStore.FolderFor(Kind) : AppSettings.DocumentsFolder;
    }
}
