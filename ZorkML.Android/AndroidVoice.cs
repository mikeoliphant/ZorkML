using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Android.Content;
using Android.OS;
using Android.Speech.Tts;
using ZorkML.Narration;
using ZorkML.Recognition;
using Encoding = Android.Media.Encoding;
using JavaFile = Java.IO.File;
using JavaLocale = Java.Util.Locale;
using TtsVoice = Android.Speech.Tts.Voice;

namespace ZorkML.Android
{
    /// <summary>
    /// Android's text-to-speech, as a speech model like any other: it hands over the sound instead of playing it. The engine is another
    /// app, which is started when it's first needed. It speaks with the voices for English that are installed.
    /// </summary>
    public partial class AndroidVoice(Context context) : IVoice
    {
        // the engine may not be running yet
        private static readonly TimeSpan MaxStartTime = TimeSpan.FromSeconds(10);

        // without any news from the engine
        private static readonly TimeSpan MaxSilence = TimeSpan.FromSeconds(10);

        // The engine writes a file as well, which only Android 6 needs
        private readonly JavaFile file = new(context.CacheDir, "speech.wav");

        // held while the engine starts, and while it speaks
        private readonly Lock speechLock = new();

        private readonly Lock findingLock = new();

        private TextToSpeech? speech;
        private Dictionary<string, TtsVoice> voices = [];
        private TtsVoice? defaultVoice;
        private string? usedNarrator;
        private int lastId;
        private bool isDisposed;

        private volatile IReadOnlyList<string> narrators = [];
        private Task? finding;

        // read by the engine's callbacks: what belongs to an earlier sentence is dropped
        private volatile Synthesis? current;

        /// <summary>Of the last sound that was handed over.</summary>
        public int SampleRate { get; private set; } = 24000;

        /// <summary>The installed voices, once the engine has started. Asking for them starts it, without waiting for it.</summary>
        public IReadOnlyList<string> Narrators
        {
            get
            {
                lock (findingLock)
                {
                    finding ??= Task.Run(Find);
                }

                return narrators;

                void Find()
                {
                    try
                    {
                        lock (speechLock)
                        {
                            Start();
                        }
                    }
                    catch (InvalidOperationException)
                    {
                        // speaking says what's wrong
                    }
                }
            }
        }

        // such as "en-us-x-iob-local"
        [GeneratedRegex(@"-x-(\w+)-")]
        private static partial Regex VoiceCode { get; }

        public void Speak(string sentence, string narrator, Func<ReadOnlySpan<float>, bool> onAudio)
        {
            lock (speechLock)
            {
                Synthesis synthesis = new($"{++lastId}");

                try
                {
                    TextToSpeech engine = Start();

                    Use(engine, narrator);

                    current = synthesis;

                    if (engine.SynthesizeToFile(sentence, Bundle.Empty, file, synthesis.Id) != OperationResult.Success)
                    {
                        throw new InvalidOperationException("Android's voice doesn't take the text.");
                    }

                    HandOver(engine, synthesis, onAudio);
                }
                catch
                {
                    // the engine may have crashed, or been updated: the next sentence starts it again
                    ShutDown();

                    throw;
                }
                finally
                {
                    current = null;

                    file.Delete();
                }
            }
        }

        private void HandOver(TextToSpeech engine, Synthesis synthesis, Func<ReadOnlySpan<float>, bool> onAudio)
        {
            bool hasSound = false;

            while (true)
            {
                if (!synthesis.Events.TryTake(out SynthesisEvent? next, MaxSilence))
                {
                    throw new TimeoutException("Android's voice doesn't answer.");
                }

                if (next.Error != null)
                {
                    throw new InvalidOperationException(next.Error);
                }

                if (next.Samples == null)
                {
                    break;
                }

                hasSound = true;
                SampleRate = next.SampleRate;

                if (!onAudio(next.Samples))
                {
                    engine.Stop();

                    return;
                }
            }

            if (!hasSound && file.Length() > 0)
            {
                (float[] samples, SampleRate) = ReadWave(File.ReadAllBytes(file.AbsolutePath));

                onAudio(samples);
            }
        }

        /// <summary>Starts the engine, if it isn't there, and finds out who it can speak as. To be called with the lock.</summary>
        private TextToSpeech Start()
        {
            ObjectDisposedException.ThrowIf(isDisposed, this);

            if (speech != null)
            {
                return speech;
            }

            TaskCompletionSource<bool> started = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TextToSpeech engine = new(context, new StartListener(status => started.TrySetResult(status == OperationResult.Success)));

            if (!started.Task.Wait(MaxStartTime) || !started.Task.Result)
            {
                engine.Shutdown();

                throw new InvalidOperationException("Android has no voice to read with. Install one in its text-to-speech settings.");
            }

            engine.SetOnUtteranceProgressListener(new ProgressListener(this));

            // the games are in English, whatever the phone is in
            engine.SetLanguage(JavaLocale.Us);

            defaultVoice = engine.Voice;
            voices = FindVoices(engine);
            usedNarrator = null;

            narrators = [.. voices.Keys.Order()];
            speech = engine;

            return engine;
        }

        private static Dictionary<string, TtsVoice> FindVoices(TextToSpeech engine)
        {
            Dictionary<string, TtsVoice> found = [];

            foreach (TtsVoice voice in engine.Voices ?? [])
            {
                bool isInstalled = voice.Features?.Contains(TextToSpeech.Engine.KeyFeatureNotInstalled) != true;

                // one without a code is the default of its country, and has another name as well
                if (voice.Locale is { Language: "en" } locale && isInstalled && !voice.IsNetworkConnectionRequired &&
                    voice.Name is string name && !name.EndsWith("-language"))
                {
                    Match code = VoiceCode.Match(name);

                    found[code.Success ? $"{locale.GetDisplayCountry(JavaLocale.English!)} ({code.Groups[1].Value})" : name] = voice;
                }
            }

            return found;
        }

