using UILayout;
using ZorkML.Remote;

namespace ZorkML.UI
{
    /// <summary>How the text of a PC's game is read: with one of the PC's speech models, or with the phone's own.</summary>
    public class VoiceDialog : InputDialog
    {
        private readonly VoiceOptions options;

        /// <param name="setVoice">Remembers how to read, and changes to it.</param>
        public VoiceDialog(VoiceClient client, Action<VoiceSettings> setVoice)
            : base(null, new DialogInput { Text = "Close", CloseOnInput = true, IsPrimary = true, IsCancel = true })
        {
            options = new VoiceOptions([.. VoiceModels.OnPC, .. VoiceModels.OnAndroid], client.Settings, client.NarratorsOf, DescribeNone, setVoice);

            SetContents(options);

            string DescribeNone(VoiceModel model) => model == VoiceModel.Android || client.NarratorsOf(model).Count > 0 ? "Default"
                                                   : client.IsConnected ? "None on the PC"
                                                   : "Not connected";
        }

        public override void HandleInput(InputManager inputManager)
        {
            base.HandleInput(inputManager);

            options.Update();
        }
    }
}
