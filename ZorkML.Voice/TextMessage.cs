using System.Text;

// Shared with the phone app, which compiles this file too.
namespace ZorkML.Voice
{
    /// <summary>What's in a <see cref="VoiceMessage.Text"/>: what kind of text it is, and the text with its styles.</summary>
    public static class TextMessage
    {
        public static byte[] Write(VoiceText kind, ZText text)
        {
            using MemoryStream content = new();
            using BinaryWriter writer = new(content, Encoding.UTF8);

            writer.Write((byte)kind);
            writer.Write(text.Text);
            writer.Write(text.Runs.Count);

            foreach (ZTextRun run in text.Runs)
            {
                writer.Write(run.Start);
                writer.Write(run.Length);
                writer.Write((byte)run.Style);
            }

            writer.Flush();

            return content.ToArray();
        }

        /// <exception cref="IOException">It's cut off.</exception>
        public static (VoiceText Kind, ZText Text) Read(byte[] content)
        {
            using BinaryReader reader = new(new MemoryStream(content), Encoding.UTF8);

            VoiceText kind = (VoiceText)reader.ReadByte();
            string text = reader.ReadString();

            List<ZTextRun> runs = [];

            for (int left = reader.ReadInt32(); left > 0; left--)
            {
                // arguments are read in this order
                runs.Add(new ZTextRun(reader.ReadInt32(), reader.ReadInt32(), (ZTextStyle)reader.ReadByte()));
            }

            return (kind, new ZText(text, runs));
        }
    }
}
