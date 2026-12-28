using UILayout;

namespace ZorkML.Desktop
{
    /// <summary>The app as on a phone, but in a window on the PC, to try it. Only the keyboard is the PC's: the player types at the prompt.</summary>
    public class WindowPhone(Layout layout) : WindowPlatform(layout)
    {
        public override bool IsForTouch => true;
    }
}
