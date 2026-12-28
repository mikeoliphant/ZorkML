using Android.Content;
using Android.Content.Res;
using Android.Graphics.Drawables;
using Android.Text;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using UILayout;
using Button = Android.Widget.Button;
using Color = Android.Graphics.Color;

namespace ZorkML.Android
{
    /// <summary>
    /// Where the player types: a text box of Android's own, for its keyboard with everything that has (swiping, dictation), and a
    /// button to go back to talking. The keyboard stays open from one line to the next.
    /// </summary>
    public class LineBox : LinearLayout
    {
        // in Android's density-independent pixels, which are UILayout's units too
        private const int Margin = 8;
        private const int BoxPadding = 12;
        private const int CornerRadius = 4;

        private readonly EditText edit;
        private readonly Func<bool> wantsKey;
        private readonly Func<string, bool> sendLine;
        private readonly Action<string> sendKey;

        /// <param name="wantsKey">Whether the game waits for a single key: the first one typed is sent at once.</param>
        /// <param name="sendLine">Sends a line. If it returns false, the line stays in the box.</param>
        /// <param name="sendKey">Sends a key: a character, or empty for Enter.</param>
        /// <param name="talk">Changes to talking.</param>
        public LineBox(Context context, UITheme theme, Func<bool> wantsKey, Func<string, bool> sendLine, Action<string> sendKey, Action talk)
            : base(context)
        {
            this.wantsKey = wantsKey;
            this.sendLine = sendLine;
            this.sendKey = sendKey;

            edit = new EditText(context)
            {
                Hint = "Type a command",

                // Without the flag for correcting, so that the keyboard only suggests: games are full of made-up words. Sideways, it
                // would cover the whole screen with a text box of its own.
                InputType = InputTypes.ClassText,
                ImeOptions = ImeAction.Send | (ImeAction)(ImeFlags.NoExtractUi | ImeFlags.NoFullscreen),
                Background = CreateBox(theme),
            };

            edit.SetSingleLine(true);
            edit.SetTextColor(ToColor(theme.Text));
            edit.SetHintTextColor(ToColor(theme.MutedText));
            edit.SetPadding(ToPixels(BoxPadding), ToPixels(BoxPadding), ToPixels(BoxPadding), ToPixels(BoxPadding));

            edit.EditorAction += (_, e) =>
            {
                // which also keeps the keyboard open
                e.Handled = true;

                Enter();
            };

            edit.AfterTextChanged += (_, _) => SendKeyIfWanted();

            Button talkButton = new(context) { Text = "Talk", Background = CreateBox(theme) };

            talkButton.SetAllCaps(false);
            talkButton.SetTextColor(ToColor(theme.Text));
            talkButton.Click += (_, _) => talk();

            AddView(edit, new LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
            AddView(talkButton, new LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.MatchParent)
            {
                LeftMargin = ToPixels(Margin),
            });

            SetSideInsets(0, 0);
        }

        /// <summary>Keeps clear of what's at the screen's sides, in pixels.</summary>
        public void SetSideInsets(int left, int right) =>
            SetPadding(left + ToPixels(Margin), ToPixels(Margin), right + ToPixels(Margin), ToPixels(Margin));

        /// <summary>Opens the keyboard.</summary>
        public void Open()
        {
            edit.RequestFocus();

            // once it's on the screen: before that, there's nothing to type into
            edit.Post(() => Keyboard.ShowSoftInput(edit, ShowFlags.Implicit));
        }

        public void Close()
        {
            Keyboard.HideSoftInputFromWindow(edit.WindowToken, HideSoftInputFlags.None);

            edit.ClearFocus();
        }

        private InputMethodManager Keyboard => (InputMethodManager)Context!.GetSystemService(Context.InputMethodService)!;

        private void Enter()
        {
            if (wantsKey())
            {
                sendKey("");

                return;
            }

            string line = (edit.Text ?? "").Trim();

            if (line.Length > 0 && sendLine(line))
            {
                edit.Text = "";
            }
        }

        private void SendKeyIfWanted()
        {
            string text = edit.Text ?? "";

            if (text.Length == 0 || !wantsKey())
            {
                return;
            }

            sendKey(text[..1]);

            edit.Text = "";
        }

        private GradientDrawable CreateBox(UITheme theme)
        {
            GradientDrawable box = new();

            box.SetColor(ToColor(theme.Surface));
            box.SetStroke(ToPixels(1), ToColor(theme.Border));
            box.SetCornerRadius(ToPixels(CornerRadius));

            return box;
        }

        private int ToPixels(int size) => (int)(size * Resources!.DisplayMetrics!.Density);

        private static Color ToColor(UIColor color) => new(color.R, color.G, color.B);
    }
}
