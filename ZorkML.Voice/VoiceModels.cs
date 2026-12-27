namespace ZorkML.Voice
{
    /// <summary>The models behind the voices.</summary>
    public static class VoiceModels
    {
        public static ModelKind KindOf(VoiceModel model) => model == VoiceModel.Kokoro ? ModelKind.Kokoro : ModelKind.PocketTts;
    }
}
