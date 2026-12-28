using Android.Media;
using ZorkML.Remote;
using ZorkML.Recognition;

namespace ZorkML.Android
{
    /// <summary>Plays speech, which arrives in pieces while it's being made. Each text that's read has a number.</summary>
    public class StreamedSpeaker : IPhoneSpeaker
    {
        // Little, as playing only starts when this much is there
        private const float BufferSeconds = 0.25f;

        // how long the end of a text can take to be heard after it was all handed over
        private static readonly TimeSpan MaxTail = TimeSpan.FromSeconds(2);

        private const int NoPlace = -1;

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

        /// <summary>Plays samples after the ones before. All of a text's have the first ones' rate.</summary>
        public void Play(int number, int sampleRate, ReadOnlySpan<float> samples)
        {
            short[] sound = new short[samples.Length];

            SpeechAudio.ToShorts(samples, sound);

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

                current.Waiting.AddLast((sound, NoPlace));
                current.Changed.Set();
            }
        }

        /// <summary>Marks a place between the samples of a text. Before the first of them, there's nothing to mark.</summary>
        public void MarkPlace(int number, int place)
        {
            lock (speechLock)
            {
                if (current?.Number == number)
                {
                    current.Waiting.AddLast(([], place));
                }
            }
        }

        /// <summary>Drops the samples that are waiting, from the first place among them.</summary>
        /// <returns>The place, or -1 if there's none.</returns>
        public int DropFromNextPlace(int number)
        {
            lock (speechLock)
            {
                if (current?.Number != number || current.Waiting.All(item => item.Place == NoPlace))
                {
                    return NoPlace;
                }

                int next = current.Waiting.First(item => item.Place != NoPlace).Place;

                while (current.Waiting.Last!.Value.Place != next)
                {
                    current.Waiting.RemoveLast();
                }

                current.Waiting.RemoveLast();

                return next;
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
                Failed?.Invoke("The voice can't be played.");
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
                short[]? samples = null;
                bool isComplete;

                lock (speechLock)
                {
                    isComplete = speech.IsComplete;

                    if (speech.Waiting.First != null)
                    {
                        samples = speech.Waiting.First.Value.Samples;

                        speech.Waiting.RemoveFirst();
                    }
                }

                if (samples != null)
                {
                    Write(speech, track, samples);

                    written += samples.Length;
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
            Write(speech, track, new short[bufferSize / sizeof(short)]);

            long giveUpAt = System.Environment.TickCount64 + (long)MaxTail.TotalMilliseconds;

            while (!speech.IsOver && track.PlaybackHeadPosition < written && System.Environment.TickCount64 < giveUpAt)
            {
                Thread.Sleep(10);
            }
        }

        /// <summary>Hands over samples, which takes about as long as they do to play.</summary>
        private static void Write(Speech speech, AudioTrack track, short[] samples)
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

            /// <summary>What's to be played, with the places marked in between, which have no samples.</summary>
            public LinkedList<(short[] Samples, int Place)> Waiting { get; } = new();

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
