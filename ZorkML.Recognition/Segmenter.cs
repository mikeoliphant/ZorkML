namespace ZorkML.Recognition
{
    /// <summary>Something that was said: mono, at <see cref="SpeechAudio.SampleRate"/>, with a little silence around it.</summary>
    /// <param name="WhileSpeaking">It began while the app itself was speaking.</param>
    /// <param name="Level">How loud the speech in it was, before the samples were brought to full level.</param>
    public record Utterance(float[] Samples, bool WhileSpeaking, float Level);

    /// <summary>
    /// Cuts live audio into utterances by its level, for a quiet room: speech is what's well above the background noise, and
    /// it ends with a pause.
    /// </summary>
    public class Segmenter
    {
        private const int FramesPerSecond = 50;
        private const int FrameSize = SpeechAudio.SampleRate / FramesPerSecond;

        /// <summary>Seconds of silence that end an utterance. All of it is added to the time a reply takes.</summary>
        private const float EndSilence = 0.7f;

        /// <summary>Seconds kept from before the speech, which begins softly.</summary>
        private const float PreRoll = 0.3f;

        private const float MinSpeech = 0.12f;
        private const float MaxLength = 15;

        // Seconds that the microphone may still hear the app after it has spoken
        private const float EchoTail = 0.3f;
        private const int EchoFrames = (int)(EchoTail * FramesPerSecond);

        // frames in a row that make it speech, rather than a click
        private const int StartFrames = 3;

        // how far above the background speech has to be, and how far below the user's own voice it can be
        private const float AboveNoise = 5;
        private const float BelowVoice = 10;

        private const float MinThreshold = 0.002f;

        // louder than this, the voice doesn't move the threshold any more
        private const float MaxVoiceLevel = 0.15f;

        private const float FullLevel = 0.7f;
        private const float MaxGain = 100;

        private readonly float[] frame = new float[FrameSize];
        private readonly Queue<float[]> before = new();
        private readonly List<float> current = [];
        private readonly List<float> levels = [];

        private int frameLength;
        private float noise = MinThreshold / AboveNoise;
        private float voiceLevel;
        private bool whileSpeaking;
        private int loudFrames;
        private int quietFrames;

        // since the app has spoken, as far as that matters
        private int framesAfterApp = EchoFrames + 1;

        /// <summary>Raised for each utterance, when it has ended.</summary>
        public event Action<Utterance>? Heard;

        /// <summary>Raised for each sound that was too short to be speech, with its length in seconds.</summary>
        public event Action<float>? TooShort;

        /// <summary>Tells whether the app is speaking. Asked all the time.</summary>
        public Func<bool> IsAppSpeaking { get; set; } = () => false;

        /// <summary>True while someone is saying something, up to the end of the pause after it.</summary>
        public bool IsHearing { get; private set; }

        /// <summary>The level that counts as speech.</summary>
        public float Threshold => Math.Max(Math.Max(MinThreshold, voiceLevel / BelowVoice), noise * AboveNoise);

        public void Write(ReadOnlySpan<float> samples)
        {
            foreach (float sample in samples)
            {
                frame[frameLength++] = sample;

                if (frameLength == FrameSize)
                {
                    frameLength = 0;

                    AddFrame([.. frame]);
                }
            }
        }

        /// <summary>
        /// Says that an utterance was the user's, and not a noise: from then on, what's much softer than their voice isn't
        /// taken for speech.
        /// </summary>
        public void LearnVoice(Utterance utterance)
        {
            float level = Math.Min(utterance.Level, MaxVoiceLevel);

            // softer at once, or a user who leans back isn't heard; louder slowly
            voiceLevel = (voiceLevel == 0 || level < voiceLevel) ? level : voiceLevel + (level - voiceLevel) * 0.2f;
        }

        private void AddFrame(float[] samples)
        {
            float level = MathF.Sqrt(samples.Sum(sample => sample * sample) / samples.Length);
            bool isLoud = level > Threshold;

            framesAfterApp = IsAppSpeaking() ? 0 : Math.Min(framesAfterApp + 1, EchoFrames + 1);

            if (!IsHearing)
            {
                // quickly down, slowly up, so that speech hardly counts as noise
                noise += (level - noise) * (level < noise ? 0.2f : 0.01f);

                before.Enqueue(samples);

                if (before.Count > PreRoll * FramesPerSecond)
                {
                    before.Dequeue();
                }

                loudFrames = isLoud ? loudFrames + 1 : 0;

                if (loudFrames >= StartFrames)
                {
                    Begin();
                }

                return;
            }

            current.AddRange(samples);
            levels.Add(level);

            loudFrames += isLoud ? 1 : 0;
            quietFrames = isLoud ? 0 : quietFrames + 1;

            bool isTooLong = current.Count >= MaxLength * SpeechAudio.SampleRate;

            if (quietFrames < EndSilence * FramesPerSecond && !isTooLong)
            {
                return;
            }

            levels.Sort();

            if (isTooLong)
            {
                // nobody talks that long to an app: something has started to hum
                noise = Math.Max(noise, levels[levels.Count / 4]);
            }

            End();
        }

        private void Begin()
        {
            IsHearing = true;
            whileSpeaking = framesAfterApp <= EchoFrames;
            quietFrames = 0;

            current.Clear();
            current.AddRange(before.SelectMany(samples => samples));

            levels.Clear();
            before.Clear();
        }

        private void End()
        {
            IsHearing = false;

            if (loudFrames >= MinSpeech * FramesPerSecond)
            {
                // the louder part of it, without its loudest moments
                float level = levels[(int)(levels.Count * 0.9f)];

                Heard?.Invoke(new Utterance(AtFullLevel(current), whileSpeaking, level));
            }
            else
            {
                TooShort?.Invoke((float)loudFrames / FramesPerSecond);
            }

            loudFrames = 0;
        }

        /// <summary>As loud as it can be: the recognizers are used to that.</summary>
        private static float[] AtFullLevel(List<float> samples)
        {
            float gain = Math.Min(MaxGain, FullLevel / Math.Max(0.0001f, samples.Max(Math.Abs)));

            return [.. samples.Select(sample => sample * gain)];
        }
    }
}
