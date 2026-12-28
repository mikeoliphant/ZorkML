using UILayout;
using ZorkML.UILayout;
using ZorkML.Voice;

namespace ZorkML.Android
{
    /// <summary>How the PC's texts look in a console.</summary>
    public static class StoryText
    {
        /// <summary>Whether the theme has light colors.</summary>
        public static bool IsLight { get; set; }

        /// <summary>For the end of the text: a prompt, or as much room without one, so that the text stays where it is.</summary>
        public static ConsoleSegment Prompt(bool isShown)
        {
            GameColors colors = GameColors.For(ThemeColors.Of(Layout.Current.Theme), IsLight);

            return new ConsoleSegment(isShown ? "\n> " : "\n ", colors.Player);
        }

        public static void Add(ConsoleView console, VoiceText kind, ZText text)
        {
            GameColors colors = GameColors.For(ThemeColors.Of(Layout.Current.Theme), IsLight);

            if (kind == VoiceText.Player)
            {
                console.AddText($"\n> {text}", colors.Player);

                return;
            }

            UIColor color = kind switch
            {
                VoiceText.Game => colors.Game,
                VoiceText.Reply => colors.Reply,
                _ => colors.Info,
            };

            // bold is shown by color alone, as on the PC
            console.AddText(text.Runs.Select(run => new ConsoleSegment(text.Text.Substring(run.Start, run.Length),
                run.Style.HasFlag(ZTextStyle.Bold) ? colors.Heading : color)));
        }
    }
}
