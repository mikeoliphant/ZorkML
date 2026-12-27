using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using ZorkML.Voice;

namespace ZorkML.Server
{
    /// <summary>
    /// A connected phone: the microphone and speaker for a <see cref="VoiceLink"/>, and a screen. When the connection is gone,
    /// everything here is over at once, without errors.
    /// </summary>
    public class PhoneLink : ISpeaker, IDisposable
    {
        private readonly VoiceConnection connection;
        private readonly SwitchableVoice voice;
        private readonly VoiceLink talk;
        private readonly Channel<HeardSpeech> heard = Channel.CreateUnbounded<HeardSpeech>();
        private readonly TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // how long the phone gets to answer
        private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(5);

        private volatile TaskCompletionSource<int>? dropping;
        private volatile bool isThinking;
        private VoiceState? shownState;

        // Vosk heard "stop", in what's still being cut into an utterance
        private volatile bool hasHeardStop;

        // everything that's still being read, and a number that goes up when that's to end
        private Task reading = Task.CompletedTask;
        private volatile int turn;

        /// <param name="SpokenText">What was being said meanwhile, if it was.</param>
        /// <param name="HasStop">Whether Vosk heard "stop" in it.</param>
        private record HeardSpeech(Utterance Utterance, string SpokenText, bool HasStop);

        /// <param name="settings">How the player wants the text to be read. They can change it later.</param>
        /// <param name="voice">The PC's voice. If what the player wants can't be loaded, the phone uses its own.</param>
        /// <param name="stopModelPath">The Vosk model to listen for "stop" with while something is being said, or null.</param>
        public PhoneLink(VoiceConnection connection, VoiceSettings settings, SwitchableVoice voice, string? stopModelPath)
        {
            this.connection = connection;
            this.voice = voice;

            talk = new VoiceLink(this, settings)
            {
                StopModelPath = stopModelPath,
            };
            talk.StoppedByVoice += () => hasHeardStop = true;
            talk.Heard += OnHeard;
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
                finished.TrySetResult();
            }
        }

        private async Task PlayUntilGoneAsync(VoiceGame game)
        {
            Task receiving = ReceiveAsync();

            await SendAsync(connection.SendAsync(VoiceMessage.Narrators, string.Join("\n",
                VoiceProtocol.Models.SelectMany(item => voice.NarratorsOf(item.Model).Select(name => $"{item.Model}\t{name}")))));

            await LoadVoiceAsync();

            await game.WelcomeAsync(this);

            await foreach (HeardSpeech speech in heard.Reader.ReadAllAsync())
            {
                await AnswerAsync(game, speech);

                if (game.IsFinished)
                {
                    await reading;

                    await game.ShowAsync(VoiceText.Info, ZText.Plain("The game has ended."));

                    break;
                }
            }

            connection.Dispose();

            await receiving;
            await reading;
        }

        private void OnHeard(Utterance utterance)
        {
            bool hasStop = hasHeardStop && utterance.WhileSpeaking;

            hasHeardStop = false;

            heard.Writer.TryWrite(new HeardSpeech(utterance, talk.SpokenText, hasStop));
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
            await ShowStateAsync();

            (string heardText, SpokenLine line) = await game.RecognizeAsync(utterance);

            string? whyIgnored = line.Kind == SpokenKind.Rejected && (utterance.WhileSpeaking || !reading.IsCompleted) ? "nothing for the game"
                               : utterance.WhileSpeaking && OwnVoice.IsHeardIn(heardText, speech.SpokenText) ? "it's what was being read"
                               : speech.HasStop && line.Kind == SpokenKind.Unclear ? "it was \"stop\""
                               : null;

            game.NoteHeard(heardText, line, utterance, whyIgnored);

            if (whyIgnored == null)
            {
                StopReading();

                isThinking = true;
                await ShowStateAsync();

                await game.HandleAsync(line);

                if (line.Kind != SpokenKind.Rejected)
                {
                    talk.LearnVoice(utterance);
                }
            }

            isThinking = false;
            await ShowStateAsync();
        }

