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
        private readonly Channel<Utterance> heard = Channel.CreateUnbounded<Utterance>();
        private readonly TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // how long the phone gets to answer
        private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(5);

        private volatile TaskCompletionSource<int>? dropping;
        private volatile bool isThinking;
        private VoiceState? shownState;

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
            talk.Heard += utterance => heard.Writer.TryWrite(utterance);
        }

        public event Action<int>? Ended;

        /// <summary>Completes when nothing is being done for this phone any more.</summary>
        public Task Finished => finished.Task;

        /// <summary>
        /// Plays with this phone until it's gone or the game has ended.
        /// </summary>
        public async Task PlayAsync(VoiceGame game)
        {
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

            await foreach (Utterance utterance in heard.Reader.ReadAllAsync())
            {
                // the app's own voice, or "stop"
                if (utterance.WhileSpeaking)
                {
                    continue;
                }

                isThinking = true;
                await ShowStateAsync();

                SpokenLine line = await game.HandleAsync(utterance);

                if (line.Kind != SpokenKind.Rejected)
                {
                    talk.LearnVoice(utterance);
                }

                isThinking = false;
                await ShowStateAsync();

                if (game.IsFinished)
                {
                    await ShowAsync(VoiceText.Info, "The game has ended.");

                    break;
                }
            }

            connection.Dispose();

            await receiving;
        }

        /// <summary>Has the phone say something, after what it's saying already. Returns when it has, or was stopped.</summary>
        public Task SayAsync(string text) => talk.SayAsync(text);

        public Task ShowAsync(VoiceText kind, string text) =>
            SendAsync(connection.SendAsync(VoiceMessage.Text, (int)kind, text));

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

                await ShowAsync(VoiceText.Info, voice.IsLoaded ? $"The voice couldn't be changed. {problem}"
                                                               : $"This is the phone's own voice. {problem}");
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
