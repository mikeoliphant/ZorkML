using System.Text.RegularExpressions;

namespace ZorkML
{
    public enum SpokenKind
    {
        /// <summary>A noise, or a single word that means nothing to the game.</summary>
        Rejected,

        /// <summary>A command for the game.</summary>
        Command,

        /// <summary>A command with something missing, which the game asks for: "open".</summary>
        Incomplete,

        /// <summary>
        /// Something the game doesn't understand. As with a typed line, the model may know which command was meant, and
        /// suggests it: nothing happens in the game before the player has said yes.
        /// </summary>
        Unclear,

        /// <summary>A question for the model.</summary>
        Question,

        /// <summary>Tell the whole story so far, which the model does.</summary>
        Summary,

        /// <summary>An answer to a question of the game's own, or a key.</summary>
        GameAnswer,

        /// <summary>A yes or no to something the player was offered.</summary>
        OfferAnswer,

        /// <summary>Say the last thing again.</summary>
        Repeat,

        /// <summary>"Stop", with nothing being said any more.</summary>
        Stop,
    }

    /// <summary>
    /// What to make of something that was heard. Noises come in here too.
    /// </summary>
    /// <param name="Text">The line, as it should be sent.</param>
    public record SpokenLine(SpokenKind Kind, string Text)
    {
        /// <summary>What was changed in it, or what's wrong with it, to show to a developer. Mostly empty.</summary>
        public string Note { get; init; } = "";

        // Whisper describes what isn't speech: "[BLANK_AUDIO]", "(wind blowing)", "*sigh*"
        private static readonly Regex Sounds = new(@"\[.*?\]|\(.*?\)|\*.*?\*");

        private static readonly string[] RepeatWords = ["repeat", "repeat that", "say that again", "what did you say"];
        private static readonly string[] StopWords = ["stop", "be quiet", "quiet"];
        /// <summary>The commands that show what's in the room and carried.</summary>
        public static IReadOnlyList<string> WhatIsHere { get; } = ["inventory", "look"];

        private static readonly string[] Yes = ["yes", "yeah", "yep", "sure", "yes please"];
        private static readonly string[] No = ["no", "nope", "no thanks", "no thank you"];

        /// <param name="heard">What the recognizer made of it.</param>
        /// <param name="isOfferOpen">Whether the player has just been offered something, and could say yes.</param>
        /// <param name="words">The game's words, for names that were heard wrong.</param>
        public static async Task<SpokenLine> FromAsync(string heard, bool isOfferOpen, IGame game, GameMap map, IShadowGame shadow,
            Shortcuts shortcuts, GameWords words)
        {
            string text = Sounds.Replace(heard, "").Trim().TrimStart('-', '–', '—', '.', ' ');
            bool hasQuestionMark = text.EndsWith('?');
            string line = WithoutRepeats(text.TrimEnd('.', '!', '?', ',', ' ').ToLowerInvariant());

            if (!line.Any(char.IsLetterOrDigit))
            {
                return new SpokenLine(SpokenKind.Rejected, "") { Note = "there's no word in it" };
            }

            if (RepeatWords.Contains(line))
            {
                return new SpokenLine(SpokenKind.Repeat, line);
            }

            if (StopWords.Contains(line))
            {
                return new SpokenLine(SpokenKind.Stop, line);
            }

            if (game.InputMode == ZInputMode.Key || !await shadow.IsAtCommandPromptAsync(game))
            {
                return new SpokenLine(SpokenKind.GameAnswer, line);
            }

            if (Yes.Contains(line) || No.Contains(line))
            {
                return isOfferOpen
                    ? new SpokenLine(SpokenKind.OfferAnswer, Yes.Contains(line) ? "yes" : "no")
                    : new SpokenLine(SpokenKind.Rejected, line) { Note = "nothing was asked" };
            }

            if (AssistantRequest.IsSummary(line))
            {
                return new SpokenLine(SpokenKind.Summary, line);
            }

            if (AssistantRequest.IsQuestion(line))
            {
                return new SpokenLine(SpokenKind.Question, line + "?");
            }

            // the game doesn't know the places on the map, and would complain. It may not know "exits" either.
            if (Walker.PlaceIn(line, map) != null || ExitList.IsRequest(line))
            {
                return new SpokenLine(SpokenKind.Command, line);
            }

            // any last command will do: it's only to know "again" for one of them
            if (shortcuts.Find(line, "look") != null)
            {
                return new SpokenLine(SpokenKind.Command, line);
            }

            ParserCheck? check = await shadow.CheckAsync(game, shortcuts.UseKnownWords(line));

            if (check is not { Understood: false })
            {
                return new SpokenLine(SpokenKind.Command, line);
            }

            // The recognizer puts commas where there's a pause. Games know some of them ("south, south"), but not "open the oven,
            // then take the bread".
            string withoutCommas = line.Replace(",", "");

            if (withoutCommas != line)
            {
                ParserCheck? plainCheck = await shadow.CheckAsync(game, shortcuts.UseKnownWords(withoutCommas));

                if (plainCheck is { Understood: true })
                {
                    return new SpokenLine(SpokenKind.Command, withoutCommas);
                }
            }

            // What's here is what the player most likely talks about. It may have been printed long ago, or before the game was
            // left and continued.
            foreach (string command in WhatIsHere)
            {
                words.Add(await shadow.AskAsync(game, command) ?? "");
            }

            const string NotUnderstood = "the game doesn't understand it";
            string note = NotUnderstood;

            if (words.Correct(line, out string changes) is string corrected)
            {
                ParserCheck? correctedCheck = await shadow.CheckAsync(game, shortcuts.UseKnownWords(corrected));

                if (correctedCheck is { Understood: true } || Walker.PlaceIn(corrected, map) != null)
                {
                    return new SpokenLine(SpokenKind.Command, corrected) { Note = changes };
                }

                note = $"{NotUnderstood}, nor \"{corrected}\"";
            }

            // "What do you want to open?"
            if (check.Complaint.Trim().EndsWith('?'))
            {
                return new SpokenLine(SpokenKind.Incomplete, line) { Note = note };
            }

            // Whisper goes by the voice: "take the lamp?" can still be a command, so this comes last
            if (hasQuestionMark)
            {
                return new SpokenLine(SpokenKind.Question, line + "?");
            }

            return new SpokenLine(line.Contains(' ') ? SpokenKind.Unclear : SpokenKind.Rejected, line) { Note = note };
        }

        /// <summary>The same thing twice is more likely a mistake of the recognizer's than two moves.</summary>
        private static string WithoutRepeats(string line)
        {
            string[] sentences = line.Split(". ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            return (sentences.Length > 1 && sentences.Distinct().Count() == 1) ? sentences[0] : line;
        }
    }
}
