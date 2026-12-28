using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Runtime;
using Android.Views;
using UILayout;
using ZorkML.Voice;
using Manifest = Android.Manifest;

namespace ZorkML.Android
{
    /// <summary>
    /// The app. It listens as long as it's on the screen, which it keeps on; in the background it hears nothing. The player can
    /// also type, and then it doesn't listen at all. On a TV, or if the player wants, it only shows the game: the text and the map.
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
    public class PhoneActivity : Activity
    {
        private const string AddressSetting = "address";
        private const string VoiceSetting = "voice";
        private const string DisplayOnlySetting = "displayOnly";
        private const string TypingSetting = "typing";

        private readonly Microphone microphone = new();

        // the phone's own voice; null while the device only shows the game
        private Speaker? speaker;

        private VoiceClient client = null!;
        private LayoutView view = null!;
        private KeyboardLayout content = null!;

        // null while the device only shows the game
        private PhoneScreen? screen;

        private bool isVisible;

        private AlertDialog? connectionDialog;
        private AlertDialog? serverDialog;

        // the servers that the player was asked to choose from, by their ids
        private string offeredServers = "";

        private ISharedPreferences Settings => GetPreferences(FileCreationMode.Private)!;

        private string Address => Settings.GetString(AddressSetting, "") ?? "";

        private bool IsTv => PackageManager!.HasSystemFeature(PackageManager.FeatureLeanback);

        /// <summary>Whether this device only shows the game: a TV, unless the player wants something else.</summary>
        private bool IsDisplayOnly => Settings.GetBoolean(DisplayOnlySetting, IsTv);

        /// <summary>Whether the player types, and doesn't talk.</summary>
        private bool IsTyping => !IsDisplayOnly && Settings.GetBoolean(TypingSetting, false);

        protected override void OnCreate(Bundle? savedInstanceState)
        {
            base.OnCreate(savedInstanceState);

            microphone.Failed += problem => client.Show(problem);
            microphone.Heard += samples => client.Write(samples);

            view = new LayoutView(this, new GpuLayout { ImageAssembly = typeof(PhoneActivity).Assembly }) { KeepScreenOn = true };

            LineBox lineBox = new(this, view.Layout.Theme, () => client.WantsKey, line => client.SendLine(line), key => client.SendKey(key),
                () => SetTyping(false));

            content = new KeyboardLayout(this, view, lineBox);
            content.KeyboardChanged += UpdateScreen;

            // only now: the screen's elements need the images, which the view loads
            CreateScreen();

            SetContentView(content);
        }

        /// <summary>Makes the client and the screen for what the device is for.</summary>
        private void CreateScreen()
        {
            // little changes there, and a TV's GPU can be slow
            view.Host.RedrawOnlyWhenDirty = IsDisplayOnly;

            if (IsDisplayOnly)
            {
                client = new VoiceClient();

                WatchConnection();

                screen = null;
                view.Layout.RootUIElement = new DisplayScreen(client, IsTv, () => Address, AskConnection);

                ShowLineBox();

                return;
            }

            speaker = new Speaker(this);

            StreamedSpeaker pcSpeaker = new();

            client = new VoiceClient(speaker, pcSpeaker)
            {
                Settings = VoiceSettings.Parse(Settings.GetString(VoiceSetting, "") ?? "") ?? new VoiceSettings(),
                IsTyping = IsTyping,
            };

            WatchConnection();

            speaker.Failed += client.Show;
            pcSpeaker.Failed += client.Show;

            screen = new PhoneScreen(client, () => Address, AskConnection, () => SetTyping(true), SetVoice, GetMapShare, SetMapShare);
            view.Layout.RootUIElement = screen;

            ShowLineBox();

            if (!IsTyping)
            {
                AskForMicrophone();
            }
        }

        private void AskForMicrophone()
        {
            if (CheckSelfPermission(Manifest.Permission.RecordAudio) != Permission.Granted)
            {
                RequestPermissions([Manifest.Permission.RecordAudio], 0);
            }
        }

        /// <summary>Changes between typing and talking, and remembers it.</summary>
        private void SetTyping(bool isTyping)
        {
            using ISharedPreferencesEditor editor = Settings.Edit()!;

            editor.PutBoolean(TypingSetting, isTyping);
            editor.Apply();

            if (isTyping)
            {
                microphone.Stop();
            }

            client.IsTyping = isTyping;

            ShowLineBox();

            if (!isTyping)
            {
                AskForMicrophone();
                StartMicrophone();
            }
        }

        /// <summary>Shows the text box and the keyboard while the player types.</summary>
        private void ShowLineBox()
        {
            // for when the app comes back: the keyboard is there again
            Window!.SetSoftInputMode(SoftInput.AdjustResize | (IsTyping ? SoftInput.StateAlwaysVisible : SoftInput.StateAlwaysHidden));

            content.ShowLineBox(IsTyping);

            UpdateScreen();
        }

        private void UpdateScreen() => screen?.SetTyping(IsTyping, IsTyping && content.IsKeyboardOpen);

