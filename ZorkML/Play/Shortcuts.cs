using System.Text.RegularExpressions;

namespace ZorkML
{
    /// <summary>
    /// The commands that text adventure players type without thinking, such as "n", "x lamp" and "g", and those about the game
    /// itself, such as "save" and "score". They always mean the same, and go straight to the game, never to the model. Not
    /// every game knows them (Infocom's early ones have no "x"), so each is sent in a form that the game does know.
    /// </summary>
    /// <remarks>
    /// The list is Infocom's usual commands and those of Inform's library. Not "help" and "hint": where the game doesn't know
    /// them, the model is the one to ask.
    /// </remarks>
    public class Shortcuts
    {
        // each with other words for it. The player's own word is sent if the game knows it.
        private static readonly string[][] Directions =
        [
            ["n", "north"], ["s", "south"], ["e", "east"], ["w", "west"],
            ["ne", "northeast"], ["nw", "northwest"], ["se", "southeast"], ["sw", "southwest"],
            ["u", "up"], ["d", "down"], ["in"], ["out"], ["exit", "out"], ["leave", "out"],
        ];

        // aboard ship, in games that have them
        private static readonly string[] ShipDirections = ["port", "starboard", "sb", "fore", "forward", "aft"];

        // these are sent as the full word if the game knows it: it could take the short one for something else
        private static readonly string[][] Commands =
        [
            ["look", "l"], ["inventory", "inv", "i"], ["wait", "z"], ["diagnose"], ["time"],

            ["save"], ["restore", "load"], ["quicksave"], ["quickrestore"], ["quickload"], ["restart"], ["quit", "q"], ["undo"],
            ["score"], ["fullscore", "full", "score"], ["notify"],
            ["version"], ["verify", "$verify"], ["pronouns", "nouns"], ["objects"], ["places"],

            // how much of a room's description to print
            ["brief", "normal"], ["verbose", "long"], ["superbrief", "short"],

            ["script", "transcript"], ["unscript", "noscript"],
        ];

        // commands that can be followed by "on" or "off", and by "game"
        private static readonly string[] Switches = ["notify", "script", "transcript"];
        private static readonly string[] GameCommands = ["save", "restore", "load", "restart", "quit"];

        private static readonly string[][] Answers = [["yes", "y"], ["no"]];

        private static readonly string[] Examine = ["examine", "x", "ex"];
        private static readonly string[] Again = ["again", "g"];
        private static readonly string[] Oops = ["oops", "o"];

        // the verbs that "everything" is replaced after
        private static readonly string[] TakesAll = ["take", "get", "drop", "put"];

        // between two commands
        private static readonly Regex AndThen = new(@",?\s+and\s+then,?\s+", RegexOptions.IgnoreCase);

        private readonly IGameDictionary dictionary;

        /// <param name="Command">What to send to the game, or null if there's nothing to send.</param>
        /// <param name="Message">What to tell the player if there's nothing to send.</param>
        /// <param name="IsOther">The command isn't what the player typed in another form, but another command, which they
        /// should see.</param>
        /// <param name="IsAnswer">It's "yes" or "no", which may be meant for the model, if that was the last to speak.</param>
        /// <param name="HasThing">The rest of the line is about a thing, in the player's own words.</param>
        public record Result(string? Command, string Message = "", bool IsOther = false, bool IsAnswer = false, bool HasThing = false);

        public Shortcuts(IGameDictionary dictionary)
        {
            this.dictionary = dictionary;
        }

