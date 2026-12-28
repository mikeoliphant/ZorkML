using UILayout;
using ZorkML.Remote;
using ZorkML.Narration;

namespace ZorkML.UI
{
    /// <summary>
    /// What <see cref="PhoneApp"/> needs of the device it's on, and what it can do more there: that's what has a default here.
    /// Everything is called on the UI thread.
    /// </summary>
    public interface IPhonePlatform
    {
        /// <summary>Whether it's a TV, with a remote control and no touch.</summary>
        bool IsTv { get; }

        /// <summary>Whether it's used with a finger, and not with a mouse.</summary>
        bool IsForTouch { get; }

        /// <summary>Whether the player types into a text box of the system's, with a keyboard on the screen. If not, they type at a
        /// prompt in the text.</summary>
        bool HasTextBox { get; }

        /// <summary>Whether the app can listen and speak here, while a PC plays the game.</summary>
        bool CanTalk { get; }

        /// <summary>Whether the system's own colors are light.</summary>
        bool IsSystemLight { get; }

        /// <summary>Whether the keyboard on the screen is open.</summary>
        bool IsKeyboardOpen { get; }

        /// <summary>Called before a screen is made, with the theme's colors already set.</summary>
        void PrepareScreen(bool isDisplayOnly, bool isFromPC, bool isLight);

        /// <summary>Shows the text box and the keyboard, or hides them.</summary>
        /// <param name="canTalk">Whether it has a button to change to talking.</param>
        void ShowTextBox(bool isShown, bool canTalk);

        /// <summary>Drops what was typed in the text box, as for another game.</summary>
        void ClearTextBox();

        void CloseKeyboard();

        /// <summary>Shows in the text box, while it's empty, how listening goes for a game that's played here. Called when that
        /// changes.</summary>
        void ShowListening(ListeningState state)
        {
        }

        /// <summary>The device's own speech model, to read a PC's game with. Null if it has none.</summary>
        IVoice? OwnVoice => null;

        /// <summary>Makes what a PC's game is heard on; null if it isn't.</summary>
        IPhoneSpeaker? CreateSpeaker() => null;

        /// <summary>Asks if the app may use the microphone, if that isn't settled.</summary>
        void AskForMicrophone();

        /// <summary>Listens, if it may.</summary>
        void StartMicrophone();

        void StopMicrophone();

        /// <summary>Has the player choose a story file, or a zip with one, and passes it to <see cref="PhoneApp.AddGame"/>.</summary>
        void ChooseStory();

        /// <summary>Whether the player is being asked for the PC's address.</summary>
        bool IsAskingConnection { get; }

        /// <summary>Asks for the PC's address, and what this device is for.</summary>
        /// <param name="confirm">Called with the address, which is empty to look for the PC, and whether the device only shows the game.</param>
        void AskConnection(string address, bool isDisplayOnly, Action<string, bool> confirm);

        /// <summary>Asks which of several servers to connect to.</summary>
        void OfferServers(IReadOnlyList<FoundServer> servers, Action<FoundServer> choose);

        /// <summary>Takes that question back.</summary>
        void CloseServerOffer();

        /// <summary>Runs something on the UI thread. Called on any thread.</summary>
        void Run(Action action);

        /// <summary>Reads and listens while the game is played here. Null if nothing does.</summary>
        IGameVoice? GameVoice => null;

        /// <summary>Shows a folder in the system's file manager. Null if there's no such thing.</summary>
        Action<string>? ShowFolder => null;

        /// <summary>Asks which file to save to or to restore from, with the system's own dialogs.</summary>
        /// <returns>False if it has none. Then the app asks.</returns>
        bool AskForSave(SaveQuestion question) => false;

        /// <summary>The settings, if there are more here than the usual ones.</summary>
        InputDialog? CreateSettings() => null;
    }
}
