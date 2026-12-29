namespace ZorkML.LanguageModel
{
    /// <summary>Why a language model can't be used, where the user can do something about it.</summary>
    public enum LanguageModelProblem
    {
        /// <summary>It can't be loaded, or it failed: the message says more.</summary>
        Failed,

        /// <summary>There's no model.</summary>
        NoModel,

        /// <summary>The program that runs the model isn't there.</summary>
        NoServer,
    }

    /// <summary>The language model can't be used, for the reason in the message, which can be shown to the user.</summary>
    public class LanguageModelException(string message, Exception? innerException = null,
        LanguageModelProblem problem = LanguageModelProblem.Failed) : Exception(message, innerException)
    {
        /// <summary>For an app that wants to say in its own words what to do about it.</summary>
        public LanguageModelProblem Problem => problem;
    }
}
