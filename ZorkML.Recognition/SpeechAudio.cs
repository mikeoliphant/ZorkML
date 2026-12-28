using System.Runtime.InteropServices;

namespace ZorkML.Recognition
{
    /// <summary>What speech is understood from, wherever it's heard, and the two forms of its samples.</summary>
    public static class SpeechAudio
    {
        /// <summary>Samples a second, in mono.</summary>
        public const int SampleRate = 16000;

        /// <summary>Turns the bytes of 16-bit samples into samples from -1 to 1.</summary>
        public static float[] ToFloats(ReadOnlySpan<byte> sound)
        {
            ReadOnlySpan<short> from = MemoryMarshal.Cast<byte, short>(sound);
            float[] samples = new float[from.Length];

            for (int i = 0; i < samples.Length; i++)
            {
                samples[i] = from[i] / 32768f;
            }

            return samples;
        }

        /// <summary>Turns samples from -1 to 1 into 16-bit ones.</summary>
        /// <param name="to">As many as there are samples.</param>
        public static void ToShorts(ReadOnlySpan<float> samples, Span<short> to)
        {
            for (int i = 0; i < samples.Length; i++)
            {
                to[i] = (short)(Math.Clamp(samples[i], -1f, 1f) * short.MaxValue);
            }
        }
    }
}
