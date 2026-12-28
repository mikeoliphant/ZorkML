using System.Collections.Concurrent;
using UILayout;
using ZorkML.Remote;
using ZorkML.UI;

namespace ZorkML.Desktop
{
    /// <summary>
    /// The app as on a phone, but in a window on the PC. The player types at the prompt, as in ZorkML's usual window. It plays
    /// from another PC by typing only: it doesn't listen or speak.
    /// </summary>
    public class WindowPhone(Layout layout) : IPhonePlatform
    {
        private const float ServerListWidth = 280;

        private readonly ConcurrentQueue<Action> actions = new();

        private InputDialog? connectionDialog;
        private InputDialog? serverDialog;

        /// <summary>The app, once it's there.</summary>
        public PhoneApp? App { get; set; }

        public bool IsTv => false;

        public bool HasTextBox => false;

        public bool CanTalk => false;

        public bool IsSystemLight => SystemTheme.IsLight;

        public bool IsKeyboardOpen => false;

        public bool IsAskingConnection => connectionDialog != null;

        /// <summary>To be called each frame.</summary>
        public void Update()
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
            string? path = layout.GetFile("", "Story Files", string.Join(",", [.. GameLibrary.Extensions, "zip"]));

            if (!string.IsNullOrEmpty(path))
            {
                App?.AddGame(Path.GetFileName(path), () => File.ReadAllBytes(path));
            }
        }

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

        public (IPhoneVoice? Own, IStreamedVoice? PC) CreateVoices() => (null, null);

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
