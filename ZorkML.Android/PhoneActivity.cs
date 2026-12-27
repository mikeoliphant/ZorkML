using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Runtime;
using UILayout;
using ZorkML.Voice;
using Manifest = Android.Manifest;

namespace ZorkML.Android
{
    /// <summary>
    /// The app. It listens as long as it's on the screen, which it keeps on; in the background it hears nothing.
    /// </summary>
    [Activity(
        Label = "@string/app_name",
        MainLauncher = true,
        Theme = "@android:style/Theme.Material.NoActionBar",
        LaunchMode = LaunchMode.SingleInstance,
        ScreenOrientation = ScreenOrientation.FullUser,
        ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.ScreenSize |
            ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density | ConfigChanges.UiMode)]
    public class PhoneActivity : Activity
    {
        private const string AddressSetting = "address";
        private const string VoiceSetting = "voice";

        private readonly Microphone microphone = new();

        private Speaker speaker = null!;
        private VoiceClient client = null!;
        private LayoutView view = null!;
        private bool isVisible;

        private ISharedPreferences Settings => GetPreferences(FileCreationMode.Private)!;

        private string Address => Settings.GetString(AddressSetting, "") ?? "";

        protected override void OnCreate(Bundle? savedInstanceState)
        {
            base.OnCreate(savedInstanceState);

            speaker = new Speaker(this);

            StreamedSpeaker pcSpeaker = new();

            client = new VoiceClient(speaker, pcSpeaker)
            {
                Settings = VoiceSettings.Parse(Settings.GetString(VoiceSetting, "") ?? "") ?? new VoiceSettings(),
            };

            speaker.Failed += client.Show;
            pcSpeaker.Failed += client.Show;
            microphone.Failed += client.Show;
            microphone.Heard += client.Write;

            view = new LayoutView(this, new GpuLayout { ImageAssembly = typeof(PhoneActivity).Assembly }) { KeepScreenOn = true };

            // only now: its elements need the images, which the view loads
            view.Layout.RootUIElement = new PhoneScreen(client, () => Address, SetAddress, SetVoice);

            SetContentView(view);

            if (CheckSelfPermission(Manifest.Permission.RecordAudio) != Permission.Granted)
            {
                RequestPermissions([Manifest.Permission.RecordAudio], 0);
            }
        }

        protected override void OnStart()
        {
            base.OnStart();

            isVisible = true;

            StartMicrophone();

            if (Address.Length > 0)
            {
                client.Connect(Address);
            }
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
            view.Close();
            speaker.Dispose();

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
            if (isVisible && CheckSelfPermission(Manifest.Permission.RecordAudio) == Permission.Granted)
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

        private void SetAddress(string address)
        {
            using ISharedPreferencesEditor editor = Settings.Edit()!;

            editor.PutString(AddressSetting, address);
            editor.Apply();

            client.Connect(address);
        }
    }
}
