using System.Collections.Concurrent;
using System.Threading.Channels;
using AudioIOSharp;
using ZorkML.Voice;

namespace ZorkML.UILayout
{
    /// <summary>
    /// Playing by voice in the window: reads text aloud, and turns what the player says into text. Each can be on without
    /// the other. The speech models are only loaded, and the audio device is only open, when they're needed; the microphone
    /// only while listening. All the slow work is done on other threads: the window polls for what comes of it.
    /// </summary>
    public class VoiceControl : IDisposable
    {
        // Of an utterance, the silence kept before it, and a little more: a key pressed then has nothing to do with it
        private static readonly TimeSpan BeforeSpeech = TimeSpan.FromMilliseconds(500);

        private readonly AppSettings settings;
        private readonly AudioSettings audioSettings;
        private readonly SoundDevice device = new();
        private readonly SwitchableVoice voice;
        private readonly VoiceLink talk;

        private readonly ConcurrentQueue<string> messages = new();
        private readonly ConcurrentQueue<HeardText> heardTexts = new();
        private readonly ConcurrentDictionary<SpeechModelKind, ModelDownload> downloads = new();
        private readonly ConcurrentDictionary<SpeechModelKind, string> downloadProblems = new();
        private readonly Channel<(string Text, int Turn)> toRead = Channel.CreateUnbounded<(string, int)>();
        private readonly Channel<Utterance> toRecognize = Channel.CreateUnbounded<Utterance>();

        // held while the models and the device are changed to what's wanted
        private readonly SemaphoreSlim updating = new(1);

        private AudioEngine? engine;
        private EngineUse engineUse;
        // held while recognizing, so that the recognizer isn't gone in the middle of it
        private readonly SemaphoreSlim recognizing = new(1);

        private WhisperRecognizer? recognizer;
        private string? recognizerPath;

        private volatile Vocabulary? vocabulary;
        private volatile bool isReading;
        private volatile bool isListening;
        private volatile bool isChoosingAudio;
        private volatile bool isRecognizing;
        private volatile bool isClosed;

        // counts up when what's waiting to be read isn't wanted any more
        private volatile int turn;

        private long lastTyped;

        public VoiceControl(AppSettings settings)
        {
            this.settings = settings;

            Models = new SpeechModelStore(settings);
            voice = new SwitchableVoice(Models);

            audioSettings = AudioSettings.Load(AudioSettingsPath, messages.Enqueue);

            talk = new VoiceLink(device, VoiceSettingsOf(settings)) { Voice = voice };
            talk.StoppedByVoice += () => Interlocked.Increment(ref turn);
            talk.Heard += OnHeard;

            _ = Task.Run(ReadAsync);
            _ = Task.Run(RecognizeAsync);
        }

        // what the engine is running for
        private enum EngineUse
        {
            None,
            Reading,
            Listening,
            Choosing,
        }

        /// <summary>Something the player said, as recognized.</summary>
        /// <param name="Utterance">For <see cref="LearnVoice"/>.</param>
        public record HeardText(string Text, Utterance Utterance);

        /// <summary>Where the speech models are.</summary>
        public SpeechModelStore Models { get; }

        public bool IsReading => isReading;

        public bool IsListening => isListening;

        /// <summary>True while the player is saying something, and until it's known what.</summary>
        public bool IsHearing => isListening && (talk.IsHearing || isRecognizing);

        /// <summary>The usual words, once listening has started.</summary>
        public Vocabulary? Vocabulary => vocabulary;

        /// <summary>Text for the recognizer to go on from (see <see cref="GameWords.Prompt"/>).</summary>
        public Func<string> Prompt { get; set; } = () => "";

        private static string AudioSettingsPath => Path.Combine(Path.GetDirectoryName(AppSettings.FilePath)!, "audio.json");

        /// <summary>The device to use: what the player chose, or the system's own output and microphone.</summary>
        private AudioConfig AudioConfig =>
            audioSettings.ByDriver.Count > 0 ? audioSettings.Config : AudioEngine.DefaultConfig(inputs: true);

