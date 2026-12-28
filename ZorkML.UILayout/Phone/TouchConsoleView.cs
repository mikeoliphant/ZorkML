using UILayout;

namespace ZorkML.UILayout
{
    /// <summary>A <see cref="ConsoleView"/> that's scrolled by dragging the text.</summary>
    public class TouchConsoleView : ConsoleView
    {
        // what the prompt shows; null before the first time
        private string? shownPrompt;

        public TouchConsoleView()
        {
            ScrollsByDragging = true;
        }

        /// <summary>Shows a ">" after the text, or not: it's for when the player can say something.</summary>
        public void ShowPrompt(bool isShown)
        {
            Show(StoryText.Prompt(isShown), -1);
        }

        /// <summary>Shows what the player types after the text.</summary>
        public void ShowPrompt(PromptLine prompt)
        {
            Show(StoryText.Prompt(isShown: true) with { Text = "\n" + prompt.Text }, 1 + prompt.Cursor);
        }

        private void Show(ConsoleSegment prompt, int cursor)
        {
            string shown = $"{prompt.Text}|{cursor}";

            if (shown == shownPrompt)
            {
                return;
            }

            shownPrompt = shown;

            SetTail([prompt], cursor);
        }
    }
}