        // The OK button of a remote control, which UILayout leaves to the app. When it's pressed, not released: the release of the
        // one that closes the dialog must not open it again.
        public override bool OnKeyDown([GeneratedEnum] Keycode keyCode, KeyEvent? e)
        {
            if (keyCode == Keycode.DpadCenter && (IsDisplayOnly || IsTv))
            {
                AskConnection();

                return true;
            }

            return base.OnKeyDown(keyCode, e);
        }

        protected override void OnStart()
        {
            base.OnStart();

            isVisible = true;

            StartMicrophone();

            Connect();
        }

        protected override void OnStop()
        {
            isVisible = false;

            microphone.Stop();
            client.Disconnect();

            base.OnStop();
        }

        protected override void OnDestroy()
        {
            connectionDialog?.Dismiss();
            serverDialog?.Dismiss();

            view.Close();
            speaker?.Dispose();

            base.OnDestroy();
        }

        public override void OnRequestPermissionsResult(int requestCode, string[] permissions,
            [GeneratedEnum] Permission[] grantResults)
        {
            base.OnRequestPermissionsResult(requestCode, permissions, grantResults);

            if (CheckSelfPermission(Manifest.Permission.RecordAudio) == Permission.Granted)
            {
                StartMicrophone();
            }
            else
            {
                client.Show("ZorkML can't hear you without the microphone. Allow it in Android's settings for the app.");
            }
        }

        private void StartMicrophone()
        {
            if (isVisible && !IsDisplayOnly && !IsTyping && CheckSelfPermission(Manifest.Permission.RecordAudio) == Permission.Granted)
            {
                microphone.Start();
            }
        }

        private void SetVoice(VoiceSettings voice)
        {
            using ISharedPreferencesEditor editor = Settings.Edit()!;

            editor.PutString(VoiceSetting, voice.ToString());
            editor.Apply();

            client.Settings = voice;
        }

        /// <summary>How much of the screen the player gave the map, or null if they left it.</summary>
        /// <param name="isBeside">With the phone held sideways.</param>
        private float? GetMapShare(bool isBeside)
        {
            float share = Settings.GetFloat(MapShareSetting(isBeside), -1);

            return share >= 0 ? share : null;
        }

        private void SetMapShare(bool isBeside, float? share)
        {
            using ISharedPreferencesEditor editor = Settings.Edit()!;

            editor.PutFloat(MapShareSetting(isBeside), share ?? -1);
            editor.Apply();
        }

        private static string MapShareSetting(bool isBeside) => isBeside ? "mapShareBeside" : "mapShareAbove";

        private void AskConnection() => connectionDialog = ConnectionDialog.Show(this, Address, IsDisplayOnly, SetConnection);

        private void Connect()
        {
            offeredServers = "";

            client.Connect(Address);
        }

        /// <summary>Follows what becomes of the client's connection.</summary>
        private void WatchConnection()
        {
            VoiceClient watched = client;

            watched.Connected += address => RunOnUiThread(() =>
            {
                if (client != watched || !watched.IsConnected)
                {
                    return;
                }

                // it may have been found, and not entered
                SaveAddress(address);

                serverDialog?.Dismiss();
            });

            watched.SeveralFound += servers => RunOnUiThread(() =>
            {
                if (client == watched)
                {
                    OfferServers(servers);
                }
            });
        }

        /// <summary>Has the player choose a server, unless they're busy with that or didn't want any of these.</summary>
        private void OfferServers(IReadOnlyList<FoundServer> servers)
        {
            string offered = string.Join(' ', servers.Select(server => server.Id));

            if (!isVisible || client.IsConnected || offered == offeredServers || connectionDialog?.IsShowing == true)
            {
                return;
            }

            offeredServers = offered;

            serverDialog?.Dismiss();

            serverDialog = ServerDialog.Show(this, servers, server =>
            {
                SaveAddress(server.Address);

                Connect();
            });
        }

        private void SaveAddress(string address)
        {
            using ISharedPreferencesEditor editor = Settings.Edit()!;

            editor.PutString(AddressSetting, address);
            editor.Apply();
        }

        /// <summary>Remembers the PC's address, if there is one, and what the device is for, and connects.</summary>
        private void SetConnection(string address, bool isDisplayOnly)
        {
            bool isOtherUse = isDisplayOnly != IsDisplayOnly;

            SaveAddress(address);

            using ISharedPreferencesEditor editor = Settings.Edit()!;

            editor.PutBoolean(DisplayOnlySetting, isDisplayOnly);
            editor.Apply();

            if (isOtherUse)
            {
                ChangeUse();
            }

            // the app can have left the screen: it connects when it's back
            if (isVisible)
            {
                Connect();
            }
        }

        /// <summary>Starts again as what the device is for now.</summary>
        private void ChangeUse()
        {
            microphone.Stop();
            client.Disconnect();

            speaker?.Dispose();
            speaker = null;

            CreateScreen();

            StartMicrophone();
        }
    }
}
