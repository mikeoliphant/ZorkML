using System.Text.RegularExpressions;

namespace ZorkML
{
    /// <summary>Names for files and folders, made from text that comes from somewhere else.</summary>
    public static partial class FileNames
    {
        private const int MaxLength = 80;

        /// <summary>A name with only what's allowed on every system, so that a games folder can be moved to another.</summary>
        public static string MakeSafe(string name)
        {
            string safeName = string.Concat(name.Select(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c) ? '_' : c)).Trim(' ');

            // Windows drops dots at the end
            safeName = Shorten(safeName).TrimEnd(' ', '.');

            if (safeName.Length == 0)
            {
                return "_";
            }

            return DeviceName().IsMatch(safeName) ? "_" + safeName : safeName;
        }

        /// <summary>The name, with a number if it's taken already.</summary>
        public static string MakeFree(string name, Func<string, bool> isTaken)
        {
            string freeName = name;

            for (int i = 2; isTaken(freeName); i++)
            {
                freeName = $"{name} ({i})";
            }

            return freeName;
        }

        private static string Shorten(string name)
        {
            if (name.Length <= MaxLength)
            {
                return name;
            }

            string extension = Path.GetExtension(name);

            // a dot somewhere in a long title doesn't start an extension
            return extension.Length > 10 ? name[..MaxLength] : name[..(MaxLength - extension.Length)] + extension;
        }

        // what Windows takes for a device, also with an extension
        [GeneratedRegex(@"^(con|prn|aux|nul|com\d|lpt\d)(\.|$)", RegexOptions.IgnoreCase)]
        private static partial Regex DeviceName();
    }
}
