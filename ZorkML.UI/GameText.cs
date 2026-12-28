using UILayout;

namespace ZorkML.UI
{
    /// <summary>
    /// Shows a game's text in a <see cref="ConsoleView"/>, the same on every screen: each kind of text in its color, and at the end
    /// the prompt, or what the game is doing instead.
    /// </summary>
    public class GameText
    {
        private const string ThinkingText = "Thinking...";
        private const string KeyText = "Press a key";
        private const string HearingText = "...";

        private readonly ConsoleView console;
        private readonly UIFont italicFont;

        // what the console's tail shows, so it's set only when that changes; null if it has to be set
        private string? shownTail;

        /// <param name="console">Has the font for the game's text already.</param>
        public GameText(ConsoleView console, GameColors colors)
        {
            this.console = console;

            italicFont = Layout.Current.GetFont("GameFontItalic");

            Colors = colors;

            ApplyColors();
        }

        public GameColors Colors { get; private set; }

        /// <summary>Changes to other colors, also for the text that's there. The end has to be shown again.</summary>
        public void SetColors(GameColors colors)
        {
            GameColors before = Colors;

            Colors = colors;

            console.ReplaceColors(new Dictionary<UIColor, UIColor>
            {
                [before.Game] = colors.Game,
                [before.Heading] = colors.Heading,
                [before.Player] = colors.Player,
                [before.Reply] = colors.Reply,
                [before.Info] = colors.Info,
                [before.Error] = colors.Error,
            });

            ApplyColors();

            shownTail = null;
        }

        private void ApplyColors()
        {
            console.PauseColor = Colors.Player;
            console.CursorColor = Colors.Player;
        }

        /// <summary>
        /// Adds text in its kind's color, with the game's bold text (such as room headings) in the heading color, and its italic text
        /// in the italic font.
        /// </summary>
        public void Add(OutputKind kind, ZText text)
        {
            if (kind == OutputKind.Player)
            {
                AddPlayerLine(text.Text);

                return;
            }

            UIColor color = ColorFor(kind);

            if (text.Runs.Count == 0)
            {
                console.AddText(text.Text, color);

                return;
            }

            // bold is shown by color alone; bold and italic, as italic in that color
            console.AddText(text.Runs.Select(run => new ConsoleSegment(text.Text.Substring(run.Start, run.Length),
                run.Style.HasFlag(ZTextStyle.Bold) ? Colors.Heading : color,
                run.Style.HasFlag(ZTextStyle.Italic) ? italicFont : null)));
        }

        /// <summary>Adds what a game has printed since the last time. When it goes on from an earlier time, the text from then is there first.</summary>
        /// <param name="prompt">Remembers the player's lines, also what was said and what's from earlier. Null if there's none.</param>
        /// <param name="added">Called for each piece that's new.</param>
        public void TakeOutput(GameRunner runner, PromptLine? prompt, Action<OutputEntry>? added = null)
        {
            if (runner.TryTakeEarlier(out IReadOnlyList<OutputEntry>? earlier))
            {
                foreach (OutputEntry entry in earlier)
                {
                    AddOutput(entry, prompt);
                }

                // the player has seen all of it
                console.MarkRead();
                console.ScrollToEnd();
            }

            while (runner.TryTakeOutput(out OutputEntry entry))
            {
                AddOutput(entry, prompt);

                added?.Invoke(entry);
            }
        }

        private void AddOutput(OutputEntry entry, PromptLine? prompt)
        {
            Add(entry.Kind, entry.Text);

            if (entry.Kind == OutputKind.Player)
            {
                prompt?.Remember(entry.Text.Text);
            }
        }

        /// <summary>Adds a note from the app.</summary>
        public void AddNote(string note) => console.AddText(note, Colors.Info);

        /// <summary>Adds a line of the player's as it looks at the prompt, and goes to it.</summary>
        public void AddPlayerLine(string line)
        {
            console.ScrollToEnd();

            console.AddText("", Colors.Game);

            // what came before has been read: a long answer pauses with the line at the top
            console.MarkRead();
            console.AddText(PromptLine.Prompt + line, Colors.Player);
        }

        /// <summary>Ends the text with the prompt, and what's being typed there.</summary>
        public void ShowPrompt(PromptLine prompt) => ShowTail(prompt.Text, Colors.Player, prompt.Cursor);

        /// <summary>
        /// Ends the text with a prompt that nothing is typed at, for when the player can talk, or with as much room without one, so
        /// that the text stays where it is.
        /// </summary>
        public void ShowPrompt(bool isShown) => ShowTail(isShown ? PromptLine.Prompt : " ", Colors.Player);

        /// <summary>Says at the prompt that the player is being heard.</summary>
        public void ShowHearing() => ShowTail(PromptLine.Prompt + HearingText, Colors.Info);

        public void ShowThinking() => ShowTail(ThinkingText, Colors.Info);

        /// <summary>Says that the game waits for a key.</summary>
        public void ShowKeyWanted() => ShowTail(KeyText, Colors.Info);

        /// <summary>Ends with the text itself, as when the game is over.</summary>
        public void ShowNoPrompt() => ShowTail(null, Colors.Info);

        /// <summary>Ends the text with something else, after a blank line.</summary>
        /// <param name="cursor">Where the cursor is in it; -1 for none.</param>
        private void ShowTail(string? text, UIColor color, int cursor = -1)
        {
            string shown = $"{text}|{cursor}";

            if (shown == shownTail)
            {
                return;
            }

            shownTail = shown;

            console.SetTail(text == null ? null : [new ConsoleSegment("\n" + text, color)], cursor < 0 ? -1 : cursor + 1);
        }

        private UIColor ColorFor(OutputKind kind) => kind switch
        {
            OutputKind.Game => Colors.Game,
            OutputKind.Reply => Colors.Reply,
            OutputKind.Error => Colors.Error,
            _ => Colors.Info,
        };
    }
}
