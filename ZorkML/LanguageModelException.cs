namespace ZorkML
{
    /// <summary>The language model can't be used, for the reason in the message, which is for the player.</summary>
    public class LanguageModelException(string message, Exception? innerException = null) : Exception(message, innerException);
}