        private void Use(TextToSpeech engine, string narrator)
        {
            if (narrator == usedNarrator)
            {
                return;
            }

            if ((voices.GetValueOrDefault(narrator) ?? defaultVoice) is TtsVoice voice)
            {
                engine.SetVoice(voice);
            }

            usedNarrator = narrator;
        }

        private void ShutDown()
        {
            speech?.Stop();
            speech?.Shutdown();
            speech?.Dispose();
            speech = null;
        }

        private static float[] ToSamples(ReadOnlySpan<byte> sound, Encoding encoding, int channels)
        {
            float[] samples = encoding switch
            {
                Encoding.PcmFloat => MemoryMarshal.Cast<byte, float>(sound).ToArray(),
                Encoding.Pcm8bit => [.. sound.ToArray().Select(sample => (sample - 128) / 128f)],
                _ => SpeechAudio.ToFloats(sound),
            };

            // the first channel is enough: it's speech
            return channels <= 1 ? samples : [.. samples.Where((_, i) => i % channels == 0)];
        }

        private static (float[] Samples, int SampleRate) ReadWave(ReadOnlySpan<byte> wave)
        {
            Encoding encoding = Encoding.Pcm16bit;
            int channels = 1;
            int sampleRate = 0;

            // after "RIFF", the size and "WAVE"
            int at = 12;

            while (at + 8 <= wave.Length)
            {
                ReadOnlySpan<byte> name = wave.Slice(at, 4);
                int size = BinaryPrimitives.ReadInt32LittleEndian(wave[(at + 4)..]);

                at += 8;

                ReadOnlySpan<byte> chunk = wave.Slice(at, Math.Clamp(size, 0, wave.Length - at));

                if (name.SequenceEqual("fmt "u8) && chunk.Length >= 16)
                {
                    channels = BinaryPrimitives.ReadInt16LittleEndian(chunk[2..]);
                    sampleRate = BinaryPrimitives.ReadInt32LittleEndian(chunk[4..]);

                    encoding = BinaryPrimitives.ReadInt16LittleEndian(chunk[14..]) switch
                    {
                        8 => Encoding.Pcm8bit,
                        32 => Encoding.PcmFloat,
                        _ => Encoding.Pcm16bit,
                    };
                }
                else if (name.SequenceEqual("data"u8) && sampleRate > 0)
                {
                    return (ToSamples(chunk, encoding, channels), sampleRate);
                }

                // chunks start at even places
                at += chunk.Length + (chunk.Length & 1);
            }

            throw new InvalidDataException("Android's voice wrote a file that can't be read.");
        }

        /// <summary>Waits for a sentence that's being made.</summary>
        public void Dispose()
        {
            lock (speechLock)
            {
                isDisposed = true;

                ShutDown();
            }
        }

        /// <summary>Some sound, an error, or neither at the end.</summary>
        private record SynthesisEvent(float[]? Samples = null, int SampleRate = 0, string? Error = null);

        /// <summary>One sentence being made.</summary>
        private class Synthesis(string id)
        {
            public string Id { get; } = id;

            public BlockingCollection<SynthesisEvent> Events { get; } = [];

            // what the sound is like, which the engine says before the first of it
            public int SampleRate { get; set; }

            public Encoding Encoding { get; set; }

            public int Channels { get; set; }
        }

        private class StartListener(Action<OperationResult> started) : Java.Lang.Object, TextToSpeech.IOnInitListener
        {
            public void OnInit(OperationResult status) => started(status);
        }

        /// <summary>Takes what the engine says about a sentence, on a thread of Android's, which mustn't be kept waiting.</summary>
        private class ProgressListener(AndroidVoice voice) : UtteranceProgressListener
        {
            public override void OnStart(string? utteranceId)
            {
            }

            // this one and the next from Android 7 on
            public override void OnBeginSynthesis(string? utteranceId, int sampleRateInHz, Encoding audioFormat, int channelCount)
            {
                if (Find(utteranceId) is Synthesis synthesis)
                {
                    synthesis.SampleRate = sampleRateInHz;
                    synthesis.Encoding = audioFormat;
                    synthesis.Channels = channelCount;
                }
            }

            public override void OnAudioAvailable(string? utteranceId, byte[]? audio)
            {
                if (audio is { Length: > 0 } && Find(utteranceId) is Synthesis { SampleRate: > 0 } synthesis)
                {
                    synthesis.Events.Add(new SynthesisEvent(ToSamples(audio, synthesis.Encoding, synthesis.Channels), synthesis.SampleRate));
                }
            }

            public override void OnDone(string? utteranceId) => Find(utteranceId)?.Events.Add(new SynthesisEvent());

            [Obsolete("Android calls the other one, but this is the one that has to be there.")]
            public override void OnError(string? utteranceId) => Fail(utteranceId, "Android's voice failed.");

            public override void OnError(string? utteranceId, TextToSpeechError errorCode) =>
                Fail(utteranceId, $"Android's voice failed: {errorCode}.");

            private void Fail(string? utteranceId, string error) => Find(utteranceId)?.Events.Add(new SynthesisEvent(Error: error));

            private Synthesis? Find(string? utteranceId) =>
                voice.current is Synthesis synthesis && synthesis.Id == utteranceId ? synthesis : null;
        }
    }
}
