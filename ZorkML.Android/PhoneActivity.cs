using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Content.Res;
using Android.Database;
using Android.OS;
using Android.Provider;
using Android.Runtime;
using Android.Views;
using UILayout;
using UILayout.Windowing;
using ZorkML.Remote;
using ZorkML.Narration;
using ZorkML.Recognition;
using ZorkML.UI;
using AndroidUri = Android.Net.Uri;
using Manifest = Android.Manifest;

namespace ZorkML.Android
{
    /// <summary>
    /// The app on Android: what <see cref="PhoneApp"/> needs of it, which does the rest. While a PC plays the game, it keeps the
    /// screen on.
    /// </summary>
    [Activity(
        Label = "@string/app_name",
        MainLauncher = true,
        Theme = "@android:style/Theme.Material.NoActionBar",
        LaunchMode = LaunchMode.SingleInstance,
        ScreenOrientation = ScreenOrientation.FullUser,
        ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.ScreenSize |
            ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density | ConfigChanges.UiMode)]
    [IntentFilter([Intent.ActionMain], Categories = [Intent.CategoryLeanbackLauncher])]
    public class PhoneActivity : Activity, IPhonePlatform
    {
        private const int OpenGameRequest = 1;

        // for a story file to be read, with its extras; a Blorb with much sound can be some tens of megabytes
        private const int MaxFileSize = 128 << 20;

        private readonly Microphone microphone = new();

        private AndroidVoice voice = null!;
        private IRecognizer? recognizer;
        private PhoneVoice phoneVoice = null!;
        private PhoneApp app = null!;
        private AndroidWindow window = null!;
        private LayoutView view = null!;
        private KeyboardLayout content = null!;
        private LineBox lineBox = null!;

        // someone who talks to it, or watches it, doesn't touch it
        private bool isFromPC;
        private bool isMicrophoneOn;

        private AlertDialog? connectionDialog;
        private AlertDialog? serverDialog;

        public bool IsTv => PackageManager!.HasSystemFeature(PackageManager.FeatureLeanback);

        public bool IsForTouch => true;

        public bool HasTextBox => true;

        public bool CanTalk => true;

        public bool IsSystemLight => (Resources!.Configuration!.UiMode & UiMode.NightMask) != UiMode.NightYes;

        public bool IsKeyboardOpen => content.IsKeyboardOpen;

        public bool IsAskingConnection => connectionDialog?.IsShowing == true;

        public IGameVoice? GameVoice => phoneVoice;

        public IVoice? OwnVoice => voice;

        private bool MayListen => CheckSelfPermission(Manifest.Permission.RecordAudio) == Permission.Granted;

        protected override void OnCreate(Bundle? savedInstanceState)
        {
            base.OnCreate(savedInstanceState);

            window = new AndroidWindow(this);
            view = new LayoutView(window, new GpuLayout { ImageAssembly = typeof(PhoneApp).Assembly });

            // it saves the battery, and a TV's GPU can be slow
            view.Host.RedrawOnlyWhenDirty = true;

            lineBox = new LineBox(this, () => app.WantsKey, line => app.SendLine(line), key => app.SendKey(key), () => app.DropHelp(),
                () => app.SetTyping(false));

            content = new KeyboardLayout(this, window.View, lineBox);

            // only now: the screens' elements need the images, which the view loads
            AppSettings settings = AppSettings.Load();

            voice = new AndroidVoice(ApplicationContext!);

            if (OperatingSystem.IsAndroidVersionAtLeast(33) && AndroidRecognizer.IsAvailable(this))
            {
                recognizer = new AndroidRecognizer(ApplicationContext!);
            }

            phoneVoice = new PhoneVoice(voice, new StreamedSpeaker(), VoiceModels.OnAndroid,
                VoiceSettings.Of(settings, VoiceModels.OnAndroid), recognizer);

            app = new PhoneApp(this, view.Layout, settings, new LocalGame(settings, new GameLibrary()));

            microphone.Failed += problem => RunOnUiThread(() => app.ShowMicrophoneProblem(problem));
            microphone.Heard += samples => app.Listen(samples);
            content.KeyboardChanged += app.UpdateScreen;

            SetContentView(content);
        }

        protected override void OnStart()
        {
            base.OnStart();

            app.Show();
        }

        protected override void OnStop()
        {
            app.Hide();

            base.OnStop();
        }

        protected override void OnDestroy()
        {
            connectionDialog?.Dismiss();
            serverDialog?.Dismiss();

            app.Close();
            view.Close();

            // not waited for: it may be in the middle of a sentence
            _ = Task.Run(voice.Dispose);

            recognizer?.Dispose();

            base.OnDestroy();
        }

        public override void OnConfigurationChanged(Configuration newConfig)
        {
            base.OnConfigurationChanged(newConfig);

            app.UpdateTheme();
        }

        // Closes what's open in the layout, as Escape does on a PC, before it leaves the app
        // (Newer versions of Android have another way, which the manifest turns off for now.)
#pragma warning disable CS0672, CA1422
        public override void OnBackPressed()
        {
            if (view.Layout.ActiveUIElement != view.Layout.RootUIElement)
            {
                InputManager input = view.Layout.InputManager;

                input.HandleInput(new WindowInputEvent { Type = WindowInputEventType.KeyDown, Key = (int)InputKey.Escape });
                input.HandleInput(new WindowInputEvent { Type = WindowInputEventType.KeyUp, Key = (int)InputKey.Escape });

                return;
            }

            base.OnBackPressed();
        }
#pragma warning restore CS0672, CA1422

