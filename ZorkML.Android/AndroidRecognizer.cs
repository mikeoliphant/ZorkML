using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Android.Content;
using Android.OS;
using Android.Speech;
using ZorkML.Recognition;
using Encoding = Android.Media.Encoding;

namespace ZorkML.Android
{
    /// <summary>
    /// Android's own speech recognition, on the phone itself: nothing that's said leaves it. It's given what the app has heard,
    /// instead of listening itself, which it can do from Android 13 on. Not every phone has it.
    /// </summary>
    [SupportedOSPlatform("android33.0")]
    public class AndroidRecognizer(Context context) : IRecognizer
    {
        private const string Language = "en-US";

        // much longer than it takes, for when it never answers
        private static readonly TimeSpan MaxTime = TimeSpan.FromSeconds(15);

        // how many words it's told, if any
        private const int MaxWords = 100;

        // it wants to hear that the speech has ended
        private const float SilenceAfter = 0.5f;

        // Android wants all calls on the main thread
        private readonly Handler main = new(Looper.MainLooper!);

        private SpeechRecognizer? recognizer;

        /// <summary>Whether it's told which words are likely, to prefer them. Off, as it hardly helped when it was tried: "enter shack" was
        /// still often missed, and "frotz" always.</summary>
        public bool UsesWords { get; init; }

        public bool UsesCurrentWords => UsesWords;

        /// <summary>Whether this phone has it.</summary>
        public static bool IsAvailable(Context context) => SpeechRecognizer.IsOnDeviceRecognitionAvailable(context);

        /// <param name="hints">Only the words are of use to it, if it's to use them (<see cref="UsesWords"/>).</param>
        public async Task<string> RecognizeAsync(float[] speech, RecognizerHints hints)
        {
            ParcelFileDescriptor[] pipe = ParcelFileDescriptor.CreatePipe()!;

            using ParcelFileDescriptor source = pipe[0];

            TaskCompletionSource<string> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

            // the pipe is much smaller than the sound, so this goes on while it's listening
            Task writing = Task.Run(() => Write(speech, pipe[1]));

            main.Post(() =>
            {
                try
                {
                    Start(source, UsesWords ? hints.Likeliest(MaxWords) : [], answer);
                }
                catch (Exception ex)
                {
                    answer.TrySetException(ex);
                }
            });

            try
            {
                return await answer.Task.WaitAsync(MaxTime);
            }
            catch (TimeoutException)
            {
                main.Post(Close);

                throw new InvalidOperationException("Android's speech recognition doesn't answer.");
            }
            catch
            {
                // a new one for the next utterance
                main.Post(Close);

                throw;
            }
            finally
            {
                // if it didn't want all of the sound, this ends the writing
                source.Close();

                await writing;
            }
        }

        public void Dispose() => main.Post(Close);

        private void Start(ParcelFileDescriptor source, IReadOnlyList<string> words, TaskCompletionSource<string> answer)
        {
            recognizer ??= SpeechRecognizer.CreateOnDeviceSpeechRecognizer(context)!;

            Intent intent = CreateIntent();

            intent.PutExtra(RecognizerIntent.ExtraAudioSource, source);
            intent.PutExtra(RecognizerIntent.ExtraAudioSourceChannelCount, 1);
            intent.PutExtra(RecognizerIntent.ExtraAudioSourceEncoding, (int)Encoding.Pcm16bit);
            intent.PutExtra(RecognizerIntent.ExtraAudioSourceSamplingRate, SpeechAudio.SampleRate);

            if (words.Count > 0)
            {
                intent.PutStringArrayListExtra(RecognizerIntent.ExtraBiasingStrings, [.. words]);
            }

            recognizer.SetRecognitionListener(new Listener(answer, Download));
            recognizer.StartListening(intent);
        }

        /// <summary>Has Android download the language, which may ask the player first.</summary>
        private void Download() => recognizer?.TriggerModelDownload(CreateIntent());

        private void Close()
        {
            recognizer?.Destroy();
            recognizer = null;
        }

        private static Intent CreateIntent()
        {
            Intent intent = new(RecognizerIntent.ActionRecognizeSpeech);

            intent.PutExtra(RecognizerIntent.ExtraLanguageModel, RecognizerIntent.LanguageModelFreeForm);
            intent.PutExtra(RecognizerIntent.ExtraLanguage, Language);
            intent.PutExtra(RecognizerIntent.ExtraPartialResults, true);

            return intent;
        }

        private static void Write(float[] speech, ParcelFileDescriptor to)
        {
            short[] samples = new short[speech.Length + (int)(SilenceAfter * SpeechAudio.SampleRate)];

            SpeechAudio.ToShorts(speech, samples);

            using ParcelFileDescriptor.AutoCloseOutputStream stream = new(to);

            try
            {
                stream.Write(MemoryMarshal.AsBytes<short>(samples).ToArray());
            }
            catch (Java.IO.IOException)
            {
                // it has stopped listening
            }
            finally
            {
                // Disposing doesn't close it, and without its end, the recognizer waits for more
                stream.Close();
            }
        }

        /// <summary>
        /// Google's recognizer gives the text as partial results, the last of them marked as final, one for each piece of the
        /// speech. The result itself is empty then.
        /// </summary>
        /// <param name="download">Gets the language, if it isn't there.</param>
        private class Listener(TaskCompletionSource<string> answer, Action download) : Java.Lang.Object, IRecognitionListener
        {
            // Android has no name for it
            private const string IsFinal = "final_result";

            private readonly List<string> pieces = [];
            private string unfinished = "";

            // all of it that came before the result
            private string TextSoFar => string.Join(" ", pieces.Append(unfinished).Where(piece => piece.Length > 0));

            public void OnPartialResults(Bundle? partialResults)
            {
                string text = TextOf(partialResults);

                if (partialResults?.GetBoolean(IsFinal) == true)
                {
                    pieces.Add(text);
                    unfinished = "";

                    return;
                }

                unfinished = text;
            }

            public void OnResults(Bundle? results) => answer.TrySetResult(TextOf(results) is { Length: > 0 } text ? text : TextSoFar);

            private static string TextOf(Bundle? results) =>
                results?.GetStringArrayList(SpeechRecognizer.ResultsRecognition)?.FirstOrDefault()?.Trim() ?? "";

            public void OnError(SpeechRecognizerError error)
            {
                // a noise, or at least the end of it was
                if (error is SpeechRecognizerError.NoMatch or SpeechRecognizerError.SpeechTimeout)
                {
                    answer.TrySetResult(TextSoFar);

                    return;
                }

                if (error == SpeechRecognizerError.LanguageUnavailable)
                {
                    download();

                    answer.TrySetException(new InvalidOperationException("Android has to download English for its speech recognition first."));

                    return;
                }

                answer.TrySetException(new InvalidOperationException($"Android's speech recognition failed: {error}."));
            }

            public void OnBeginningOfSpeech()
            {
            }

            public void OnBufferReceived(byte[]? buffer)
            {
            }

            public void OnEndOfSpeech()
            {
            }

            public void OnEvent(int eventType, Bundle? parameters)
            {
            }

            public void OnReadyForSpeech(Bundle? parameters)
            {
            }

            public void OnRmsChanged(float level)
            {
            }
        }

    }
}
