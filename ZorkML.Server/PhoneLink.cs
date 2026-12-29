using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using ZorkML.Narration;
using ZorkML.Narration.AudioCpp;
using ZorkML.Recognition;
using ZorkML.Remote;

namespace ZorkML.Server
{
    /// <summary>
    /// A connected phone, which is the microphone, the speaker and a screen for the game. When the connection is gone,
    /// everything here is over at once, without errors.
    /// </summary>
    public class PhoneLink : IRemoteSpeaker, IDisposable
    {
        private readonly VoiceConnection connection;
        private readonly ModelStore models;
        private readonly SwitchableVoice voice;
        private readonly AloudReader reader;
        private readonly Segmenter segmenter = new();
        private readonly Channel<PlayerInput> inputs = Channel.CreateUnbounded<PlayerInput>();
        private readonly TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // how long the phone gets to answer
        private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(5);

        private volatile TaskCompletionSource<int>? dropping;
        private volatile VoiceSettings settings;
        private volatile bool isThinking;
        private volatile bool isTyping;
        private VoiceState? shownState;

        // everything that's still being read, and a number that goes up when that's to end
        private Task reading = Task.CompletedTask;
        private volatile int turn;

        /// <summary>Something from the player.</summary>
        private abstract record PlayerInput;

        /// <param name="SpokenTexts">What was being said meanwhile, if it was.</param>
        private record HeardSpeech(Utterance Utterance, IReadOnlyList<string> SpokenTexts) : PlayerInput;

        /// <param name="IsKey">Whether it's a key, pressed when the game wanted one.</param>
        private record TypedText(string Text, bool IsKey) : PlayerInput;

        /// <param name="settings">How the player wants the text to be read. They can change it later.</param>
        /// <param name="models">Where the PC's voices are.</param>
        /// <param name="voice">The PC's voice. If what the player wants can't be loaded, the phone uses its own.</param>
        public PhoneLink(VoiceConnection connection, VoiceSettings settings, ModelStore models, SwitchableVoice voice)
        {
            this.connection = connection;
            this.models = models;
            this.voice = voice;
            this.settings = settings;

            reader = new AloudReader(this, settings.Reading);

            segmenter.IsAppSpeaking = () => reader.IsSpeaking;
            segmenter.Heard += utterance =>
            {
                // the end of something that was being said when the player started typing
                if (!isTyping)
                {
                    inputs.Writer.TryWrite(new HeardSpeech(utterance, reader.SpokenTexts));
                }
            };
        }

        public event Action<int>? Ended;

        /// <summary>Completes when nothing is being done for this phone any more.</summary>
        public Task Finished => finished.Task;

        /// <summary>
        /// Plays with this phone until it's gone or the game has ended.
        /// </summary>
        public async Task PlayAsync(VoiceGame game)
        {
            using KeepAwake awake = new("A phone is playing");

            try
            {
                await PlayUntilGoneAsync(game);
            }
            finally
            {
                game.Displays.ShowState(VoiceState.NoPhone);

                finished.TrySetResult();
            }
        }

        private async Task PlayUntilGoneAsync(VoiceGame game)
        {
            Task receiving = ReceiveAsync(game);

            await SendAsync(connection.SendAsync(VoiceMessage.Game, game.Id));

            // before the voice is loaded, which can take a while
            await ShowWantsKeyAsync(game.WantsKey);

            await SendAsync(connection.SendAsync(VoiceMessage.Narrators, string.Join("\n",
                VoiceModels.OnPC.SelectMany(item => NarratorsOf(item.Model).Select(name => $"{item.Model}\t{name}")))));

            await LoadVoiceAsync();

            await game.WelcomeAsync(this);

            await foreach (PlayerInput input in inputs.Reader.ReadAllAsync())
            {
                switch (input)
                {
                    case HeardSpeech speech:
                        await AnswerAsync(game, speech);
                        break;

                    case TypedText typed:
                        await AnswerTypedAsync(game, typed);
                        break;
                }

                if (game.IsFinished)
                {
                    await reading;

                    await game.ShowAsync(VoiceText.Info, ZText.Plain("The game has ended."));

                    break;
                }

                await game.HelpAsync(inputs.Reader.WaitToReadAsync().AsTask(), () => segmenter.IsHearing);
            }

            connection.Dispose();

            await receiving;
            await reading;
        }