        // The OK button of a remote control, which UILayout leaves to the app. When it's pressed, not released: the release of the
        // one that closes the dialog must not open it again.
        public override bool OnKeyDown([GeneratedEnum] Keycode keyCode, KeyEvent? e)
        {
            if (keyCode == Keycode.DpadCenter && (app.IsDisplayOnly || IsTv))
            {
                app.AskConnection();

                return true;
            }

            return base.OnKeyDown(keyCode, e);
        }

        public void Run(Action action) => RunOnUiThread(action);

        public void PrepareScreen(bool isDisplayOnly, bool isFromPC, bool isLight)
        {
            this.isFromPC = isFromPC;

            UpdateScreenOn();

            content.ApplyTheme(view.Layout.Theme);

            ShowSystemBars(isLight);
        }

        private void UpdateScreenOn() => window.View.KeepScreenOn = isFromPC || isMicrophoneOn;

        /// <summary>Gives the system's bars, which are over the app's background, symbols that can be seen there.</summary>
        private void ShowSystemBars(bool isLight)
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(30))
            {
                return;
            }

            const int both = (int)(WindowInsetsControllerAppearance.LightStatusBars | WindowInsetsControllerAppearance.LightNavigationBars);

            // makes the window's contents, which has the controller
            _ = Window!.DecorView;

            Window.InsetsController?.SetSystemBarsAppearance(isLight ? both : 0, both);
        }

        public void ShowTextBox(bool isShown, bool canTalk)
        {
            // for when the app comes back: the keyboard is there again if it was open
            Window!.SetSoftInputMode(SoftInput.AdjustResize | (isShown ? SoftInput.StateUnchanged : SoftInput.StateAlwaysHidden));

            lineBox.CanTalk = canTalk;

            content.ShowLineBox(isShown);
        }

        public void ClearTextBox() => lineBox.Clear();

        public void CloseKeyboard() => content.CloseKeyboard();

        public void ShowListening(ListeningState state) => lineBox.ShowListening(state);

        public IPhoneSpeaker? CreateSpeaker() => new StreamedSpeaker();

        public void AskForMicrophone()
        {
            if (!MayListen)
            {
                RequestPermissions([Manifest.Permission.RecordAudio], 0);
            }
        }

        public override void OnRequestPermissionsResult(int requestCode, string[] permissions,
            [GeneratedEnum] Permission[] grantResults)
        {
            base.OnRequestPermissionsResult(requestCode, permissions, grantResults);

            if (MayListen)
            {
                app.StartMicrophone();
            }
            else
            {
                app.ShowMicrophoneProblem("ZorkML can't hear you without the microphone. Allow it in Android's settings for the app.");
            }
        }

        public void StartMicrophone()
        {
            if (MayListen)
            {
                microphone.Start();

                isMicrophoneOn = true;

                UpdateScreenOn();
            }
        }

        public void StopMicrophone()
        {
            microphone.Stop();

            isMicrophoneOn = false;

            UpdateScreenOn();
        }

        /// <summary>Has the player choose a story file, with Android's file picker.</summary>
        public void ChooseStory()
        {
            Intent intent = new(Intent.ActionOpenDocument);

            intent.AddCategory(Intent.CategoryOpenable);

            // Android has no type for these files
            intent.SetType("*/*");

            try
            {
                StartActivityForResult(intent, OpenGameRequest);
            }
            catch (ActivityNotFoundException)
            {
                view.Layout.ShowContinuePopup("This device has no app to choose a file with.");
            }
        }

        protected override void OnActivityResult(int requestCode, [GeneratedEnum] Result resultCode, Intent? data)
        {
            base.OnActivityResult(requestCode, resultCode, data);

            if (requestCode == OpenGameRequest && resultCode == Result.Ok && data?.Data is AndroidUri file)
            {
                app.AddGame(NameOf(file), () => Read(file));
            }
        }

        private byte[] Read(AndroidUri file)
        {
            try
            {
                using Stream source = ContentResolver!.OpenInputStream(file) ?? throw new IOException("The file can't be read.");
                using MemoryStream contents = new();

                byte[] buffer = new byte[1 << 16];
                int count;

                while ((count = source.Read(buffer)) > 0)
                {
                    contents.Write(buffer, 0, count);

                    if (contents.Length > MaxFileSize)
                    {
                        throw new IOException("The file is too large.");
                    }
                }

                return contents.ToArray();
            }
            catch (Exception ex) when (ex is Java.IO.IOException or Java.Lang.SecurityException)
            {
                throw new IOException(ex.Message, ex);
            }
        }

        /// <summary>What a file that the player chose is called.</summary>
        private string NameOf(AndroidUri file)
        {
            using ICursor? cursor = ContentResolver!.Query(file, [IOpenableColumns.DisplayName], null, null, null);

            return cursor?.MoveToFirst() == true && cursor.GetString(0) is { Length: > 0 } name ? name : "Game";
        }

        public void AskConnection(string address, bool isDisplayOnly, Action<string, bool> confirm) =>
            connectionDialog = ConnectionDialog.Show(this, address, isDisplayOnly, confirm);

        public void OfferServers(IReadOnlyList<FoundServer> servers, Action<FoundServer> choose) =>
            serverDialog = ServerDialog.Show(this, servers, choose);

        public void CloseServerOffer() => serverDialog?.Dismiss();
    }
}
