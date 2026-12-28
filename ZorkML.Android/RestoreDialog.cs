using UILayout;
using ZorkML.UILayout;

namespace ZorkML.Android
{
    /// <summary>Asks which of the game's saves to go back to, the newest first.</summary>
    public class RestoreDialog : InputDialog
    {
        // fits the narrowest phones, upright
        private const float Width = 280;
        private const float ItemPadding = 10;

        private readonly TextBlock time;

        public RestoreDialog(SaveQuestion question)
        {
            string[] saves = FindSaves(question.Request.Folder);

            time = new TextBlock("") { TextColor = Layout.Current.Theme.MutedText };

            VerticalStack rows = new()
            {
                DesiredWidth = Width,
                ChildSpacing = 8,
            };

            SetContents(rows);

            if (saves.Length == 0)
            {
                rows.Children.Add(new TextBlock("There are no saves of this game yet."));

                AddInput(new DialogInput { Text = "Close", CloseOnInput = true, IsPrimary = true, IsCancel = true, Action = () => question.Answer(null) });

                return;
            }

            DropDown<string> list = new() { ItemPadding = ItemPadding };

            list.SetItems(saves.Select(path => (Path.GetFileNameWithoutExtension(path), path)));
            list.SelectAction = () => ShowTime(list.Value);

            ShowTime(list.Value);

            rows.Children.Add(new TextBlock("Restore:"));
            rows.Children.Add(list);
            rows.Children.Add(time);

            AddInput(new DialogInput { Text = "Restore", CloseOnInput = true, IsPrimary = true, Action = () => question.Answer(list.Value) });
            AddInput(new DialogInput { Text = "Cancel", CloseOnInput = true, IsCancel = true, Action = () => question.Answer(null) });
        }

        private void ShowTime(string path) => time.Text = $"Saved {File.GetLastWriteTime(path):g}";

        private static string[] FindSaves(string folder)
        {
            try
            {
                return Directory.Exists(folder)
                    ? [.. Directory.GetFiles(folder, "*" + SaveFile.Extension).OrderByDescending(File.GetLastWriteTimeUtc)]
                    : [];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return [];
            }
        }
    }
}
