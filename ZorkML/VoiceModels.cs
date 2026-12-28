namespace ZorkML
{
    /// <summary>The models behind the voices.</summary>
    public static class VoiceModels
    {
        /// <summary>The speech models, as the player sees them.</summary>
        public static IReadOnlyList<(string Name, VoiceModel Model)> All { get; } =
            [("Pocket TTS", VoiceModel.PocketTts), ("Kokoro", VoiceModel.Kokoro)];

        public static ModelKind KindOf(VoiceModel model) => model == VoiceModel.Kokoro ? ModelKind.Kokoro : ModelKind.PocketTts;
    }
}
