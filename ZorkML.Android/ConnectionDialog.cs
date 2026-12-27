using Android.App;
using Android.Content;
using Android.Text;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using AndroidString = Android.Resource.String;

namespace ZorkML.Android
{
    /// <summary>
    /// Asks for the PC's address, and what this device is for. One of Android's own dialogs, as its keyboard needs one, and as
    /// they work with a remote control.
    /// </summary>
    public static class ConnectionDialog
    {
        private const int Margin = 20;

        /// <param name="isDisplayOnly">Whether the device only shows the game.</param>
        /// <param name="confirm">Called with the address, which is empty to look for the PC, and whether the device only shows the game.</param>
        public static AlertDialog Show(Context context, string address, bool isDisplayOnly, Action<string, bool> confirm)
        {
            EditText edit = new(context)
            {
                Text = address,
                Hint = "Empty: look for it",
                InputType = InputTypes.ClassText | InputTypes.TextVariationUri,
                ImeOptions = ImeAction.Done,
            };

            edit.SetSingleLine(true);
            edit.SelectAll();

            CheckBox displayOnly = new(context)
            {
                Text = "Only show the map and the text",
                Checked = isDisplayOnly,
            };

            LinearLayout rows = new(context) { Orientation = Orientation.Vertical };
            int margin = (int)(Margin * context.Resources!.DisplayMetrics!.Density);

            // in line with the dialog's title
            rows.SetPadding(margin, 0, margin, 0);
            rows.AddView(edit);
            rows.AddView(displayOnly);

            AlertDialog dialog = new AlertDialog.Builder(context)
                .SetTitle("The PC's address, as ZorkML.Server shows it:")!
                .SetView(rows)!
                .SetPositiveButton(AndroidString.Ok, (_, _) => Confirm())!
                .SetNegativeButton(AndroidString.Cancel, (_, _) => { })!
                .Create()!;

            // the keyboard's Done, as Ok
            edit.EditorAction += (_, e) =>
            {
                e.Handled = true;

                dialog.Dismiss();

                Confirm();
            };

            // with an address already there, the keyboard would only be in the way of the rest
            if (address.Length == 0)
            {
                dialog.Window!.SetSoftInputMode(SoftInput.StateVisible);
            }

            dialog.Show();

            edit.RequestFocus();

            return dialog;

            void Confirm() => confirm((edit.Text ?? "").Trim(), displayOnly.Checked);
        }
    }
}
