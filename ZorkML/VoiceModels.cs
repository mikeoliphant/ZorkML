namespace ZorkML
{
    /// <summary>The models behind the voices, as the player sees them. Each system has its own.</summary>
    public static class VoiceModels
    {
        public static IReadOnlyList<(string Name, VoiceModel Model)> OnPC { get; } =
            [("Pocket TTS", VoiceModel.PocketTts), ("Kokoro", VoiceModel.Kokoro)];

        public static IReadOnlyList<(string Name, VoiceModel Model)> OnAndroid { get; } = [("Android", VoiceModel.Android)];

        /// <summary>The files that a model of the PC's needs.</summary>
        public static ModelKind KindOf(VoiceModel model) => model switch
        {
            VoiceModel.PocketTts => ModelKind.PocketTts,
            VoiceModel.Kokoro => ModelKind.Kokoro,
            _ => throw new ArgumentOutOfRangeException(nameof(model), model, "This model has no files."),
        };
    }
}
