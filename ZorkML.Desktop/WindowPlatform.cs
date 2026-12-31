using System.Collections.Concurrent;
using UILayout;
using ZorkML.Remote;
using ZorkML.UI;

namespace ZorkML.Desktop
{
    /// <summary>
    /// The app in a window on the PC. The player types at the prompt. It plays from another PC by typing only: it doesn't listen or
    /// speak then.
    /// </summary>
    public abstract class WindowPlatform(Layout layout, AppSettings settings) : IPhonePlatform
    {
        private const float ServerListWidth = 280;

        private readonly ConcurrentQueue<Action> actions = new();

        // where the player last opened a story, which needn't be where the games are
        private readonly FolderMemory storyFolder = new() { Last = settings.StoryFolder };

        private InputDialog? connectionDialog;
        private InputDialog? serverDialog;

        /// <summary>The app, once it's there.</summary>
        public PhoneApp? App { get; set; }

        protected Layout Layout => layout;

        protected AppSettings Settings => settings;

        public bool IsTv => false;

        public abstract bool IsForTouch { get; }

        public bool HasTextBox => false;

        public bool CanTalk => false;

        public bool IsSystemLight => SystemTheme.IsLight;

        public bool IsKeyboardOpen => false;

        public bool IsAskingConnection => connectionDialog != null;

        public virtual IGameVoice? GameVoice => null;

        public virtual Action<string>? ShowFolder => null;

        /// <summary>To be called once the <see cref="App"/> is there.</summary>
        public virtual void Start()
        {
        }

        /// <summary>To be called each frame.</summary>
        public virtual void Update()
        {
            while (actions.TryDequeue(out Action? action))
            {
                action();
            }

            // not under a dialog, which has the old colors
            if (layout.ActiveUIElement == layout.RootUIElement)
            {
                App?.UpdateTheme();
            }
        }

        public void Run(Action action) => actions.Enqueue(action);

        public void ChooseStory()
        {
            // the player can have moved it
            storyFolder.Default = App?.Game.Library.Folder;

            string? path = layout.GetFile(storyFolder, "Story Files", string.Join(",", [.. GameLibrary.Extensions, "zip"]));

            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            settings.StoryFolder = storyFolder.Last;

            App?.Game.SaveSettings();

            // what's in it can only be played once it's out
            if (Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            {
                App?.AddGame(Path.GetFileName(path), () => File.ReadAllBytes(path));

                return;
            }

            App?.Game.Open(path);
        }

        public virtual bool AskForSave(SaveQuestion question) => false;

        public virtual InputDialog? CreateSettings() => null;

        public void AskConnection(string address, bool isDisplayOnly, Action<string, bool> confirm)
        {
            connectionDialog = new TextDialog("The PC's address, or empty to look for it:", address, answer =>
            {
                connectionDialog = null;

                if (answer != null)
                {
                    confirm(answer.Trim(), isDisplayOnly);
                }
            });

            layout.ShowPopup(connectionDialog);
        }

        public void OfferServers(IReadOnlyList<FoundServer> servers, Action<FoundServer> choose)
        {
            DropDown<FoundServer> list = new() { DesiredWidth = ServerListWidth };

            list.SetItems(servers.Select(server => ($"{server.Game}, on {server.PC}", server)));

            VerticalStack rows = new() { ChildSpacing = 8 };
            rows.Children.Add(new TextBlock("Which game?"));
            rows.Children.Add(list);

            serverDialog = new InputDialog(rows,
                new DialogInput
                {
                    Text = "Play",
                    CloseOnInput = true,
                    IsPrimary = true,
                    Action = () =>
                    {
                        serverDialog = null;

                        choose(list.Value);
                    },
                },
                new DialogInput { Text = "Cancel", CloseOnInput = true, IsCancel = true, Action = () => serverDialog = null });

            layout.ShowPopup(serverDialog);
        }

        public void CloseServerOffer()
        {
            serverDialog?.Exit();
            serverDialog = null;
        }

        public void PrepareScreen(bool isDisplayOnly, bool isFromPC, bool isLight)
        {
        }

        public void ShowTextBox(bool isShown, bool canTalk)
        {
        }

        public void ClearTextBox()
        {
        }

        public void CloseKeyboard()
        {
        }


        public void AskForMicrophone()
        {
        }

        public void StartMicrophone()
        {
        }

        public void StopMicrophone()
        {
        }
    }
}
