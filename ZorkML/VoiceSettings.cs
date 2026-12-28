using ZorkML.Narration;

namespace ZorkML
{
    /// <summary>The speech models there are to read with.</summary>
    public enum VoiceModel : byte
    {
        PocketTts,
        Kokoro,

        /// <summary>Android's text-to-speech, which is always there on a phone.</summary>
        Android,
    }

    /// <summary>How the player wants the text to be read.</summary>
    /// <param name="Narrator">Who the model speaks as. Empty for its default.</param>
    /// <param name="IsJoined">Whether it reads several sentences in one go, but for the first.</param>
    /// <param name="Model">The speech model.</param>
    /// <param name="IsOnGraphicsCard">For the PC's models: whether it runs on the graphics card, and not on the CPU.</param>
    public record VoiceSettings(string Narrator = "", bool IsJoined = false, VoiceModel Model = VoiceModel.PocketTts,
                                bool IsOnGraphicsCard = false)
    {
        // where the model runs, in the text form
        private const string OnPhone = "Phone";
        private const string OnPC = "PC";

        /// <summary>Whether the model runs on the phone, also when a PC plays the game.</summary>
        public bool IsPhonesOwn => Model == VoiceModel.Android;

        /// <summary>The part of it that whatever reads the text has to know.</summary>
        public ReadingSettings Reading => new(Narrator, IsJoined);

        /// <summary>What the app's settings say about a game that's played on this device.</summary>
        /// <param name="models">The models it has. The first is the default.</param>
        public static VoiceSettings Of(AppSettings settings, IReadOnlyList<(string Name, VoiceModel Model)> models)
        {
            bool isKnown = Enum.TryParse(settings.VoiceModel, out VoiceModel model) && models.Any(item => item.Model == model);

            return new VoiceSettings(settings.Narrator ?? "", settings.AreSentencesJoined, isKnown ? model : models[0].Model,
                settings.IsVoiceOnGraphicsCard);
        }

        /// <summary>Puts these in the app's settings, for games that are played on this device.</summary>
        public void ApplyTo(AppSettings settings)
        {
            settings.VoiceModel = $"{Model}";
            settings.Narrator = Narrator;
            settings.AreSentencesJoined = IsJoined;
            settings.IsVoiceOnGraphicsCard = IsOnGraphicsCard;
        }

        /// <summary>The text form, for the server and for a phone's settings. If it's the phone's own model, the model's place has
        /// one that every version knows.</summary>
        public override string ToString() =>
            $"{(IsPhonesOwn ? OnPhone : OnPC)}\n{Narrator}\n{IsJoined}\n{(IsPhonesOwn ? VoiceModel.PocketTts : Model)}\n{IsOnGraphicsCard}";

        /// <summary>From <see cref="ToString"/>, or null if it's something else.</summary>
        public static VoiceSettings? Parse(string text)
        {
            if (text.Split('\n') is not [(OnPhone or OnPC) and string place, string narrator, string isJoined, string model, string isOnGraphicsCard] ||
                !bool.TryParse(isJoined, out bool joined) || !Enum.TryParse(model, out VoiceModel which) ||
                !bool.TryParse(isOnGraphicsCard, out bool onGraphicsCard))
            {
                return null;
            }

            return new VoiceSettings(narrator, joined, place == OnPhone ? VoiceModel.Android : which, onGraphicsCard);
        }
    }
}
