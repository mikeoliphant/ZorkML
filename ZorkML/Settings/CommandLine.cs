namespace ZorkML
{
    /// <summary>What a program was started with: a game, options with a value (<c>--model x</c>), and flags without one.</summary>
    /// <param name="flags">The options that have no value: without them, what follows one would be taken for its value.</param>
    public class CommandLine(string[] args, params string[] flags)
    {
        /// <summary>The first argument that isn't an option or an option's value, or null.</summary>
        public string? Game => args.Where((arg, i) => !IsOption(arg) && (i == 0 || !TakesValue(args[i - 1]))).FirstOrDefault();

        public bool Has(string flag) => args.Contains(flag);

        /// <summary>An option's value, or null without it.</summary>
        public string? ValueOf(string option)
        {
            int at = Array.IndexOf(args, option);

            return (at >= 0 && at + 1 < args.Length) ? args[at + 1] : null;
        }

        private bool TakesValue(string arg) => IsOption(arg) && !flags.Contains(arg);

        private static bool IsOption(string arg) => arg.StartsWith("--");
    }
}
