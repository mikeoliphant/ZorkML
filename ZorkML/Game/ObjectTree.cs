namespace ZorkML
{
    /// <summary>
    /// The objects of a running game: rooms, things and people, each in the one that is its parent. They're numbered from 1, and 0
    /// is none.
    /// </summary>
    internal interface IObjectTree
    {
        int Count { get; }

        ushort Parent(ushort obj);

        /// <summary>An object's short name, which isn't always meant for the player. Empty if it has none.</summary>
        string NameOf(ushort obj);

        /// <summary>
        /// The name that a game made with Inform 7 has for an object without a short name. Empty if there's no telling.
        /// </summary>
        string InformNameOf(ushort obj);
    }

    /// <summary>The object table of a Z-machine game.</summary>
    internal class ZObjectTree : IObjectTree
    {
        private readonly ZGame game;
        private readonly int entriesAddress;
        private readonly int entrySize;
        private readonly ZInformNames informNames;

        public ZObjectTree(ZGame game)
        {
            this.game = game;

            // the object table starts with default property values (31 words in V1-3, 63 later), then the entries
            int table = game.ReadWord(0x0A);
            bool small = game.Version <= 3;

            entriesAddress = table + (small ? 31 : 63) * 2;
            entrySize = small ? 9 : 14;

            Count = CountObjects();

            informNames = new ZInformNames(game, entriesAddress, entrySize, Count);
        }

        public int Count { get; }

        public ushort Parent(ushort obj)
        {
            if (obj == 0 || obj > Count)
            {
                return 0;
            }

            int entry = entriesAddress + (obj - 1) * entrySize;

            return game.Version <= 3 ? game.ReadByte(entry + 4) : game.ReadWord(entry + 6);
        }

        public string NameOf(ushort obj) => game.GetObjectName(obj);

        public string InformNameOf(ushort obj) => informNames.NameOf(obj);

        /// <summary>
        /// The number of objects: the table has no count, but entries end where the first property table starts.
        /// </summary>
        private int CountObjects()
        {
            int firstProperties = int.MaxValue;
            int count = 0;

            while (entriesAddress + count * entrySize < firstProperties && count < 65535)
            {
                int entry = entriesAddress + count * entrySize;

                firstProperties = Math.Min(firstProperties, game.ReadWord(entry + entrySize - 2));
                count++;
            }

            return count;
        }
    }

    /// <summary>The objects of a Glulx game, as Inform makes them. Without any, if it was made with something else.</summary>
    internal class GlrObjectTree(GLR.GlulxMachine machine, InformObjects? objects) : IObjectTree
    {
        private GlrInformNames? informNames;

        public int Count { get; } = Math.Min(objects?.Count ?? 0, ushort.MaxValue - 1);

        public ushort Parent(ushort obj)
        {
            if (obj == 0 || obj > Count)
            {
                return 0;
            }

            int parent = objects!.GetParent(machine, obj);

            return parent > Count ? (ushort)0 : (ushort)parent;
        }

        public string NameOf(ushort obj) => obj == 0 || obj > Count ? "" : objects!.GetName(machine, obj);

        public string InformNameOf(ushort obj)
        {
            if (objects == null)
            {
                return "";
            }

            informNames ??= new GlrInformNames(machine, objects, Count);

            return informNames.NameOf(obj);
        }
    }
}
