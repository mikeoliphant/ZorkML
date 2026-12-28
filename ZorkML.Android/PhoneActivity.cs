using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Database;
using Android.OS;
using Android.Provider;
using Android.Runtime;
using Android.Views;
using UILayout;
using ZorkML.UILayout;
using ZorkML.Voice;
using AndroidUri = Android.Net.Uri;
using Manifest = Android.Manifest;

namespace ZorkML.Android
{
    /// <summary>
    /// The app. It plays games on the phone itself, by typing, and goes on where the player left them. It can also play from the PC:
    /// then it listens as long as it's on the screen, which it keeps on; in the background it hears nothing. The player can also
    /// type there, and then it doesn't listen at all. On a TV, or if the player wants, it only shows the PC's game: the text and the
    /// map.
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
        private const string FromPCSetting = "fromPC";
        private const string GameSetting = "game";
        private const string MapSetting = "map";
        private const string LightModeSetting = "lightMode";

        private const int OpenGameRequest = 1;

        // for a story file to be read, with its extras; a Blorb with much sound can be some tens of megabytes
        private const int MaxFileSize = 128 << 20;

        // for a game to end, when the app does
        private static readonly TimeSpan MaxEndTime = TimeSpan.FromSeconds(2);

        private readonly Microphone microphone = new();

        // the phone's own voice; null while the device only shows the game
        private Speaker? speaker;

        private VoiceClient client = null!;
        private LayoutView view = null!;
        private KeyboardLayout content = null!;
        private LineBox lineBox = null!;
        private GameLibrary library = null!;

        private readonly IfdbClient ifdb = new();

        // null while the device only shows the game
        private StoryScreen? screen;

        // the game that's played on the phone itself, if there is one, and its path
        private GameRunner? runner;
        private string? gamePath;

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

        /// <summary>Whether it's the PC that plays the game.</summary>
        private bool IsFromPC => IsDisplayOnly || Settings.GetBoolean(FromPCSetting, false);

        /// <summary>Whether the player types, and doesn't talk, while playing from the PC.</summary>
        private bool IsTypingToPC => IsFromPC && !IsDisplayOnly && Settings.GetBoolean(TypingSetting, false);

        /// <summary>Whether there's something to type into.</summary>
        private bool IsTyping => IsFromPC ? IsTypingToPC : runner is { IsFinished: false };

        private bool IsLightMode => Settings.GetBoolean(LightModeSetting, false);

        protected override void OnCreate(Bundle? savedInstanceState)
        {
            base.OnCreate(savedInstanceState);

            microphone.Failed += problem => client.Show(problem);
            microphone.Heard += samples => client.Write(samples);

            view = new LayoutView(this, new GpuLayout { ImageAssembly = typeof(PhoneActivity).Assembly }) ;

            library = new GameLibrary();

            lineBox = new LineBox(this, () => IsFromPC ? client.WantsKey : runner is { WantsKey: true }, SendLine, SendKey, () => SetTyping(false));

            content = new KeyboardLayout(this, view, lineBox);
            content.KeyboardChanged += UpdateScreen;

            if (!IsFromPC && Settings.GetString(GameSetting, "") is { Length: > 0 } lastGame && File.Exists(lastGame))
            {
                StartRunner(lastGame);
            }

            // only now: the screen's elements need the images, which the view loads
            CreateScreen();

            SetContentView(content);
        }

        /// <summary>Makes the client and the screen for what the device is for.</summary>
        private void CreateScreen()
        {
            // little changes there, and a TV's GPU can be slow
            view.Host.RedrawOnlyWhenDirty = IsDisplayOnly;

            // someone who types touches it often enough
            view.KeepScreenOn = IsFromPC;

            // first: what's made below takes them
            (IsLightMode ? ThemeColors.Light : ThemeColors.Dark).ApplyTo(view.Layout.Theme);
            StoryText.IsLight = IsLightMode;
            content.ApplyTheme(view.Layout.Theme);
            ShowSystemBars();

            if (!IsFromPC)
            {
                CreateLocalScreen();

                return;
            }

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
                IsTyping = IsTypingToPC,
            };

