using AudioDsp;
using AudioIOSharp;
using ZorkML.Voice;

namespace ZorkML.UILayout
{
    /// <summary>
    /// This PC's speakers and microphone, for a <see cref="VoiceLink"/>: runs on an <see cref="AudioEngine"/>, and converts
    /// between its sample rate and those of the speech models.
    /// </summary>
    public class SoundDevice : IAudioClient, ISpeaker
    {
        // Samples at the device's rate, in rings: half of the first is the speech ahead, about 20 seconds, so that the next
        // sentence is made well before it's needed. The second is far more input than is ever waiting. A power of two each.
        private const int OutputSize = 1 << 21;
        private const int InputSize = 1 << 17;

        // the most that's converted, or put in a ring, in one go
        private const int BlockSize = 4096;

        private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(20);

        // Positions count up, without wrapping. The audio thread owns "played" and "captured", and skips to "flushed".
        private readonly float[] outputRing = new float[OutputSize];
        private long written;
        private long played;
        private long flushed;

        private readonly float[] inputRing = new float[InputSize];
        private long captured;

        private volatile int deviceRate;

        private readonly Lock speechLock = new();
        private readonly Converter toDevice = new();
        private int current;
        private volatile int lastEnded;

        // where the places marked in the current text are in the ring, by position
        private readonly List<(int Place, long Position)> places = [];

        // A place has to be this far ahead to drop what comes after it, as the audio thread may be about to play it
        private const float MinSecondsAhead = 0.1f;

        private CancellationTokenSource? listening;

        public event Action<int>? Ended;

        /// <summary>Has what the microphone hears handed over, from a thread of its own: mono, at
        /// <see cref="VoiceProtocol.SampleRate"/>.</summary>
        public void StartListening(Action<float[]> onAudio)
        {
            StopListening();

            CancellationTokenSource stopping = new();

            listening = stopping;

            new Thread(() => Listen(onAudio, stopping.Token)) { Name = "Microphone", IsBackground = true }.Start();
        }

        public void StopListening()
        {
            listening?.Cancel();
            listening = null;
        }

        private void Listen(Action<float[]> onAudio, CancellationToken stopping)
        {
            Converter toSpeech = new();
            float[] block = new float[BlockSize];
            long read = Volatile.Read(ref captured);

            while (!stopping.IsCancellationRequested)
            {
                long available = Volatile.Read(ref captured) - read;

                if (available == 0)
                {
                    Thread.Sleep(PollInterval);

                    continue;
                }

                // something held this up: what's overwritten by now is lost
                if (available > InputSize / 2)
                {
                    read += available - InputSize / 2;
                }

                int count = (int)Math.Min(available, BlockSize);

                for (int i = 0; i < count; i++)
                {
                    block[i] = inputRing[(read + i) & (InputSize - 1)];
                }

                read += count;

                onAudio(toSpeech.Convert(block.AsSpan(0, count), deviceRate, VoiceProtocol.SampleRate));
            }
        }

        void ISpeaker.Say(int number, string text)
        {
            // there's no voice of its own here
            End(number);
        }

        public void Play(int number, int sampleRate, ReadOnlySpan<float> samples)
        {
            while (samples.Length > 0)
            {
                ReadOnlySpan<float> part = samples[..Math.Min(samples.Length, BlockSize)];

                samples = samples[part.Length..];

                // there's no rate before the device has first been opened
                while (deviceRate == 0 || Volatile.Read(ref written) - Volatile.Read(ref played) > OutputSize / 2)
                {
                    if (number <= lastEnded)
                    {
                        return;
                    }

                    Thread.Sleep(PollInterval);
                }

                lock (speechLock)
                {
                    if (number <= lastEnded)
                    {
                        return;
                    }

                    current = number;

                    foreach (float sample in toDevice.Convert(part, sampleRate, deviceRate))
                    {
                        outputRing[written & (OutputSize - 1)] = sample;

                        // before the audio thread can see the new position
                        Volatile.Write(ref written, written + 1);
                    }
                }
            }
        }

        public void MarkPlace(int number, int place)
        {
            lock (speechLock)
            {
                if (number != current)
                {
                    current = number;

                    places.Clear();
                }

                places.Add((place, written));
            }
        }

        public int DropFromNextPlace(int number)
        {
            lock (speechLock)
            {
                long earliest = Volatile.Read(ref played) + (long)(MinSecondsAhead * deviceRate);
                int index = number <= lastEnded ? -1 : places.FindIndex(place => place.Position >= earliest);

                if (index < 0)
                {
                    return -1;
                }

                (int next, long position) = places[index];

                Volatile.Write(ref written, position);
                places.RemoveRange(index, places.Count - index);

                return next;
            }
        }

        public void Complete(int number)
        {
            long end = Volatile.Read(ref written);

            Task.Run(async () =>
            {
                while (number > lastEnded && Volatile.Read(ref played) < end)
                {
                    await Task.Delay(PollInterval);
                }

                End(number);
            });
        }

        public void StopSpeaking()
        {
            int number;

            lock (speechLock)
            {
                Volatile.Write(ref flushed, written);

                number = current;
            }

            End(number);
        }

        private void End(int number)
        {
            lock (speechLock)
            {
                if (number <= lastEnded)
                {
                    return;
                }

                lastEnded = number;
            }

            Ended?.Invoke(number);
        }

        void IAudioClient.Prepare(AudioFormat format) => deviceRate = (int)format.SampleRate;

        void IAudioClient.Process(in AudioBuffers buffers)
        {
            long from = Math.Max(played, Volatile.Read(ref flushed));
            int count = (int)Math.Min(buffers.Frames, Volatile.Read(ref written) - from);

            for (int channel = 0; channel < buffers.OutputCount; channel++)
            {
                Span<float> output = buffers.Output(channel);

                for (int i = 0; i < count; i++)
                {
                    output[i] = outputRing[(from + i) & (OutputSize - 1)];
                }

                output[count..].Clear();
            }

            Volatile.Write(ref played, from + count);

            if (buffers.InputCount == 0)
            {
                return;
            }

            for (int i = 0; i < buffers.Frames; i++)
            {
                float sum = 0;

                for (int channel = 0; channel < buffers.InputCount; channel++)
                {
                    sum += buffers.Input(channel)[i];
                }

                inputRing[(captured + i) & (InputSize - 1)] = sum / buffers.InputCount;
            }

            Volatile.Write(ref captured, captured + buffers.Frames);
        }

        /// <summary>Converts a stream from one sample rate to another. They can change on the way.</summary>
        private class Converter
        {
            private Resampler<float>? resampler;
            private int from;
            private int to;

            /// <param name="samples">At most <see cref="BlockSize"/>.</param>
            public float[] Convert(ReadOnlySpan<float> samples, int from, int to)
            {
                if (from == to)
                {
                    return samples.ToArray();
                }

                if (resampler == null || from != this.from || to != this.to)
                {
                    resampler ??= new Resampler<float>();
                    resampler.Init(from, to, BlockSize, ResamplerOptions.RealTime);

                    this.from = from;
                    this.to = to;
                }

                float[] converted = new float[resampler.GetMaxOutputSamples(samples.Length)];
                int count = resampler.Process(samples, converted);

                return converted[..count];
            }
        }
    }
}