        /// <summary>
        /// Handles something that was heard. The answer is still being read after this. Whatever the player says over that ends the
        /// reading, and is handled as always.
        /// </summary>
        private async Task AnswerAsync(VoiceGame game, HeardSpeech speech)
        {
            Utterance utterance = speech.Utterance;

            // over the voice, it may well be nothing: the phone isn't told before that's known
            isThinking = !utterance.WhileSpeaking;
            await ShowStateAsync(game);

            (string heardText, SpokenLine line) = await game.RecognizeAsync(utterance);

            string? whyIgnored = line.Kind == SpokenKind.Rejected && (utterance.WhileSpeaking || !reading.IsCompleted) ? "nothing for the game"
                               : utterance.WhileSpeaking && OwnVoice.IsHeardIn(heardText, speech.SpokenTexts) ? "it's what was being read"
                               : null;

            game.NoteHeard(heardText, line, utterance, whyIgnored);

            if (whyIgnored == null)
            {
                StopReading();

                isThinking = true;
                await ShowStateAsync(game);

                await game.HandleAsync(line);

                if (line.Kind != SpokenKind.Rejected)
                {
                    segmenter.LearnVoice(utterance);
                }
            }

            isThinking = false;
            await ShowStateAsync(game);
        }

        private async Task AnswerTypedAsync(VoiceGame game, TypedText typed)
        {
            StopReading();

            isThinking = true;
            await ShowStateAsync(game);

            await game.HandleTypedAsync(typed.Text, typed.IsKey);

            isThinking = false;
            await ShowStateAsync(game);
        }

        /// <summary>Has the phone read something, after what it's reading already, and doesn't wait for it. Not while the player
        /// types.</summary>
        public void Read(string text) => reading = Task.WhenAll(reading, SayAsync(text));

        /// <summary>Has the phone say something, after what it's saying already. Returns when it has, or was stopped.</summary>
        private async Task SayAsync(string text)
        {
            int startTurn = turn;

            try
            {
                await reader.SayAsync(text, () => startTurn == turn && !isTyping);
            }
            catch (Exception ex)
            {
                // whatever it was, the game can go on without a voice
                Console.WriteLine($"The voice failed: {ex.Message}");

                await ShowAsync(VoiceText.Info, ZText.Plain($"The voice failed: {ex.Message}"));
            }
        }

        /// <summary>Ends what's being read, and what was to be read after it.</summary>
        private void StopReading()
        {
            if (reading.IsCompleted)
            {
                return;
            }

            turn++;

            reader.StopSpeaking();
        }

        public Task ShowAsync(VoiceText kind, ZText text) =>
            SendAsync(connection.SendAsync(VoiceMessage.Text, TextMessage.Write(kind, text)));

        public Task ShowMapAsync(MapSnapshot map) => SendAsync(connection.SendAsync(VoiceMessage.Map, MapMessage.Write(map)));

        public Task ShowUpperWindowAsync(string lines) => SendAsync(connection.SendAsync(VoiceMessage.UpperWindow, lines));

        /// <summary>Tells the phone what the game waits for: a key or a line.</summary>
        public Task ShowWantsKeyAsync(bool wantsKey) =>
            SendAsync(connection.SendAsync(VoiceMessage.WantsKey, new[] { (byte)(wantsKey ? 1 : 0) }));

        private IReadOnlyList<string> NarratorsOf(VoiceModel model) =>
            models.FindVoice(model) is VoiceSource source ? SwitchableVoice.NarratorsOf(source) : [];

        /// <summary>Loads the PC's voice that the player wants, if it's another one, and tells them if it can't be. If they want the
        /// phone's own, that's used from now on.</summary>
        private async Task LoadVoiceAsync()
        {
            if (settings.IsPhonesOwn)
            {
                reader.Voice = null;

                return;
            }

            string? problem = null;

            try
            {
                await Task.Run(() =>
                {
                    VoiceSettings wanted = settings;

                    voice.Load(models.GetVoice(wanted), () => reader.ChangeVoice(wanted.Reading));

                    // for another narrator of the same model, unless it has changed again
                    if (wanted == settings)
                    {
                        reader.Settings = wanted.Reading;
                    }
                });
            }
            catch (Exception ex)
            {
                problem = ex.Message;
            }

            // they may have changed their mind meanwhile
            reader.Voice = voice.IsLoaded && !settings.IsPhonesOwn ? voice : null;

            if (problem != null)
            {
                Console.WriteLine(problem);

                await ShowAsync(VoiceText.Info, ZText.Plain(voice.IsLoaded ? $"The voice couldn't be changed. {problem}"
                                                                           : $"This is the phone's own voice. {problem}"));
            }
        }

