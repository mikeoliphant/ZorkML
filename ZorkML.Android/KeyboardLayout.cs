using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using UILayout;
using Color = Android.Graphics.Color;

namespace ZorkML.Android
{
    /// <summary>
    /// The app's whole content: the game's screen, and under it the <see cref="LineBox"/> while the player types. It keeps those
    /// above the keyboard, which newer versions of Android leave to the app.
    /// </summary>
    public class KeyboardLayout : LinearLayout
    {
        // before Android 11, which can't say whether the keyboard is open: it is if less than this much of the height is left
        private const float MaxShareWithKeyboard = 0.75f;

        private readonly LineBox lineBox;

        public KeyboardLayout(Context context, View screen, LineBox lineBox)
            : base(context)
        {
            this.lineBox = lineBox;

            Orientation = Orientation.Vertical;

            lineBox.Visibility = ViewStates.Gone;

            AddView(screen, new LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1));
            AddView(lineBox, new LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        }

        /// <summary>Raised when the keyboard was opened or closed.</summary>
        public event Action? KeyboardChanged;

        public bool IsKeyboardOpen { get; private set; }

        /// <summary>Takes the colors of the theme, for the box too.</summary>
        public void ApplyTheme(UITheme theme)
        {
            SetBackgroundColor(new Color(theme.Background.R, theme.Background.G, theme.Background.B));

            lineBox.ApplyTheme(theme);
        }

        /// <summary>Closes the keyboard. The box stays: a tap on it opens it again.</summary>
        public void CloseKeyboard() => lineBox.Close();

        /// <summary>
        /// Shows the box to type in, with the keyboard, or hides them. Not the keyboard when the app starts: a tap on the box opens it.
        /// </summary>
        public void ShowLineBox(bool isShown)
        {
            if (isShown == (lineBox.Visibility == ViewStates.Visible))
            {
                return;
            }

            if (!isShown)
            {
                lineBox.Close();
            }

            lineBox.Visibility = isShown ? ViewStates.Visible : ViewStates.Gone;

            if (isShown && IsAttachedToWindow)
            {
                lineBox.Open();
            }

            RequestApplyInsets();
        }

        // What's returned is what the game's screen gets. At the bottom, the box and the keyboard are in between.
        public override WindowInsets? OnApplyWindowInsets(WindowInsets? insets)
        {
            if (insets == null || !OperatingSystem.IsAndroidVersionAtLeast(30))
            {
                return base.OnApplyWindowInsets(insets);
            }

            int edgeTypes = WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout();
            Insets edges = insets.GetInsets(edgeTypes);

            SetKeyboardOpen(insets.IsVisible(WindowInsets.Type.Ime()));

            if (lineBox.Visibility != ViewStates.Visible)
            {
                SetPadding(0, 0, 0, 0);

                return insets;
            }

            SetPadding(0, 0, 0, Math.Max(edges.Bottom, insets.GetInsets(WindowInsets.Type.Ime()).Bottom));
            lineBox.SetSideInsets(edges.Left, edges.Right);

            WindowInsets.Builder forScreen = new(insets);
            forScreen.SetInsets(edgeTypes, Insets.Of(edges.Left, edges.Top, edges.Right, 0));

            if (OperatingSystem.IsAndroidVersionAtLeast(31))
            {
                forScreen.SetRoundedCorner((int)RoundedCornerPosition.BottomLeft, null);
                forScreen.SetRoundedCorner((int)RoundedCornerPosition.BottomRight, null);
            }

            return forScreen.Build();
        }

        protected override void OnLayout(bool changed, int left, int top, int right, int bottom)
        {
            base.OnLayout(changed, left, top, right, bottom);

            if (OperatingSystem.IsAndroidVersionAtLeast(30))
            {
                return;
            }

            Rect visible = new();
            GetWindowVisibleDisplayFrame(visible);

            SetKeyboardOpen(visible.Height() < RootView!.Height * MaxShareWithKeyboard);
        }

        private void SetKeyboardOpen(bool isOpen)
        {
            if (isOpen == IsKeyboardOpen)
            {
                return;
            }

            IsKeyboardOpen = isOpen;

            KeyboardChanged?.Invoke();
        }
    }
}
