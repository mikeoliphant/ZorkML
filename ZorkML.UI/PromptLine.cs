using UILayout;

namespace ZorkML.UI
{
    /// <summary>
    /// Typing at the prompt at the end of a <see cref="ConsoleView"/>, as in a traditional console: the line, its cursor, the
    /// lines entered before, and "press a key". Whoever has it passes on typed text and keys, and shows <see cref="Text"/>.
    /// </summary>
    public class PromptLine(ConsoleView console)
    {
        public const string Prompt = "> ";

        private readonly CommandHistory history = new();

        private string input = "";
        private int cursor;

        /// <summary>Whether the game takes anything now.</summary>
        public required Func<bool> CanType { get; init; }

        /// <summary>Whether it wants a single key, and not a line.</summary>
        public required Func<bool> WantsKey { get; init; }

        /// <summary>Called with a line that was entered. It isn't empty.</summary>
        public required Action<string> SendLine { get; init; }

        /// <summary>Called with the key that the game wants: a character, or empty for Enter.</summary>
        public required Action<string> SendKey { get; init; }

        public bool IsEmpty => input.Length == 0;

        /// <summary>The prompt with what's being typed.</summary>
        public string Text => Prompt + input;

        /// <summary>Where the cursor is in <see cref="Text"/>.</summary>
        public int Cursor => Prompt.Length + cursor;

        /// <summary>Drops what was typed, as for another game.</summary>
        public void Clear()
        {
            input = "";
            cursor = 0;
        }

        /// <summary>Adds a line to those entered before, also if it was entered in another way.</summary>
        public void Remember(string line) => history.Add(line);

        /// <summary>Takes typed text. Control characters (backspace, enter and so on) come as keys, in <see cref="HandleKeys"/>.</summary>
        public void HandleText(char c)
        {
            if (char.IsControl(c))
            {
                return;
            }

            // first, whatever the game is doing: its last text can be long too
            if (console.IsPaused)
            {
                console.Continue();

                return;
            }

            if (!CanType())
            {
                return;
            }

            // a single key goes at once
            if (WantsKey())
            {
                console.MarkRead();

                SendKey(c.ToString());

                return;
            }

            if (!console.TextFont.HasGlyph(c))
            {
                return;
            }

            input = input.Insert(cursor, c.ToString());
            cursor++;

            console.MarkRead();
            console.ScrollToEnd();
        }

        /// <summary>A click on the text: it goes on with that, or is the key that the game waits for.</summary>
        /// <returns>Whether it did something.</returns>
        public bool Click()
        {
            if (console.IsPaused)
            {
                console.Continue();

                return true;
            }

            if (!CanType() || !WantsKey())
            {
                return false;
            }

            console.MarkRead();

            // as for speech: most games want Space
            SendKey(" ");

            return true;
        }

        /// <summary>
        /// Editing the line: the cursor keys, Home and End, Backspace and Delete, Up and Down for the lines entered before, and
        /// Enter. Home and End come first: on a Mac they're also Cmd with Left and Right.
        /// </summary>
        public void HandleKeys(InputManager inputManager)
        {
            bool isEnter = inputManager.WasPressed("TextEnter");

            if (console.IsPaused)
            {
                // others come as text
                if (isEnter)
                {
                    console.Continue();
                }

                return;
            }

            if (!CanType())
            {
                return;
            }

            if (WantsKey())
            {
                // Enter as the key (others come as text)
                if (isEnter)
                {
                    console.MarkRead();

                    SendKey("");
                }

                return;
            }

            if (isEnter)
            {
                Enter();
            }
            else if (inputManager.WasPressed("TextHome"))
            {
                cursor = 0;
            }
            else if (inputManager.WasPressed("TextEnd"))
            {
                cursor = input.Length;
            }
            else if (inputManager.WasPressed("TextLeft"))
            {
                cursor = Math.Max(0, cursor - 1);
            }
            else if (inputManager.WasPressed("TextRight"))
            {
                cursor = Math.Min(input.Length, cursor + 1);
            }
            else if (inputManager.WasPressed("TextDelete"))
            {
                if (cursor > 0)
                {
                    input = input.Remove(cursor - 1, 1);
                    cursor--;
                }
            }
            else if (inputManager.WasPressed("TextDeleteForward"))
            {
                if (cursor < input.Length)
                {
                    input = input.Remove(cursor, 1);
                }
            }
            else if (inputManager.WasPressed("NavUp"))
            {
                SetInput(history.Previous(input));
            }
            else if (inputManager.WasPressed("NavDown"))
            {
                SetInput(history.Next());
            }
        }

        private void SetInput(string? text)
        {
            if (text == null)
            {
                return;
            }

            input = text;
            cursor = text.Length;

            console.MarkRead();
            console.ScrollToEnd();
        }

        private void Enter()
        {
            string line = input.Trim();

            Clear();

            console.ScrollToEnd();

            if (line.Length == 0)
            {
                return;
            }

            Remember(line);

            SendLine(line);
        }
    }
}
