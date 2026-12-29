using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

using AudioIOSharp;
using ZorkML.Narration;
using ZorkML.Narration.AudioCpp;
using ZorkML.Recognition;
using ZorkML.Recognition.Whisper;
using ZorkML.UI;

namespace ZorkML.Desktop
{
    /// <summary>
    /// Playing by voice in the window: reads text aloud, and turns what the player says into text. Each can be on without
    /// the other. The speech models are only loaded, and the audio device is only open, when they're needed; the microphone
    /// only while listening. All the slow work is done on other threads: the window polls for what comes of it.
    /// </summary>
    public class VoiceControl : IGameVoice, IDisposable
    {
        // Of an utterance, the silence kept before it, and a little more: a key pressed then has nothing to do with it
        private static readonly TimeSpan BeforeSpeech = TimeSpan.FromMilliseconds(500);

        private readonly AppSettings settings;
        private readonly ModelStore models;
        private readonly AudioSettings audioSettings;
        private readonly SoundDevice device = new();
        private readonly SwitchableVoice voice;
        private readonly AloudReader reader;
        private readonly Listener listener = new();

        private readonly ConcurrentQueue<string> messages = new();

        // held while the models and the device are changed to what's wanted
        private readonly SemaphoreSlim updating = new(1);

        private AudioEngine? engine;
        private EngineUse engineUse;
        private string? recognizerPath;

        private volatile VoiceSettings voiceSettings;

        private volatile bool isChoosingAudio;
        private volatile bool isClosed;

        private long lastTyped;

        public VoiceControl(AppSettings settings, ModelStore models)
        {
            this.settings = settings;

            this.models = models;

            voice = new SwitchableVoice();

            audioSettings = AudioSettings.Load(AudioSettingsPath, messages.Enqueue);

            voiceSettings = VoiceSettings.Of(settings, VoiceModels.OnPC);

            reader = new AloudReader(device, voiceSettings.Reading) { Voice = voice, GetReadyAsync = WaitForUpdateAsync };
            reader.Failed += messages.Enqueue;

            listener.IsAppSpeaking = () => reader.IsSpeaking;
            listener.SpokenTexts = () => reader.SpokenTexts;
            listener.WhyIgnored = utterance => IsFromTyping(utterance) ? "typing" : null;
            listener.Failed += messages.Enqueue;
        }

        // what the engine is running for
        private enum EngineUse
        {
            None,
            Reading,
            Listening,
            Choosing,
        }

        public bool IsReading => reader.IsOn;

        public bool IsListening => listener.IsOn;

        public bool IsHearing => listener.IsHearing;

        public bool IsRecognizing => listener.IsRecognizing;

        public Func<string, bool>? IsUsualWord => listener.IsUsualWord;

        public bool UsesCurrentWords => listener.UsesCurrentWords;

        public Func<RecognizerHints> Hints
        {
            get => listener.Hints;
            set => listener.Hints = value;
        }

        private static string AudioSettingsPath => Path.Combine(Path.GetDirectoryName(AppSettings.FilePath)!, "audio.json");

        /// <summary>The device to use: what the player chose, or the system's own output and microphone.</summary>
        private AudioConfig AudioConfig =>
            audioSettings.ByDriver.Count > 0 ? audioSettings.Config : AudioEngine.DefaultConfig(inputs: true);

        public void SetReading(bool isOn)
        {
            reader.IsOn = isOn;

            _ = UpdateAsync();
        }

        public void SetListening(bool isOn)
        {
            listener.IsOn = isOn;

            _ = UpdateAsync();
        }

        /// <summary>Who a speech model can read as, whether it's loaded or not. None if it isn't there.</summary>
        public IReadOnlyList<string> NarratorsOf(VoiceModel model) =>
            models.FindVoice(model) is VoiceSource source ? SwitchableVoice.NarratorsOf(source) : [];

        /// <summary>The speech model that the settings say to read with.</summary>
        public static VoiceModel ModelOf(AppSettings settings) =>
            VoiceSettings.Of(settings, VoiceModels.OnPC).Model;

        /// <summary>Uses a model that wasn't there before, or is another one now, if that's what the settings say.</summary>
        public void UseNewModel(ModelKind kind)
        {
            // they went off when there was no model
            if (kind == ModelKind.Whisper)
            {
                listener.IsOn |= settings.IsListening;
            }
            else if (kind == VoiceModels.KindOf(ModelOf(settings)))
            {
                reader.IsOn |= settings.IsReadingAloud;
            }

            ApplySettings();
        }

        /// <summary>Changes to how the settings say to read. Another speech model is loaded first.</summary>
        public void ApplySettings()
        {
            voiceSettings = VoiceSettings.Of(settings, VoiceModels.OnPC);

            _ = UpdateAsync();
        }

        /// <summary>Reads something, after what's being read already.</summary>
        public void Read(string text) => reader.Read(text);

        /// <summary>Stops reading, also what's still waiting.</summary>
        public void StopReading() => reader.StopReading();

        /// <summary>Says that the player is typing: the microphone hears that, and it's not speech.</summary>
        public void NoteTyping() => Interlocked.Exchange(ref lastTyped, Environment.TickCount64);

        public bool TryTakeHeard([NotNullWhen(true)] out HeardText? heard) => listener.TryTakeHeard(out heard);

        public bool TryTakeUnheard([NotNullWhen(true)] out UnheardSound? sound) => listener.TryTakeUnheard(out sound);

        /// <summary>Something to tell the player, such as what's missing.</summary>
        public bool TryTakeMessage([NotNullWhen(true)] out string? message) => messages.TryDequeue(out message);

