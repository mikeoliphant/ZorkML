using Android.Media;
using Android.Media.Audiofx;
using ZorkML.Remote;

namespace ZorkML.Android
{
    /// <summary>
    /// The phone's microphone, on a thread of its own. With echo cancellation, as for a call: the phone's speaker, which is
    /// right beside it, reads the game's text meanwhile.
    /// </summary>
    public class Microphone
    {
        private const int SamplesPerBlock = VoiceProtocol.SampleRate / 25;

        // seconds of audio that Android keeps when the thread is late
        private const int BufferSeconds = 1;

        private volatile bool isRunning;
        private Thread? thread;

        /// <summary>Raised on the microphone's thread, for each block of 16-bit samples. The array is used again.</summary>
        public event Action<short[]>? Heard;

        /// <summary>Raised when the microphone can't be used.</summary>
        public event Action<string>? Failed;

        /// <summary>The app must have the permission to record.</summary>
        public void Start()
        {
            if (isRunning)
            {
                return;
            }

            isRunning = true;

            thread = new Thread(Record) { Name = "Microphone", IsBackground = true };
            thread.Start();
        }

        public void Stop()
        {
            isRunning = false;

            thread?.Join();
            thread = null;
        }

        private void Record()
        {
            using AudioRecord record = new(AudioSource.VoiceCommunication, VoiceProtocol.SampleRate, ChannelIn.Mono,
                Encoding.Pcm16bit, VoiceProtocol.SampleRate * sizeof(short) * BufferSeconds);

            if (record.State != State.Initialized)
            {
                isRunning = false;

                Failed?.Invoke("The microphone can't be used.");

                return;
            }

            // most phones have it on for this source already
            using AcousticEchoCanceler? canceler =
                AcousticEchoCanceler.IsAvailable ? AcousticEchoCanceler.Create(record.AudioSessionId) : null;

            canceler?.SetEnabled(true);

            short[] samples = new short[SamplesPerBlock];

            record.StartRecording();

            while (isRunning)
            {
                int count = record.Read(samples, 0, samples.Length);

                if (count < 0)
                {
                    isRunning = false;

                    Failed?.Invoke("The microphone has stopped.");

                    break;
                }

                // what's left of the block stays silent
                Array.Clear(samples, count, samples.Length - count);

                Heard?.Invoke(samples);
            }

            record.Stop();
        }
    }
}
