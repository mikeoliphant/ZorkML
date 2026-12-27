using Android.Media;

namespace ZorkML.Android
{
    /// <summary>Plays the PC's voice, which arrives in pieces. Each text that's read has a number.</summary>
    public class StreamedSpeaker
    {
        // Little, as playing only starts when this much is there
        private const float BufferSeconds = 0.25f;

        // how long the end of a text can take to be heard after it was all handed over
        private static readonly TimeSpan MaxTail = TimeSpan.FromSeconds(2);

        private readonly Lock speechLock = new();

        private Speech? current;
        private int lastEnded;

        /// <summary>Raised when a text has been played, was stopped, or couldn't be played. On any thread.</summary>
        public event Action<int>? Ended;

        /// <summary>Raised when the sound can't be played.</summary>
        public event Action<string>? Failed;

        public bool IsSpeaking
        {
            get
            {
                lock (speechLock)
                {
                    return current != null;
                }
            }
        }

        /// <summary>For a new connection, whose numbers start again.</summary>
        public void Reset()
        {
            StopSpeaking();

            lock (speechLock)
            {
                lastEnded = 0;
            }
        }

        /// <summary>Plays 16-bit mono samples, after the ones before.</summary>
        public void Add(int number, int sampleRate, byte[] samples)
        {
            lock (speechLock)
            {
                // still on its way when it was stopped
                if (number <= lastEnded)
                {
                    return;
                }

                if (current == null)
                {
                    current = new Speech(number, sampleRate);

                    Speech speech = current;

                    new Thread(() => Play(speech)) { Name = "Speech", IsBackground = true }.Start();
                }

                current.Waiting.Enqueue(samples);
                current.Changed.Set();
            }
        }

        /// <summary>That was all of a text: it ends when it has been played.</summary>
        public void Complete(int number)
        {
            lock (speechLock)
            {
                if (number <= lastEnded)
                {
                    return;
                }

                if (current != null)
                {
                    current.IsComplete = true;
                    current.Changed.Set();

                    return;
                }

                // there was nothing to play
                lastEnded = number;
            }

            Ended?.Invoke(number);
        }

        /// <summary>Stops at once. What was being said counts as ended.</summary>
        public void StopSpeaking()
        {
            Speech? speech;

            lock (speechLock)
            {
                speech = current;

                // so that it's silent now, and not when the thread notices
                speech?.Track?.Pause();
            }

            if (speech != null)
            {
                End(speech);
            }
        }

        // once for each text, whoever is first to say that it has ended
        private void End(Speech speech)
        {
            lock (speechLock)
            {
                if (current != speech)
                {
                    return;
                }

                current = null;
                lastEnded = speech.Number;

                speech.IsOver = true;
                speech.Changed.Set();
            }

            Ended?.Invoke(speech.Number);
        }

        private void Play(Speech speech)
        {
            int bufferSize = Math.Max((int)(speech.SampleRate * BufferSeconds) * sizeof(short),
                AudioTrack.GetMinBufferSize(speech.SampleRate, ChannelOut.Mono, Encoding.Pcm16bit));

            AudioTrack? track = null;

            try
            {
                track = CreateTrack(speech.SampleRate, bufferSize);

                lock (speechLock)
                {
                    speech.Track = track;
                }

                track.Play();

                PlayAll(speech, track, bufferSize);
            }
            catch (Exception ex) when (ex is Java.Lang.RuntimeException or InvalidOperationException)
            {
                Failed?.Invoke("The PC's voice can't be played.");
            }
            finally
            {
                lock (speechLock)
                {
                    speech.Track = null;
                }

                track?.Release();
                track?.Dispose();
            }

            End(speech);
        }

        private void PlayAll(Speech speech, AudioTrack track, int bufferSize)
        {
            int written = 0;

            while (!speech.IsOver)
            {
                byte[]? samples;
                bool isComplete;

                lock (speechLock)
                {
                    isComplete = speech.IsComplete;

                    speech.Waiting.TryDequeue(out samples);
                }

                if (samples != null)
                {
                    Write(speech, track, samples);

                    written += samples.Length / sizeof(short);
                }
                else if (isComplete)
                {
                    break;
                }
                else
                {
                    speech.Changed.WaitOne();
                }
            }

            // what's shorter than the buffer would never start
            Write(speech, track, new byte[bufferSize]);

            long giveUpAt = System.Environment.TickCount64 + (long)MaxTail.TotalMilliseconds;

            while (!speech.IsOver && track.PlaybackHeadPosition < written && System.Environment.TickCount64 < giveUpAt)
            {
                Thread.Sleep(10);
            }
        }

        /// <summary>Hands over samples, which takes about as long as they do to play.</summary>
        private static void Write(Speech speech, AudioTrack track, byte[] samples)
        {
            int at = 0;

            while (at < samples.Length && !speech.IsOver)
            {
                int count = track.Write(samples, at, samples.Length - at);

                if (count < 0)
                {
                    throw new InvalidOperationException($"Android's error {count}.");
                }

                at += count;
            }
        }

        private static AudioTrack CreateTrack(int sampleRate, int bufferSize)
        {
            using AudioAttributes.Builder attributes = new();
            attributes.SetUsage(AudioUsageKind.Media);
            attributes.SetContentType(AudioContentType.Speech);

            using AudioFormat.Builder format = new();
            format.SetSampleRate(sampleRate);
            format.SetEncoding(Encoding.Pcm16bit);
            format.SetChannelMask(ChannelOut.Mono);

            return new AudioTrack(attributes.Build()!, format.Build()!, bufferSize, AudioTrackMode.Stream,
                AudioManager.AudioSessionIdGenerate);
        }

        private class Speech(int number, int sampleRate)
        {
            public int Number { get; } = number;

            public int SampleRate { get; } = sampleRate;

            public Queue<byte[]> Waiting { get; } = new();

            /// <summary>Set when there's something new for the thread that plays it.</summary>
            public AutoResetEvent Changed { get; } = new(false);

            public AudioTrack? Track { get; set; }

            public bool IsComplete { get; set; }

            // read outside the lock
            private volatile bool isOver;

            /// <summary>Whether it was stopped.</summary>
            public bool IsOver
            {
                get => isOver;
                set => isOver = value;
            }
        }
    }
}
