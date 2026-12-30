using System.Buffers.Binary;
using System.Collections.Concurrent;
using GLR;

namespace ZorkML
{
    /// <summary>
    /// The objects of a Glulx game that was made with Inform, as nearly all are: its rooms, things and people. They form a tree, in which
    /// the parent of an object is where it is.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Glulx knows nothing of these, and the file doesn't say where they are, so they're found by their form, which the Glulx Inform
    /// Technical Reference describes: the byte 0x70, the attributes, and then six words: the next object, the name, the properties,
    /// the parent, the sibling and the child. Inform puts one right after the other.
    /// </para>
    /// <para>There are only numbers and addresses here, so it can be used for any machine of the game, on any thread.</para>
    /// </remarks>
    internal class InformObjects
    {
        private const byte ObjectType = 0x70;

        // 7 bytes unless the author asked for more, always with the type a multiple of 4
        private const int MinAttributeBytes = 7;
        private const int MaxAttributeBytes = 63;

        // the words after the attributes
        private const int WordCount = 6;
        private const int NameWord = 1;
        private const int PropertiesWord = 2;
        private const int ParentWord = 3;

        // the four classes that every game has, and at least a room and a player
        private const int MinCount = 6;

        private readonly uint start;
        private readonly uint size;

        // by the address, as they're the same in all machines. Only those in ROM.
        private readonly ConcurrentDictionary<uint, string> names = new();

        private InformObjects(uint start, uint size, int count)
        {
            this.start = start;
            this.size = size;
            Count = count;
        }

        /// <summary>How many there are. They're numbered from 1.</summary>
        public int Count { get; }

        /// <summary>Finds the objects of a game. Null if it doesn't seem to be made with Inform.</summary>
        /// <param name="ram">The game's RAM, as it is in the file.</param>
        /// <param name="ramStart">Its address.</param>
        public static InformObjects? Find(ReadOnlySpan<byte> ram, uint ramStart)
        {
            InformObjects? best = null;

            for (int attributeBytes = MinAttributeBytes; attributeBytes <= MaxAttributeBytes; attributeBytes += 4)
            {
                InformObjects? found = Find(ram, ramStart, attributeBytes);

                if (found != null && found.Count > (best?.Count ?? 0))
                {
                    best = found;
                }
            }

            return best;
        }

        /// <summary>The number of the object that an object is in. Zero for none.</summary>
        public int GetParent(GlulxMachine machine, int number)
        {
            uint parent = machine.ReadWord(AddressOf(number) + size - 4 * (WordCount - ParentWord));

            return FindNumber(parent);
        }

        /// <summary>
        /// An object's name in the source code or for the player: that depends on the game. Empty if there's none that can be read.
        /// </summary>
        public string GetName(GlulxMachine machine, int number)
        {
            uint address = machine.ReadWord(AddressOf(number) + size - 4 * (WordCount - NameWord));

            if (address >= machine.Game.RamStart)
            {
                return machine.ReadString(address) ?? "";
            }

            return names.GetOrAdd(address, _ => machine.ReadString(address) ?? "");
        }

        /// <summary>The address of an object's list of properties.</summary>
        public uint GetProperties(GlulxMachine machine, int number) =>
            machine.ReadWord(AddressOf(number) + size - 4 * (WordCount - PropertiesWord));

        private uint AddressOf(int number)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(number, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(number, Count);

            return start + (uint)(number - 1) * size;
        }

        private int FindNumber(uint address)
        {
            uint offset = address - start;

            return address >= start && offset % size == 0 && offset / size < Count ? (int)(offset / size) + 1 : 0;
        }

        /// <summary>The longest row of objects with this many bytes of attributes.</summary>
        private static InformObjects? Find(ReadOnlySpan<byte> ram, uint ramStart, int attributeBytes)
        {
            int size = 1 + attributeBytes + 4 * WordCount;

            int bestStart = -1;
            int bestCount = MinCount - 1;

            int at = 0;

            while (at + size <= ram.Length)
            {
                int skipped = ram[at..].IndexOf(ObjectType);

                if (skipped < 0)
                {
                    break;
                }

                at += skipped;

                int count = CountFrom(ram, ramStart, at, size);

                if (count > bestCount)
                {
                    bestStart = at;
                    bestCount = count;
                }

                at += count > 0 ? count * size : 1;
            }

            return bestStart < 0 ? null : new InformObjects(ramStart + (uint)bestStart, (uint)size, bestCount);
        }

        /// <summary>How many objects there are from a place in RAM up to the last one, or zero if they don't end as they should.</summary>
        private static int CountFrom(ReadOnlySpan<byte> ram, uint ramStart, int at, int size)
        {
            for (int count = 1; at + size <= ram.Length && ram[at] == ObjectType; count++)
            {
                uint next = BinaryPrimitives.ReadUInt32BigEndian(ram[(at + size - 4 * WordCount)..]);

                if (next == 0)
                {
                    return count;
                }

                at += size;

                if (next != ramStart + (uint)at)
                {
                    return 0;
                }
            }

            return 0;
        }
    }
}