        void IRemoteSpeaker.Say(int number, string text) => _ = SendAsync(connection.SendAsync(VoiceMessage.Say, number, text));

        void ISpeaker.Play(int number, int sampleRate, ReadOnlySpan<float> samples)
        {
            const int HeaderSize = 2 * sizeof(int);

            byte[] message = new byte[HeaderSize + samples.Length * sizeof(short)];

            BinaryPrimitives.WriteInt32LittleEndian(message, number);
            BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(sizeof(int)), sampleRate);

            SpeechAudio.ToShorts(samples, MemoryMarshal.Cast<byte, short>(message.AsSpan(HeaderSize)));

            SendAsync(connection.SendAsync(VoiceMessage.Speech, message)).Wait();
        }

        void ISpeaker.MarkPlace(int number, int place) =>
            SendAsync(connection.SendAsync(VoiceMessage.Place, number, $"{place}")).Wait();

        int ISpeaker.DropFromNextPlace(int number)
        {
            TaskCompletionSource<int> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

            dropping = answer;

            SendAsync(connection.SendAsync(VoiceMessage.DropSpeech, number)).Wait();

            return answer.Task.Wait(MaxWait) ? answer.Task.Result : -1;
        }

        // the phone says when it has played it all
        void ISpeaker.Complete(int number) => SendAsync(connection.SendAsync(VoiceMessage.SpeechComplete, number)).Wait();

        void ISpeaker.StopSpeaking() => _ = SendAsync(connection.SendAsync(VoiceMessage.StopSpeaking, ""));

        private async Task ReceiveAsync(VoiceGame game)
        {
            while (await connection.ReceiveAsync() is (VoiceMessage type, byte[] content))
            {
                switch (type)
                {
                    case VoiceMessage.Audio:
                        segmenter.Write(SpeechAudio.ToFloats(content));

                        await ShowStateAsync(game);
                        break;

                    case VoiceMessage.Voice when VoiceSettings.Parse(VoiceConnection.TextOf(content)) is VoiceSettings changed:
                        settings = changed;

                        // not waited for: the microphone's sound keeps coming
                        _ = LoadVoiceAsync();
                        break;

                    case VoiceMessage.Line or VoiceMessage.Key:
                        inputs.Writer.TryWrite(new TypedText(VoiceConnection.TextOf(content), type == VoiceMessage.Key));
                        break;

                    case VoiceMessage.Typing:
                        isTyping = content is [1];

                        if (isTyping)
                        {
                            reader.StopSpeaking();
                        }

                        break;

                    case VoiceMessage.DropHelp:
                        game.DropHelp();
                        break;

                    case VoiceMessage.SpeechDropped:
                        dropping?.TrySetResult(VoiceConnection.NumberedTextOf(content).Number);
                        break;

                    case VoiceMessage.SpeechEnded:
                        Ended?.Invoke(VoiceConnection.NumberedTextOf(content).Number);
                        break;
                }
            }

            inputs.Writer.TryComplete();

            reader.Close();
        }


        /// <summary>Tells the phone and the displays what's going on, if that has changed.</summary>
        private async Task ShowStateAsync(VoiceGame game)
        {
            VoiceState state = isThinking ? VoiceState.Thinking
                             : segmenter.IsHearing ? VoiceState.Hearing
                             : VoiceState.Listening;

            if (state == shownState)
            {
                return;
            }

            shownState = state;

            game.Displays.ShowState(state);

            await SendAsync(connection.SendAsync(VoiceMessage.State, new[] { (byte)state }));
        }

        /// <summary>Waits for a message to be sent. If the phone is gone, receiving notices that too.</summary>
        private static async Task SendAsync(Task sending)
        {
            try
            {
                await sending;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
            }
        }

        public void Dispose() => connection.Dispose();
    }
}
