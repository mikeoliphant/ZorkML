namespace ZorkML
{
    // The things that the player left somewhere. It's a record of what they saw, and not of where things are: what happens to one while
    // the player is elsewhere is for them to find out.
    public partial class GameMap
    {
        // shorter words, such as "of", say nothing about which thing it is
        private const int MinThingWord = 3;

        // by the object number, in the order they were left
        private readonly Dictionary<ushort, SavedThing> things = [];

        // the room the player is in, if the game has described it since they came: they can see what's there. Null in the dark.
        private ushort? seenRoom;

        /// <summary>
        /// Notes which things the player no longer carries but left in the room, and corrects what was noted before, as far as they can
        /// see it.
        /// </summary>
        /// <param name="inventory">What the game last listed as carried. Null to note no new things.</param>
        private void RecordThings(IGame game, ZLocation? before, string command, string gameReply, string? inventory)
        {
            if (game.Location is not ZLocation here)
            {
                return;
            }

            lock (sync)
            {
                string[] lines = gameReply.Split('\n');
                string said = PlainWords($"{command}\n{gameReply}");

                if (lines.Any(line => IsHeadingOf(here.Name, line)))
                {
                    seenRoom = here.Id;
                }
                else if (seenRoom != here.Id)
                {
                    seenRoom = null;
                }

                CorrectThings(game, here, said);

                // the game may have put everything elsewhere, and the player doesn't know where
                if (inventory != null && !lines.Any(IsDeath))
                {
                    NoteThingsLeft(game, here, before, said, PlainWords(inventory));
                }
            }
        }

        private void ForgetThings()
        {
            lock (sync)
            {
                things.Clear();

                seenRoom = null;
            }
        }

        private void CorrectThings(IGame game, ZLocation here, string said)
        {
            foreach ((ushort id, SavedThing thing) in things.ToList())
            {
                ThingPlace place = game.FindThing(id);

                if (place.IsCarried)
                {
                    things.Remove(id);

                    continue;
                }

                if (seenRoom != here.Id)
                {
                    continue;
                }

                // someone else who has it now may not show it
                bool isSeen = place.IsIn(here.Id) && (place.Holder == here.Id || place.Holder == thing.Holder ||
                    (IsMentioned(thing.Name, said) && IsMentioned(place.HolderName, said)));

                if (isSeen)
                {
                    things[id] = thing with { Room = here.Id, Holder = place.Holder, HolderName = HolderNameOf(place, here.Id) };
                }
                else if (thing.Room == here.Id)
                {
                    things.Remove(id);
                }
            }
        }

        private void NoteThingsLeft(IGame game, ZLocation here, ZLocation? before, string said, string carried)
        {
            foreach (ushort id in game.ThingsLetGo)
            {
                ThingPlace place = game.FindThing(id);

                // games also move objects that the player never sees
                if (place.IsCarried || !IsListed(place.Name, carried))
                {
                    continue;
                }

                bool isMentioned = IsMentioned(place.Name, said);
                ushort room;

                if (place.IsIn(here.Id))
                {
                    room = here.Id;
                }
                else if (before != null && place.IsIn(before.Id) && names.ContainsKey(before.Id) && isMentioned)
                {
                    // the player went on in the same turn, as with "drop lamp. north"
                    room = before.Id;
                }
                else
                {
                    continue;
                }

                // in or on something, or with someone: only if the player can know that
                bool isHolderKnown = place.Holder == room || IsMentioned(place.HolderName, said) || IsListed(place.HolderName, carried) ||
                    (isMentioned && knownLines.GetValueOrDefault(room, []).Any(line => IsMentioned(place.HolderName, PlainWords(line))));

                if (isHolderKnown)
                {
                    things[id] = new SavedThing(id, place.Name, room, place.Holder, HolderNameOf(place, room));
                }
            }
        }

        /// <summary>
        /// The things that the player left somewhere, for the model: a line for each room. Empty if there are none.
        /// </summary>
        public string DescribeThings(ZLocation? current)
        {
            lock (sync)
            {
                IEnumerable<string> lines = things.Values.GroupBy(thing => DrawnAs(thing.Room)).Select(room =>
                {
                    // among rooms that look alike, the player doesn't know if they're back in the same one
                    bool isHere = current != null && room.Key == current.Id && !lookalikes.Contains(room.Key);
                    string where = names.GetValueOrDefault(room.Key, "") + (isHere ? " (where the player is now)" : "");

                    return $"- {where}: {string.Join(", ", room.Select(Label))}";
                });

                return string.Join('\n', lines);
            }
        }

        /// <summary>A thing's name, with what it's in or on, or who has it.</summary>
        private static string Label(SavedThing thing) =>
            thing.HolderName.Length == 0 ? thing.Name : $"{thing.Name} ({thing.HolderName})";

        /// <summary>
        /// The things left in a drawn room, for the player. For rooms that look alike, those in all of them. Null if there are none.
        /// </summary>
        private List<string>? ThingsIn(ushort drawnRoom)
        {
            List<string> found = [.. things.Values.Where(thing => DrawnAs(thing.Room) == drawnRoom).Select(Label)];

            return found.Count == 0 ? null : found;
        }

        private static string HolderNameOf(ThingPlace place, ushort room) => place.Holder == room ? "" : place.HolderName;

        /// <summary>Whether a line is a room's heading, also with something after the name, as in "Reservoir, in the magic boat".</summary>
        private static bool IsHeadingOf(string name, string line)
        {
            string heading = line.Trim();

            return name.Length > 0 && heading.StartsWith(name, StringComparison.Ordinal) &&
                   (heading.Length == name.Length || heading[name.Length] == ',' || heading[name.Length..].StartsWith(" ("));
        }

        /// <summary>Whether a text (<see cref="PlainWords"/>) has a thing's whole name.</summary>
        private static bool IsListed(string name, string words)
        {
            string plain = PlainWords(name);

            return !string.IsNullOrWhiteSpace(plain) && words.Contains(plain);
        }

        /// <summary>Whether a text (<see cref="PlainWords"/>) has any word of a thing's name, as in a command.</summary>
        private static bool IsMentioned(string name, string words) =>
            PlainWords(name).Split(' ').Any(word => word.Length >= MinThingWord && words.Contains($" {word} "));

        /// <summary>A text as words in lower case with a single space around each, to look for words in.</summary>
        private static string PlainWords(string text)
        {
            string letters = string.Concat(text.ToLowerInvariant().Where(c => c is not ('\'' or '’'))
                                                                  .Select(c => char.IsLetterOrDigit(c) ? c : ' '));

            return $" {string.Join(' ', letters.Split(' ', StringSplitOptions.RemoveEmptyEntries))} ";
        }
    }
}
