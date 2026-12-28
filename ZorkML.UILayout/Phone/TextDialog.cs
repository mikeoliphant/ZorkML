using UILayout;

namespace ZorkML.UILayout
{
    /// <summary>Asks for a line of text, where there's a keyboard to type it with.</summary>
    public class TextDialog : InputDialog
    {
        // fits the narrowest phones, upright
        private const float Width = 280;
        private const int MaxLength = 200;

        private readonly TextBox box;

        /// <param name="answer">Called with the text, or null if the player doesn't want to.</param>
        public TextDialog(string question, string text, Action<string?> answer)
        {
            box = new TextBox(MaxLength) { EnterAction = Confirm };
            box.SetText(text);

            VerticalStack rows = new()
            {
                DesiredWidth = Width,
                ChildSpacing = 8,
            };
            rows.Children.Add(new TextBlock(question));
            rows.Children.Add(box);

            SetContents(rows);

            AddInput(new DialogInput { Text = "Ok", IsPrimary = true, Action = Confirm });
            AddInput(new DialogInput { Text = "Cancel", CloseOnInput = true, IsCancel = true, Action = () => answer(null) });

            void Confirm()
            {
                Exit();

                answer(box!.GetText());
            }
        }

        public override void Opened()
        {
            base.Opened();

            box.Focus();
        }
    }
}
