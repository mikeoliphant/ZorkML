namespace ZorkML
{
    /// <summary>
    /// Reads a game's whole map from its story file, for testing the map without playing: it's one big spoiler. Only for
    /// Infocom's version 3 games, which keep a room's exits in its properties.
    /// </summary>
    /// <remarks>
    /// The dictionary says which property a direction word stands for, and a property's length says what kind of exit it
    /// is. Exits that a routine decides on are left out, as only the game knows where they go, so some areas aren't
    /// connected to the rest.
    /// </remarks>
    public class StoryMap
    {
        // the V3 object table: 31 default property values, then 9 bytes for each object
        private const int ObjectSize = 9;
        private const int ParentOffset = 4;
        private const int SiblingOffset = 5;
        private const int ChildOffset = 6;
        private const int PropertiesOffset = 7;

        private const int DirectionFlag = 0x10;

        private const int MaxOpeningKeys = 20;

        // the dictionary's words and what GameMap calls them. The games have these even where others are usual ("port")
        private static readonly Dictionary<string, string> DirectionWords = new()
        {
            ["north"] = "north", ["south"] = "south", ["east"] = "east", ["west"] = "west",
            ["ne"] = "northeast", ["nw"] = "northwest", ["se"] = "southeast", ["sw"] = "southwest",
            ["up"] = "up", ["down"] = "down", ["in"] = "in", ["out"] = "out",
        };

        private readonly ZGame game;
        private readonly int objectTable;
        private readonly Dictionary<int, string> directions;

        private StoryMap(ZGame game)
        {
            this.game = game;

            objectTable = game.ReadWord(0x0A) + 31 * 2;
            directions = ReadDirections();
        }

        /// <summary>
        /// Adds every room and exit to a map, as if the player had explored them all. The game must have started; it isn't
        /// changed. Returns false, and adds nothing, if the map can't be read from this game.
        /// </summary>
        /// <param name="storyPath">The story file the game is running.</param>
        public static async Task<bool> FillAsync(GameMap map, IGame game, string storyPath)
        {
            if (game is not ZGame { Version: 3 } infocom || infocom.Location is not ZLocation start)
            {
                return false;
            }

            StoryMap story = new(infocom);
            Dictionary<ushort, List<(string Direction, ushort To)>> exits = story.ReadRooms(start.Id);

            if (story.directions.Count == 0 || exits.Values.All(ways => ways.Count == 0))
            {
                return false;
            }

            Dictionary<ushort, string> looks = await LookAroundAsync(storyPath, exits.Keys);

            story.Explore(map, start.Id, exits, looks);

            return true;
        }

        /// <summary>What each room looks like, by which the map finds the ones that look alike.</summary>
        private static async Task<Dictionary<ushort, string>> LookAroundAsync(string storyPath, IEnumerable<ushort> rooms)
        {
            Dictionary<ushort, string> looks = [];

            // a game of its own, as the player's may still be in an opening that waits for keys
            await using ZGame game = new(storyPath);
            await using ZShadowGame shadow = new(storyPath);

            await game.StartAsync();

            for (int i = 0; i < MaxOpeningKeys && game.InputMode == ZInputMode.Key; i++)
            {
                await game.SendAsync(" ");
            }

            foreach (ushort room in rooms)
            {
                looks[room] = await shadow.LookInAsync(game, room) ?? "";
            }

            return looks;
        }

        /// <summary>
        /// Takes every exit once, always from the newest room with one left, as a player going ever further would.
        /// </summary>
        private void Explore(GameMap map, ushort start, Dictionary<ushort, List<(string Direction, ushort To)>> exits,
            Dictionary<ushort, string> looks)
        {
            HashSet<ushort> found = [];
            Stack<ushort> open = [];

            // the start first; a room not reached from those before it starts an area of its own
            foreach (ushort first in exits.Keys.OrderByDescending(room => room == start))
            {
                if (!found.Add(first))
                {
                    continue;
                }

                map.Record(null, "", LocationOf(first), looks[first]);
                open.Push(first);

                while (open.Count > 0)
                {
                    ushort room = open.Peek();
                    List<(string Direction, ushort To)> ways = exits[room];

                    if (ways.Count == 0)
                    {
                        open.Pop();

                        continue;
                    }

                    (string direction, ushort to) = ways[0];
                    ways.RemoveAt(0);

                    map.Record(LocationOf(room), direction, LocationOf(to), looks.GetValueOrDefault(to, ""));

                    if (exits.ContainsKey(to) && found.Add(to))
                    {
                        open.Push(to);
                    }
                }
            }
        }

        private ZLocation LocationOf(ushort room) => new(room, game.GetObjectName(room));

        private int AddressOf(ushort obj) => objectTable + (obj - 1) * ObjectSize;

        /// <summary>The exits of all rooms: the objects with the same parent as the one the player starts in.</summary>
        private Dictionary<ushort, List<(string Direction, ushort To)>> ReadRooms(ushort start)
        {
            Dictionary<ushort, List<(string Direction, ushort To)>> exits = [];
            ushort parent = game.ReadByte(AddressOf(start) + ParentOffset);

            if (parent == 0)
            {
                return exits;
            }

            ushort room = game.ReadByte(AddressOf(parent) + ChildOffset);

            while (room != 0 && !exits.ContainsKey(room))
            {
                exits[room] = ReadExits(room);
                room = game.ReadByte(AddressOf(room) + SiblingOffset);
            }

            return exits;
        }

        private List<(string Direction, ushort To)> ReadExits(ushort room)
        {
            List<(string Direction, ushort To)> exits = [];
            int address = game.ReadWord(AddressOf(room) + PropertiesOffset);

            // the name, and its length in words
            address += 1 + game.ReadByte(address) * 2;

            for (int size = game.ReadByte(address); size != 0; size = game.ReadByte(address))
            {
                int property = size & 31;
                int length = (size >> 5) + 1;

                // 1 byte: a room. 4 and 5: a room, if a flag is set or a door is open. 2 is only a message, and 3 a routine
                if (length is 1 or 4 or 5 && directions.TryGetValue(property, out string? direction))
                {
                    ushort to = game.ReadByte(address + 1);

                    if (to != 0 && to != room)
                    {
                        exits.Add((direction, to));
                    }
                }

                address += 1 + length;
            }

            return exits;
        }

        /// <summary>Which property has the exit in each direction, from the dictionary.</summary>
        private Dictionary<int, string> ReadDirections()
        {
            Dictionary<int, string> found = [];
            int address = game.ReadWord(0x08);

            // the word separators come first
            address += 1 + game.ReadByte(address);

            int entryLength = game.ReadByte(address);
            int count = game.ReadWord(address + 1);

            address += 3;

            for (int i = 0; i < count; i++, address += entryLength)
            {
                int flags = game.ReadByte(address + 4);

                if ((flags & DirectionFlag) == 0 || !DirectionWords.TryGetValue(ReadWord(address), out string? direction))
                {
                    continue;
                }

                // a word has two values, and the low bits say which the first one is: 3 for a direction
                int property = game.ReadByte(address + ((flags & 3) == 3 ? 5 : 6));

                found[property] = direction;
            }

            return found;
        }

        /// <summary>A dictionary word: six letters in two words, five bits each. Anything but letters is left out.</summary>
        private string ReadWord(int address)
        {
            string text = "";

            foreach (int packed in new[] { game.ReadWord(address), game.ReadWord(address + 2) })
            {
                foreach (int shift in new[] { 10, 5, 0 })
                {
                    int code = (packed >> shift) & 31;

                    if (code >= 6)
                    {
                        text += (char)('a' + code - 6);
                    }
                }
            }

            return text;
        }
    }
}