        /// <summary>Opens the device with everything the player has chosen for it, for the audio settings.</summary>
        /// <returns>The engine to choose with, until <see cref="EndAudioSettings"/>.</returns>
        public async Task<AudioEngine> BeginAudioSettingsAsync()
        {
            isChoosingAudio = true;

            await UpdateAsync();

            return engine ?? throw new InvalidOperationException("The audio device couldn't be opened.");
        }

        /// <summary>What to run on the engine while the audio settings aren't testing it.</summary>
        public IAudioClient AudioClient => device;

        /// <summary>Remembers a device the player has chosen.</summary>
        public void SetAudioConfig(AudioConfig config)
        {
            audioSettings.Remember(config);
            audioSettings.Save(AudioSettingsPath, messages.Enqueue);
        }

        public void EndAudioSettings()
        {
            isChoosingAudio = false;

            _ = UpdateAsync();
        }

        /// <summary>While the voice is loading, there's a text to wait for it.</summary>
        private async Task WaitForUpdateAsync()
        {
            await updating.WaitAsync();
            updating.Release();
        }

        /// <summary>Loads the models and opens the device, as needed for what's on now.</summary>
        private async Task UpdateAsync()
        {
            await updating.WaitAsync();

            try
            {
                await Task.Run(async () =>
                {
                    if (reader.IsOn)
                    {
                        UpdateVoice(voiceSettings);
                    }

                    if (listener.IsOn && (!listener.HasRecognizer || models.Find(ModelKind.Whisper) != recognizerPath))
                    {
                        // as with the voice
                        listener.IsOn &= TryLoad("the speech recognizer", LoadRecognizer) || listener.HasRecognizer;
                    }

                    await UpdateEngineAsync();
                });
            }
            catch (Exception ex)
            {
                messages.Enqueue($"The sound doesn't work: {ex.Message}");
            }
            finally
            {
                updating.Release();
            }
        }

        /// <summary>Reads as the settings say, with another model if it's to be one.</summary>
        private void UpdateVoice(VoiceSettings wanted)
        {
            bool isLoaded = models.FindVoice(wanted.Model, wanted.IsOnGraphicsCard) is VoiceSource source && voice.IsFrom(source);

            if (!isLoaded &&
                !TryLoad("the voice", () => voice.Load(models.GetVoice(wanted), () => reader.ChangeVoice(wanted.Reading))))
            {
                // there may still be the one before
                reader.IsOn &= voice.IsLoaded;

                return;
            }

            reader.Settings = wanted.Reading;
        }

        private bool TryLoad(string what, Action load)
        {
            messages.Enqueue($"Loading {what}...");

            try
            {
                load();

                return true;
            }
            catch (Exception ex)
            {
                messages.Enqueue(ex.Message);

                return false;
            }
        }

        private void LoadRecognizer()
        {
            if (models.Find(ModelKind.Whisper) is not string path)
            {
                throw new FileNotFoundException("There's no Whisper model to listen with yet. You can download it in the settings.");
            }

            listener.SetRecognizer(new WhisperRecognizer(path));

            recognizerPath = path;
        }

        private async Task UpdateEngineAsync()
        {
            EngineUse use = isClosed ? EngineUse.None
                          : isChoosingAudio ? EngineUse.Choosing
                          : listener.IsOn ? EngineUse.Listening
                          : reader.IsOn ? EngineUse.Reading
                          : EngineUse.None;

            if (use == engineUse)
            {
                return;
            }

            // A new engine each time, instead of another configuration for the old one: that would refuse a device that isn't
            // there now, while this waits for it.
            device.StopListening();

            engine?.Dispose();
            engine = null;
            engineUse = use;

            if (use == EngineUse.None)
            {
                return;
            }

            AudioConfig config = AudioConfig;

            // opening an input shows that the microphone is used
            if (use == EngineUse.Reading)
            {
                config = config with { Inputs = [] };
            }

            engine = new AudioEngine(config, AudioEngine.PlatformDrivers("ZorkML"), audioSettings.For);

            await engine.Attach(device);

            // the settings show themselves what's wrong
            if (use == EngineUse.Choosing)
            {
                return;
            }

            AudioState state = engine.State;

            if (state.Fallback)
            {
                messages.Enqueue($"The audio device can't be used: {state.Error}");
            }
            else if (state.Driver == ClockDriver.Name)
            {
                messages.Enqueue("There's no audio device yet: choose one with \"Audio Settings...\" in the settings.");
            }
            else if (use == EngineUse.Listening && state.Format?.Inputs.Count == 0)
            {
                messages.Enqueue("There's no microphone: choose an input with \"Audio Settings...\" in the settings.");
            }

            if (use == EngineUse.Listening)
            {
                device.StartListening(samples => listener.Listen(samples));
            }
        }

        /// <summary>Whether it's the keys that were heard.</summary>
        private bool IsFromTyping(Utterance utterance)
        {
            TimeSpan length = TimeSpan.FromSeconds((double)utterance.Samples.Length / SpeechAudio.SampleRate);
            double sinceTyped = Environment.TickCount64 - Interlocked.Read(ref lastTyped);

            return sinceTyped < (length - BeforeSpeech).TotalMilliseconds;
        }


        public void Dispose()
        {
            isClosed = true;

            reader.StopReading();
            reader.Close();

            // the models are left to the end of the process: they may be busy
            UpdateAsync().Wait(TimeSpan.FromSeconds(5));
        }
    }
}
