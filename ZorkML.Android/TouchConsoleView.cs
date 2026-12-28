using UILayout;
using ZorkML.UILayout;

namespace ZorkML.Android
{
    /// <summary>A <see cref="ConsoleView"/> that's scrolled by dragging the text.</summary>
    public class TouchConsoleView : ConsoleView
    {
        // null before the first time
        private bool? hasPrompt;

        public TouchConsoleView()
        {
            ScrollsByDragging = true;
        }

        /// <summary>Shows a ">" after the text, or not: it's for when the player can say something.</summary>
        public void ShowPrompt(bool isShown)
        {
            if (isShown == hasPrompt)
            {
                return;
            }

            hasPrompt = isShown;

            SetTail([StoryText.Prompt(isShown)]);
        }
    }
}
