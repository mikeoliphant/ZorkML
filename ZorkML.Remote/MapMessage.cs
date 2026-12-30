using System.Text;

namespace ZorkML.Remote
{
    /// <summary>What's in a <see cref="VoiceMessage.Map"/>: a <see cref="MapSnapshot"/>.</summary>
    public static class MapMessage
    {
        public static byte[] Write(MapSnapshot map)
        {
            using MemoryStream content = new();
            using BinaryWriter writer = new(content, Encoding.UTF8);

            writer.Write(map.Current.HasValue);
            writer.Write(map.Current ?? 0);

            writer.Write(map.Rooms.Count);

            foreach (MapRoom room in map.Rooms)
            {
                writer.Write(room.Id);
                writer.Write(room.Name);
                writer.Write(room.X);
                writer.Write(room.Y);
                writer.Write(room.IsPinned);
                writer.Write(room.HasLookalikes);
            }

            writer.Write(map.Paths.Count);

            foreach (MapPath path in map.Paths)
            {
                writer.Write(path.From);
                WriteSide(writer, path.FromSide);
                writer.Write(path.To);
                WriteSide(writer, path.ToSide);
            }

            writer.Write(map.Exits.Count);

            foreach (MapExit exit in map.Exits)
            {
                writer.Write(exit.Room);
                WriteSide(writer, exit.Side);
                writer.Write(exit.IsUp);
            }

            List<MapRoom> roomsWithThings = [.. map.Rooms.Where(room => room.Things != null)];

            writer.Write(roomsWithThings.Count);

            foreach (MapRoom room in roomsWithThings)
            {
                writer.Write(room.Id);
                writer.Write(room.Things!.Count);

                foreach (string thing in room.Things)
                {
                    writer.Write(thing);
                }
            }

            writer.Flush();

            return content.ToArray();
        }

        /// <exception cref="IOException">It's cut off.</exception>
        public static MapSnapshot Read(byte[] content)
        {
            using BinaryReader reader = new(new MemoryStream(content), Encoding.UTF8);

            bool hasCurrent = reader.ReadBoolean();
            ushort current = reader.ReadUInt16();

            List<MapRoom> rooms = [];

            for (int left = reader.ReadInt32(); left > 0; left--)
            {
                // arguments are read in this order
                rooms.Add(new MapRoom(reader.ReadUInt16(), reader.ReadString(), reader.ReadInt32(), reader.ReadInt32(),
                    reader.ReadBoolean(), reader.ReadBoolean()));
            }

            List<MapPath> paths = [];

            for (int left = reader.ReadInt32(); left > 0; left--)
            {
                paths.Add(new MapPath(reader.ReadUInt16(), ReadSide(reader), reader.ReadUInt16(), ReadSide(reader)));
            }

            List<MapExit> exits = [];

            // an older server doesn't send any
            bool hasExits = reader.BaseStream.Position < reader.BaseStream.Length;

            for (int left = hasExits ? reader.ReadInt32() : 0; left > 0; left--)
            {
                exits.Add(new MapExit(reader.ReadUInt16(), ReadSide(reader), reader.ReadBoolean()));
            }

            // nor any things
            bool hasThings = reader.BaseStream.Position < reader.BaseStream.Length;

            for (int left = hasThings ? reader.ReadInt32() : 0; left > 0; left--)
            {
                ushort id = reader.ReadUInt16();
                List<string> things = [];

                for (int more = reader.ReadInt32(); more > 0; more--)
                {
                    things.Add(reader.ReadString());
                }

                int index = rooms.FindIndex(room => room.Id == id);

                if (index >= 0)
                {
                    rooms[index] = rooms[index] with { Things = things };
                }
            }

            return new MapSnapshot(hasCurrent ? current : null, rooms, paths, exits);
        }

        private static void WriteSide(BinaryWriter writer, MapStep? side)
        {
            writer.Write(side.HasValue);

            if (side is MapStep step)
            {
                writer.Write(step.X);
                writer.Write(step.Y);
            }
        }

        private static MapStep? ReadSide(BinaryReader reader) =>
            reader.ReadBoolean() ? new MapStep(reader.ReadInt32(), reader.ReadInt32()) : null;
    }
}
