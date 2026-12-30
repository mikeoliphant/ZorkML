namespace ZorkML
{
    /// <summary>
    /// What the objects of a game made with Inform 7 are called. Their usual name is empty, and the one for the player is a text in a
    /// property.
    /// </summary>
    /// <remarks>
    /// The number of the property differs from game to game. It's the one that has the names of the directions, which are objects in all of these
    /// games. In newer ones, the property has the address of two words, of which the second is the text. The game can change a name
    /// while it's running, so they're read each time. One that the game makes up when it prints it can't be read.
    /// </remarks>
    internal abstract class InformNames
    {
        private const int MaxLength = 80;

        // the directions are objects too
        private static readonly string[] KnownNames = ["north", "northeast", "south", "southwest", "east", "west", "up", "down"];

        // looked for when a name is first asked for: most games don't need it
        private bool hasLooked;
        private int property;
        private bool isInBlock;

        /// <summary>How many objects there are, numbered from 1.</summary>
        protected abstract int Count { get; }

        /// <summary>An object's properties: the number of each, and what's in its first word.</summary>
        protected abstract IEnumerable<(int Property, uint Value)> PropertiesOf(ushort obj);

        /// <summary>The text that a property's value stands for. Null if it isn't one.</summary>
        /// <param name="isInBlock">Whether the value is the address of two words, of which the second is the text.</param>
        protected abstract string? ReadText(uint value, bool isInBlock);

        /// <summary>What the game calls an object. Empty if there's no telling.</summary>
        public string NameOf(ushort obj)
        {
            if (!hasLooked)
            {
                hasLooked = true;

                FindProperty();
            }

            if (property == 0 || obj == 0 || obj > Count)
            {
                return "";
            }

            uint value = PropertiesOf(obj).FirstOrDefault(found => found.Property == property).Value;
            string name = value == 0 ? "" : ReadText(value, isInBlock)?.Trim() ?? "";

            return name.Length <= MaxLength && !name.Any(char.IsControl) ? name : "";
        }

        private void FindProperty()
        {
            Dictionary<(int, bool), HashSet<string>> found = [];

            for (int obj = 1; obj <= Count; obj++)
            {
                foreach ((int number, uint value) in PropertiesOf((ushort)obj))
                {
                    foreach (bool inBlock in new[] { false, true })
                    {
                        if (value == 0 || ReadText(value, inBlock) is not string text || !KnownNames.Contains(text))
                        {
                            continue;
                        }

                        if (!found.TryGetValue((number, inBlock), out HashSet<string>? names))
                        {
                            names = [];
                            found[(number, inBlock)] = names;
                        }

                        names.Add(text);

                        if (names.Count == KnownNames.Length)
                        {
                            property = number;
                            isInBlock = inBlock;

                            return;
                        }
                    }
                }
            }
        }
    }

    /// <summary>The names in a Z-machine game.</summary>
    internal class ZInformNames(ZGame game, int entriesAddress, int entrySize, int count) : InformNames
    {
        // versions 6 and 7 have their texts elsewhere, and Inform 7 doesn't make them
        private readonly int textScale = game.Version switch { 5 => 4, 8 => 8, _ => 0 };

        protected override int Count => textScale == 0 ? 0 : count;

        protected override IEnumerable<(int Property, uint Value)> PropertiesOf(ushort obj)
        {
            int at = game.ReadWord(entriesAddress + (obj - 1) * entrySize + entrySize - 2);

            // the usual name comes first
            at += 1 + 2 * game.ReadByte(at);

            // a size byte with its highest bit set has another one after it, for the length
            for (byte size = game.ReadByte(at); size != 0; size = game.ReadByte(at))
            {
                int length = (size & 0x40) != 0 ? 2 : 1;

                at++;

                if ((size & 0x80) != 0)
                {
                    length = game.ReadByte(at) & 0x3F;
                    length = length == 0 ? 64 : length;

                    at++;
                }

                if (length >= 2)
                {
                    yield return (size & 0x3F, game.ReadWord(at));
                }

                at += length;
            }
        }

        protected override string? ReadText(uint value, bool isInBlock)
        {
            if (isInBlock && value + 4 > game.MemorySize)
            {
                return null;
            }

            int packed = isInBlock ? game.ReadWord((int)value + 2) : (int)value;

            return game.ReadText(packed * textScale);
        }
    }

    /// <summary>The names in a Glulx game.</summary>
    internal class GlrInformNames(GLR.GlulxMachine machine, InformObjects objects, int count) : InformNames
    {
        // more than this isn't a list of properties
        private const uint MaxProperties = 1000;

        private const uint PropertySize = 10;

        protected override int Count => count;

        protected override IEnumerable<(int Property, uint Value)> PropertiesOf(ushort obj)
        {
            uint table = objects.GetProperties(machine, obj);

            if (!CanRead(table, 4))
            {
                yield break;
            }

            uint properties = machine.ReadWord(table);

            if (properties > MaxProperties || !CanRead(table, 4 + properties * PropertySize))
            {
                yield break;
            }

            // each has its number and length, two bytes each, then the address of what's in it, and its flags
            for (uint i = 0; i < properties; i++)
            {
                uint entry = table + 4 + i * PropertySize;
                uint address = machine.ReadWord(entry + 4);

                if (CanRead(address, 4))
                {
                    yield return ((int)(machine.ReadWord(entry) >> 16), machine.ReadWord(address));
                }
            }
        }

        protected override string? ReadText(uint value, bool isInBlock)
        {
            if (!isInBlock)
            {
                return CanRead(value, 1) ? machine.ReadString(value) : null;
            }

            if (!CanRead(value, 8))
            {
                return null;
            }

            uint text = machine.ReadWord(value + 4);

            return CanRead(text, 1) ? machine.ReadString(text) : null;
        }

        private bool CanRead(uint address, uint size) => address > 0 && (ulong)address + size <= machine.MemorySize;
    }
}