            WatchConnection();

            speaker.Failed += client.Show;
            pcSpeaker.Failed += client.Show;

            screen = new PhoneScreen(CreateBar(GameList.LastValue), client, () => Address, AskConnection, () => SetTyping(true), SetVoice, GetMapShare, SetMapShare);
            view.Layout.RootUIElement = screen;

            ShowLineBox();

            if (!IsTyping)
            {
                AskForMicrophone();
            }
        }

        /// <summary>Gives the system's bars, which are over the app's background, symbols that can be seen there.</summary>
        private void ShowSystemBars()
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(30))
            {
                return;
            }

            const int both = (int)(WindowInsetsControllerAppearance.LightStatusBars | WindowInsetsControllerAppearance.LightNavigationBars);

            // makes the window's contents, which has the controller
            _ = Window!.DecorView;

            Window.InsetsController?.SetSystemBarsAppearance(IsLightMode ? both : 0, both);
        }

        private void CreateLocalScreen()
        {
            // it stays unconnected
            client = new VoiceClient();

            // it may have been on another screen before
            runner?.ShowAgain();

            screen = new LocalScreen(CreateBar(gamePath), library, runner, ShowLineBox, IsLightMode, GetMapShare, SetMapShare);
            view.Layout.RootUIElement = screen;

            ShowLineBox();
        }

        private PhoneBar CreateBar(string? shownGame) =>
            new(library, shownGame, new PhoneActions(ChangeGame, FindGames, OpenGame, ShowMap, ShowSettings));

        /// <summary>Plays a game on the phone, or goes over to the PC's.</summary>
        private void ChangeGame(string path)
        {
            bool isFromPC = path == GameList.LastValue;

            using ISharedPreferencesEditor editor = Settings.Edit()!;

            editor.PutBoolean(FromPCSetting, isFromPC);

            if (!isFromPC)
            {
                editor.PutString(GameSetting, path);
            }

            editor.Apply();

            if (isFromPC)
            {
                // its place is kept
                runner?.Stop(MaxEndTime);
                runner = null;
                gamePath = null;
            }
            else
            {
                StartRunner(path);
            }

            lineBox.Clear();

            ChangeUse();

            if (isFromPC && isVisible)
            {
                Connect();
            }
        }

        private void StartRunner(string path)
        {
            GameRunner? previous = runner;

            gamePath = path;
            runner = new GameRunner { KeepsPlace = true };
            runner.Start(path, null, previous: previous);
        }

        private bool SendLine(string line)
        {
            if (IsFromPC)
            {
                return client.SendLine(line);
            }

            if (runner is not { IsBusy: false, IsFinished: false })
            {
                return false;
            }

            runner.Submit(line);

            return true;
        }

        private void SendKey(string key)
        {
            if (IsFromPC)
            {
                client.SendKey(key);

                return;
            }

            runner?.Submit(key);
        }

        private void FindGames()
        {
            content.CloseKeyboard();

            view.Layout.ShowPopup(new FindGamesDialog(ifdb, library, ChangeGame));
        }

        /// <summary>Has the player choose a story file, with Android's file picker.</summary>
        private void OpenGame()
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
                _ = AddGameAsync(file);
            }
        }

        /// <summary>Copies a story file, or a zip with one, to the games on the phone, and plays it.</summary>
        private async Task AddGameAsync(AndroidUri file)
        {
            string problem;

            try
            {
                IReadOnlyList<string> stories = await Task.Run(() => AddGame(file));

                // another activity can have taken over meanwhile
                if (IsDestroyed)
                {
                    return;
                }

                if (stories.Count == 1)
                {
                    ChangeGame(stories[0]);
                }
                else
                {
                    view.Layout.ShowContinuePopup($"{stories.Count} games were added. Choose one at the top.");
                }

                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Java.IO.IOException or Java.Lang.SecurityException)
            {
                problem = ex.Message;
            }

            if (!IsDestroyed)
            {
                view.Layout.ShowContinuePopup($"The game couldn't be added.\n{problem}");
            }
        }

        private IReadOnlyList<string> AddGame(AndroidUri file)
        {
            string name = NameOf(file);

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

            GameInstaller installer = new(library);

            if (GameArchive.IsZip(contents.ToArray()))
            {
                return installer.Install(new GameInfo(Path.GetFileNameWithoutExtension(name), "", null), name, contents.ToArray(), null, null);
            }

            // for its name, and to find out whether it's there already
            string folder = Path.Combine(CacheDir!.AbsolutePath, $"add-{Guid.NewGuid():N}");
            string copy = Path.Combine(folder, FileNames.MakeSafe(name));

            Directory.CreateDirectory(folder);

            try
            {
                File.WriteAllBytes(copy, contents.ToArray());

                return [installer.InstallCopy(copy)];
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }

        /// <summary>What a file that the player chose is called.</summary>
        private string NameOf(AndroidUri file)
        {
            using ICursor? cursor = ContentResolver!.Query(file, [IOpenableColumns.DisplayName], null, null, null);

            return cursor?.MoveToFirst() == true && cursor.GetString(0) is { Length: > 0 } name ? name : "Game";
        }

        /// <summary>Shows the map or hides it, and remembers it.</summary>
        private void ShowMap(bool isShown)
        {
            using ISharedPreferencesEditor editor = Settings.Edit()!;

            editor.PutBoolean(MapSetting, isShown);
            editor.Apply();

            // there's no room for both; a tap on the text box brings the keyboard back
            if (isShown && content.IsKeyboardOpen)
            {
                content.CloseKeyboard();
            }

            UpdateScreen();
        }

        private void ShowSettings()
        {
            content.CloseKeyboard();

            PhoneSettingsDialog? dialog = null;

            dialog = new PhoneSettingsDialog(IsLightMode, isLight =>
            {
                using ISharedPreferencesEditor editor = Settings.Edit()!;

                editor.PutBoolean(LightModeSetting, isLight);
                editor.Apply();

                // everything is made again, in the other colors
                dialog!.Exit();

                ChangeUse();

                if (isVisible && IsFromPC)
                {
                    Connect();
                }

                ShowSettings();
            });

            view.Layout.ShowPopup(dialog);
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

            lineBox.CanTalk = IsFromPC;

            content.ShowLineBox(IsTyping);

            UpdateScreen();
        }

        private void UpdateScreen()
        {
            (screen as PhoneScreen)?.SetTyping(IsTyping);

            screen?.ArrangeMap(Settings.GetBoolean(MapSetting, true), IsTyping && content.IsKeyboardOpen);
        }

        // Closes what's open in the layout, as Escape does on a PC, before it leaves the app
        // (Newer versions of Android have another way, which the manifest turns off for now.)
#pragma warning disable CS0672, CA1422
        public override void OnBackPressed()
        {
            if (view.Layout.ActiveUIElement != view.Layout.RootUIElement)
            {
                view.Host.Key(InputKey.Escape, true);
                view.Host.Key(InputKey.Escape, false);

                return;
            }

            base.OnBackPressed();
        }
#pragma warning restore CS0672, CA1422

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

            runner?.Stop(MaxEndTime);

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
            if (isVisible && IsFromPC && !IsDisplayOnly && !IsTyping && CheckSelfPermission(Manifest.Permission.RecordAudio) == Permission.Granted)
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
            if (!IsFromPC)
            {
                return;
            }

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

            // it was the PC's game before, and stays that
            editor.PutBoolean(FromPCSetting, true);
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