        /// <summary>Has the phone read something, after what it's reading already, and doesn't wait for it.</summary>
        public void Read(string text) => reading = Task.WhenAll(reading, SayAsync(text));

        /// <summary>Has the phone say something, after what it's saying already. Returns when it has, or was stopped.</summary>
        public async Task SayAsync(string text)
        {
            int startTurn = turn;

            try
            {
                await talk.SayAsync(text, () => startTurn == turn);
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

            talk.StopSpeaking();
        }

        public Task ShowAsync(VoiceText kind, ZText text) =>
            SendAsync(connection.SendAsync(VoiceMessage.Text, TextMessage.Write(kind, text)));

        public Task ShowMapAsync(MapSnapshot map) => SendAsync(connection.SendAsync(VoiceMessage.Map, MapMessage.Write(map)));

        /// <summary>Loads the PC's voice that the player wants, if it's another one, and tells them if it can't be.</summary>
        private async Task LoadVoiceAsync()
        {
            if (talk.Settings.Source != VoiceSource.PC)
            {
                return;
            }

            string? problem = null;

            try
            {
                await Task.Run(() => voice.Load(talk.Settings, talk.ChangeVoice));
            }
            catch (Exception ex)
            {
                problem = ex.Message;
            }

            talk.Voice = voice.IsLoaded ? voice : null;

            if (problem != null)
            {
                Console.WriteLine(problem);

                await ShowAsync(VoiceText.Info, ZText.Plain(voice.IsLoaded ? $"The voice couldn't be changed. {problem}"
                                                                           : $"This is the phone's own voice. {problem}"));
            }
        }

        void ISpeaker.Say(int number, string text) => _ = SendAsync(connection.SendAsync(VoiceMessage.Say, number, text));

        void ISpeaker.Play(int number, int sampleRate, ReadOnlySpan<float> samples)
        {
            const int HeaderSize = 2 * sizeof(int);

            byte[] message = new byte[HeaderSize + samples.Length * sizeof(short)];

            BinaryPrimitives.WriteInt32LittleEndian(message, number);
            BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(sizeof(int)), sampleRate);

            Span<short> audio = MemoryMarshal.Cast<byte, short>(message.AsSpan(HeaderSize));

            for (int i = 0; i < samples.Length; i++)
            {
                audio[i] = (short)(Math.Clamp(samples[i], -1f, 1f) * short.MaxValue);
            }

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

        private async Task ReceiveAsync()
        {
            while (await connection.ReceiveAsync() is (VoiceMessage type, byte[] content))
            {
                switch (type)
                {
                    case VoiceMessage.Audio:
                        Listen(content);

                        await ShowStateAsync();
                        break;

                    case VoiceMessage.Voice when VoiceSettings.Parse(VoiceConnection.TextOf(content)) is VoiceSettings changed:
                        talk.Settings = changed;

                        // not waited for: the microphone's sound keeps coming
                        _ = LoadVoiceAsync();
                        break;

                    case VoiceMessage.SpeechDropped:
                        dropping?.TrySetResult(VoiceConnection.NumberedTextOf(content).Number);
                        break;

                    case VoiceMessage.SpeechEnded:
                        Ended?.Invoke(VoiceConnection.NumberedTextOf(content).Number);
                        break;
                }
            }

            heard.Writer.TryComplete();

            talk.Close();
        }

        private void Listen(byte[] content)
        {
            ReadOnlySpan<short> audio = MemoryMarshal.Cast<byte, short>(content);
            float[] samples = new float[audio.Length];

            for (int i = 0; i < samples.Length; i++)
            {
                samples[i] = audio[i] / 32768f;
            }

            talk.Listen(samples);
        }

        /// <summary>Tells the phone what's going on, if that has changed.</summary>
        private async Task ShowStateAsync()
        {
            VoiceState state = isThinking ? VoiceState.Thinking
                             : talk.IsHearing ? VoiceState.Hearing
                             : VoiceState.Listening;

            if (state == shownState)
            {
                return;
            }

            shownState = state;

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
