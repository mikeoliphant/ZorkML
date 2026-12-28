namespace ZorkML
{
    public enum VoiceSource : byte
    {
        /// <summary>The phone's own.</summary>
        Phone,

        /// <summary>The PC's, if it has one.</summary>
        PC,
    }

    /// <summary>The speech models the PC's voice can use.</summary>
    public enum VoiceModel : byte
    {
        PocketTts,
        Kokoro,
    }

    /// <summary>How the player wants the text to be read.</summary>
    /// <param name="Narrator">For the PC's voice: who it speaks as. Empty for its default.</param>
    /// <param name="IsJoined">For the PC's voice: whether it reads several sentences in one go, but for the first.</param>
    /// <param name="Model">For the PC's voice: the speech model.</param>
    /// <param name="IsOnGraphicsCard">For the PC's voice: whether it runs on the graphics card, and not on the CPU.</param>
    public record VoiceSettings(VoiceSource Source = VoiceSource.PC, string Narrator = "", bool IsJoined = false,
                                VoiceModel Model = VoiceModel.PocketTts, bool IsOnGraphicsCard = false)
    {
        public override string ToString() => $"{Source}\n{Narrator}\n{IsJoined}\n{Model}\n{IsOnGraphicsCard}";

        /// <summary>From <see cref="ToString"/>, or null if it's something else.</summary>
        public static VoiceSettings? Parse(string text)
        {
            if (text.Split('\n') is not [string source, string narrator, string isJoined, string model, string isOnGraphicsCard] ||
                !Enum.TryParse(source, out VoiceSource whose) || !bool.TryParse(isJoined, out bool joined) ||
                !Enum.TryParse(model, out VoiceModel which) || !bool.TryParse(isOnGraphicsCard, out bool onGraphicsCard))
            {
                return null;
            }

            return new VoiceSettings(whose, narrator, joined, which, onGraphicsCard);
        }
    }
}
