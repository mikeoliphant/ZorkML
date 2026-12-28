using ZorkML.Voice;

namespace ZorkML.UILayout
{
    /// <summary>What <see cref="PhoneApp"/> needs of the device it's on. Everything is called on the UI thread.</summary>
    public interface IPhonePlatform
    {
        /// <summary>Whether it's a TV, with a remote control and no touch.</summary>
        bool IsTv { get; }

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

        /// <summary>Makes what a PC's game is heard with; nulls if it isn't.</summary>
        (IPhoneVoice? Own, IStreamedVoice? PC) CreateVoices();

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
    }

    /// <summary>The device's own voice.</summary>
    public interface IPhoneVoice : IDisposable
    {
        /// <summary>Raised when a text has been read, was stopped, or couldn't be read. On any thread.</summary>
        event Action<int>? Ended;

        event Action<string>? Failed;

        bool IsSpeaking { get; }

        void Say(int number, string text);

        void StopSpeaking();
    }

    /// <summary>Plays the PC's voice, which arrives in pieces. Each text that's read has a number.</summary>
    public interface IStreamedVoice
    {
        /// <summary>Raised when a text has been played, was stopped, or couldn't be played. On any thread.</summary>
        event Action<int>? Ended;

        event Action<string>? Failed;

        bool IsSpeaking { get; }

        /// <summary>For a new connection, whose numbers start again.</summary>
        void Reset();

        /// <summary>Plays 16-bit mono samples, after the ones before.</summary>
        void Add(int number, int sampleRate, byte[] samples);

        /// <summary>Marks a place between the samples of a text.</summary>
        void MarkPlace(int number, int place);

        /// <summary>Drops the samples that are waiting, from the first place among them.</summary>
        /// <returns>The place, or -1 if there's none.</returns>
        int DropFromNextPlace(int number);

        /// <summary>That was all of a text: it ends when it has been played.</summary>
        void Complete(int number);

        void StopSpeaking();
    }
}
