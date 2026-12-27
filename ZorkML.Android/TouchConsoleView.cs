using UILayout;
using ZorkML.UILayout;

namespace ZorkML.Android
{
    /// <summary>A <see cref="ConsoleView"/> that's scrolled by dragging the text.</summary>
    public class TouchConsoleView : ConsoleView
    {
        // how far the finger has moved that hasn't been scrolled yet
        private float dragged;

        private float lastY;

        // null before the first time
        private bool? hasPrompt;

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

        public override bool HandleTouch(in Touch touch)
        {
            switch (touch.TouchState)
            {
                case ETouchState.Pressed:
                    CaptureTouch(touch);

                    lastY = touch.Position.Y;
                    dragged = 0;
                    break;

                case ETouchState.Moved:
                    if (HaveTouchCapture && touch.TouchID == CapturedTouchID)
                    {
                        dragged += lastY - touch.Position.Y;
                        lastY = touch.Position.Y;

                        ScrollDragged();
                    }

                    break;

                case ETouchState.Released:
                case ETouchState.Invalid:
                    if (HaveTouchCapture)
                    {
                        ReleaseTouch();
                    }

                    break;
            }

            return true;
        }

        private void ScrollDragged()
        {
            TextFont.MeasureString("Ag", out _, out float lineHeight);

            while (dragged >= lineHeight)
            {
                ScrollForward();
                dragged -= lineHeight;
            }

            while (dragged <= -lineHeight)
            {
                ScrollBackward();
                dragged += lineHeight;
            }
        }
    }
}