        public void SetReading(bool isOn)
        {
            isReading = isOn;

            if (!isOn)
            {
                StopReading();
            }

            _ = UpdateAsync();
        }

        public void SetListening(bool isOn)
        {
            isListening = isOn;

            _ = UpdateAsync();
        }

        /// <summary>Who a speech model can read as, whether it's loaded or not. None if it isn't there.</summary>
        public IReadOnlyList<string> NarratorsOf(VoiceModel model) => voice.NarratorsOf(model);

        /// <summary>The speech model that the settings say to read with.</summary>
        public static VoiceModel ModelOf(AppSettings settings) =>
            Enum.TryParse(settings.VoiceModel, out VoiceModel model) ? model : VoiceModel.PocketTts;

        /// <summary>The download of a speech model that's going on, or null.</summary>
        public ModelDownload? DownloadOf(SpeechModelKind kind) => downloads.GetValueOrDefault(kind);

        /// <summary>Why the last download of a speech model failed, or null if it didn't.</summary>
        public string? DownloadProblemOf(SpeechModelKind kind) => downloadProblems.GetValueOrDefault(kind);

        /// <summary>Downloads what's missing of a speech model, and uses it if that's what the settings say.</summary>
        public async Task DownloadAsync(SpeechModelKind kind)
        {
            ModelDownload download = new(kind, Models);

            if (!downloads.TryAdd(kind, download))
            {
                return;
            }

            downloadProblems.TryRemove(kind, out _);

            try
            {
                await Task.Run(download.RunAsync);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException ex)
            {
                downloadProblems[kind] = ex.Message;

                return;
            }
            finally
            {
                downloads.TryRemove(kind, out _);
            }

            messages.Enqueue($"{SpeechModelStore.NameOf(kind)} has been downloaded.");

            UseNewModel(kind);
        }

        /// <summary>Uses a model that wasn't there before, or is another one now, if that's what the settings say.</summary>
        public void UseNewModel(SpeechModelKind kind)
        {
            // they went off when there was no model
            if (kind == SpeechModelKind.Whisper)
            {
                isListening |= settings.IsListening;
            }
            else if (kind == SpeechModelStore.KindOf(ModelOf(settings)))
            {
                isReading |= settings.IsReadingAloud;
            }

            ApplySettings();
        }

        /// <summary>Changes to how the settings say to read. Another speech model is loaded first.</summary>
        public void ApplySettings()
        {
            talk.Settings = VoiceSettingsOf(settings);

            _ = UpdateAsync();
        }

        /// <summary>Reads something, after what's being read already.</summary>
        public void Read(string text)
        {
            if (isReading)
            {
                toRead.Writer.TryWrite((text, turn));
            }
        }

        /// <summary>Stops reading, also what's still waiting.</summary>
        public void StopReading()
        {
            Interlocked.Increment(ref turn);

            talk.StopSpeaking();
        }

        /// <summary>Says that the player is typing: the microphone hears that, and it's not speech.</summary>
        public void NoteTyping() => Interlocked.Exchange(ref lastTyped, Environment.TickCount64);

        /// <summary>Says that something heard was the player's, and not a noise.</summary>
        public void LearnVoice(Utterance utterance) => talk.LearnVoice(utterance);

        public bool TryTakeHeard(out HeardText? heard) => heardTexts.TryDequeue(out heard);

        /// <summary>Something to tell the player, such as what's missing.</summary>
        public bool TryTakeMessage(out string? message) => messages.TryDequeue(out message);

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

        private static VoiceSettings VoiceSettingsOf(AppSettings settings) =>
            new(VoiceSource.PC, settings.Narrator ?? "", settings.AreSentencesJoined, ModelOf(settings),
                settings.IsVoiceOnGraphicsCard);