        /// <summary>What a line from the player stands for. Null if it isn't one of these commands.</summary>
        /// <param name="lastCommand">The last command sent to the game, for "again" and "oops".</param>
        public Result? Find(string input, string? lastCommand)
        {
            string[] parts = input.Trim().TrimEnd('.', '!').Split(' ', 2,
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            if (parts.Length == 0)
            {
                return null;
            }

            string word = parts[0].ToLowerInvariant();
            string rest = parts.Length > 1 ? parts[1] : "";

            // "examine" in full is left to the usual way, where the model can help when it fails
            if (word != Examine[0] && Examine.Contains(word))
            {
                return new Result($"{KnownForm(Examine, word)} {rest}".Trim(), HasThing: true);
            }

            // without a dictionary, only the game can tell which word was wrong
            if (Oops.Contains(word))
            {
                return !dictionary.IsKnown ? null : Correct(lastCommand, rest);
            }

            if (rest.Equals("game", StringComparison.OrdinalIgnoreCase) && GameCommands.Contains(word))
            {
                rest = "";
            }

            // "quick save", as it's likely to be heard, and the others: the game itself knows none of these
            if (GameSaves.GameCommandFor(input) != null)
            {
                return new Result(input.Trim());
            }

            if (word == "look" && rest.Equals("around", StringComparison.OrdinalIgnoreCase))
            {
                rest = "";
            }

            // "go northeast" is the same as "northeast", which not every game knows
            if (word == "go" && IsDirection(rest.ToLowerInvariant()))
            {
                word = rest.ToLowerInvariant();
                rest = "";
            }

            if (rest.ToLowerInvariant() is "on" or "off" && Switches.Contains(word))
            {
                return new Result($"{word} {rest}");
            }

            if (rest.Length > 0)
            {
                return null;
            }

            if (Again.Contains(word))
            {
                return lastCommand == null
                    ? new Result(null, "There's nothing to repeat yet.")
                    : new Result(lastCommand, IsOther: true);
            }

            if (Directions.FirstOrDefault(forms => forms.Contains(word)) is string[] direction)
            {
                return new Result(KnownForm([word, .. direction], word));
            }

            if (ShipDirections.Contains(word) && dictionary.Knows(word))
            {
                return new Result(word);
            }

            if (Commands.FirstOrDefault(forms => forms.Contains(word)) is string[] command)
            {
                return new Result(KnownForm(command, word));
            }

            if (Answers.FirstOrDefault(forms => forms.Contains(word)) is string[] answer)
            {
                return new Result(KnownForm(answer, word), IsAnswer: true);
            }

            return null;
        }

        /// <summary>
        /// Puts a line in words that the game knows, where there's another one for the same thing: "then" for "and then" between
        /// commands, and "all" for "everything". Any other line comes back as it is.
        /// </summary>
        public string UseKnownWords(string input) =>
            ReplaceEverything(dictionary.Knows("then") ? AndThen.Replace(input, " then ") : input);

        /// <summary>Puts "all" in place of "everything" right after a verb such as "take", for games that only know "all".</summary>
        private string ReplaceEverything(string input)
        {
            const string Everything = "everything";

            if (!input.Contains(Everything, StringComparison.OrdinalIgnoreCase) || dictionary.Knows(Everything) || !dictionary.Knows("all"))
            {
                return input;
            }

            string[] parts = input.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);

            // there can be several commands: "open the oven then take everything"
            for (int i = 1; i < parts.Length; i++)
            {
                string word = parts[i].TrimEnd('.', '!', ',');

                if (word.Equals(Everything, StringComparison.OrdinalIgnoreCase) && TakesAll.Contains(parts[i - 1].ToLowerInvariant()))
                {
                    // with whatever came after the word
                    parts[i] = "all" + parts[i][word.Length..];
                }
            }

            return string.Join(' ', parts);
        }

        private bool IsDirection(string word) =>
            Directions.Any(forms => forms.Contains(word)) || (ShipDirections.Contains(word) && dictionary.Knows(word));

        /// <summary>The first of some words for the same thing that the game knows, or else the one the player typed.</summary>
        private string KnownForm(string[] forms, string typed) => forms.FirstOrDefault(dictionary.Knows) ?? typed;

        /// <summary>The last command, with the word that the game didn't know replaced.</summary>
        private Result Correct(string? lastCommand, string replacement)
        {
            if (lastCommand == null)
            {
                return new Result(null, "There's nothing to correct yet.");
            }

            if (replacement.Length == 0)
            {
                return new Result(null, "Type the right word after \"oops\".");
            }

            string? unknown = lastCommand.Split([' ', '.', ',', '"', '!'], StringSplitOptions.RemoveEmptyEntries)
                                         .FirstOrDefault(word => !dictionary.Knows(word));

            if (unknown == null)
            {
                return new Result(null, $"The game knew every word in \"{lastCommand}\", so there's nothing to correct.");
            }

            string[] words = lastCommand.Split(' ');
            int wrong = Array.FindIndex(words, word => word.Trim('.', ',', '"', '!') == unknown);

            words[wrong] = words[wrong].Replace(unknown, replacement);

            return new Result(string.Join(' ', words), IsOther: true);
        }
    }
}