        /// <summary>Loads the models and opens the device, as needed for what's on now.</summary>
        private async Task UpdateAsync()
        {
            await updating.WaitAsync();

            try
            {
                await Task.Run(async () =>
                {
                    if (isReading && !voice.IsFor(talk.Settings))
                    {
                        // if it fails, there may still be the one before
                        isReading &= TryLoad("the voice", () => voice.Load(talk.Settings, talk.ChangeVoice)) || voice.IsLoaded;
                    }

                    if (isListening && (recognizer == null || Models.Find(SpeechModelKind.Whisper) != recognizerPath))
                    {
                        // as with the voice
                        isListening &= TryLoad("the speech recognizer", LoadRecognizer) || recognizer != null;
                    }

                    string? stopModelPath = isListening ? Models.Find(SpeechModelKind.Vosk) : null;

                    vocabulary?.Load(stopModelPath);

                    await UpdateEngineAsync();

                    // it can have been downloaded while listening
                    talk.StopModelPath = engineUse == EngineUse.Listening ? stopModelPath : null;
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
            if (Models.Find(SpeechModelKind.Whisper) is not string path)
            {
                throw new FileNotFoundException("There's no Whisper model to listen with yet. You can download it in the settings.");
            }

            vocabulary ??= new Vocabulary();

            WhisperRecognizer next = new(path);

            recognizing.Wait();

            try
            {
                recognizer?.Dispose();

                recognizer = next;
                recognizerPath = path;
            }
            finally
            {
                recognizing.Release();
            }
        }

        private async Task UpdateEngineAsync()
        {
            EngineUse use = isClosed ? EngineUse.None
                          : isChoosingAudio ? EngineUse.Choosing
                          : isListening ? EngineUse.Listening
                          : isReading ? EngineUse.Reading
                          : EngineUse.None;

            if (use == engineUse)
            {
                return;
            }

            // A new engine each time, instead of another configuration for the old one: that would refuse a device that isn't
            // there now, while this waits for it.
            device.StopListening();

            talk.StopModelPath = null;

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
                device.StartListening(samples => talk.Listen(samples));
            }
        }

        private void OnHeard(Utterance utterance)
        {
            TimeSpan length = TimeSpan.FromSeconds((double)utterance.Samples.Length / VoiceProtocol.SampleRate);
            double sinceTyped = Environment.TickCount64 - Interlocked.Read(ref lastTyped);
            bool wasTyping = sinceTyped < (length - BeforeSpeech).TotalMilliseconds;

            // the app's own voice, or "stop"; or the keys
            if (utterance.WhileSpeaking || wasTyping)
            {
                return;
            }

            toRecognize.Writer.TryWrite(utterance);
        }

        private async Task RecognizeAsync()
        {
            await foreach (Utterance utterance in toRecognize.Reader.ReadAllAsync())
            {
                if (!isListening || recognizer == null)
                {
                    continue;
                }

                await recognizing.WaitAsync();

                isRecognizing = true;

                try
                {
                    string text = await recognizer.RecognizeAsync(utterance.Samples, Prompt());

                    heardTexts.Enqueue(new HeardText(text, utterance));
                }
                catch (Exception ex)
                {
                    messages.Enqueue($"The speech recognizer failed: {ex.Message}");
                }
                finally
                {
                    isRecognizing = false;

                    recognizing.Release();
                }
            }
        }

        private async Task ReadAsync()
        {
            await foreach ((string text, int textTurn) in toRead.Reader.ReadAllAsync())
            {
                // while the voice is loading, there's a text to wait for it
                await updating.WaitAsync();
                updating.Release();

                bool isWanted() => isReading && textTurn == turn && !isClosed;

                if (!isWanted())
                {
                    continue;
                }

                try
                {
                    await talk.SayAsync(text, isWanted);
                }
                catch (Exception ex)
                {
                    messages.Enqueue($"The voice failed: {ex.Message}");
                }
            }
        }

        public void Dispose()
        {
            isClosed = true;

            foreach (ModelDownload download in downloads.Values)
            {
                download.Stop();
            }

            StopReading();

            // the models are left to the end of the process: they may be busy
            UpdateAsync().Wait(TimeSpan.FromSeconds(5));
        }
    }
}
