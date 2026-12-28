using Android.Content;
using Android.OS;
using ZorkML.UILayout;
using Android.Speech.Tts;

namespace ZorkML.Android
{
    /// <summary>Android's own voice, reading texts that each have a number.</summary>
    public class Speaker : UtteranceProgressListener, TextToSpeech.IOnInitListener, IPhoneVoice
    {
        // after a heading, such as a room's name
        private const long HeadingPauseMilliseconds = 800;

        private readonly TextToSpeech speech;
        private readonly Lock speechLock = new();

        // what's to be said once the voice is ready, which takes a moment
        private readonly List<(int Number, string Text)> waiting = [];

        private bool isReady;
        private bool hasFailed;

        // the text being said, and whether that's the case. Its parts have ids: its number, and "+" if there's more of it.
        private int current;
        private bool isSpeaking;

        public Speaker(Context context)
        {
            speech = new TextToSpeech(context, this);
        }

        /// <summary>Raised when a text has been said, was stopped, or couldn't be said. On any thread.</summary>
        public event Action<int>? Ended;

        /// <summary>Raised when there's no voice.</summary>
        public event Action<string>? Failed;

        public bool IsSpeaking
        {
            get
            {
                lock (speechLock)
                {
                    return isSpeaking;
                }
            }
        }

        public void OnInit(OperationResult status)
        {
            List<(int Number, string Text)> texts;

            lock (speechLock)
            {
                isReady = status == OperationResult.Success;
                hasFailed = !isReady;

                texts = [.. waiting];
                waiting.Clear();
            }

            if (isReady)
            {
                // the games are in English, whatever the phone is in
                speech.SetLanguage(Java.Util.Locale.Us);
                speech.SetOnUtteranceProgressListener(this);
            }
            else
            {
                Failed?.Invoke("Android has no voice to read with. Install one in its text-to-speech settings.");
            }

            foreach ((int number, string text) in texts)
            {
                Say(number, text);
            }
        }

        /// <param name="text">A heading in it has an empty line after it.</param>
        public void Say(int number, string text)
        {
            lock (speechLock)
            {
                if (!isReady && !hasFailed)
                {
                    waiting.Add((number, text));

                    return;
                }

                current = number;
                isSpeaking = isReady;
            }

            if (hasFailed)
            {
                Ended?.Invoke(number);

                return;
            }

            // an empty one is a pause
            List<string> parts = [];

            foreach (string block in text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
            {
                if (parts.Count > 0)
                {
                    parts.Add("");
                }

                parts.AddRange(Split(block, TextToSpeech.MaxSpeechInputLength - 1));
            }

            for (int i = 0; i < parts.Count; i++)
            {
                string id = (i == parts.Count - 1) ? $"{number}" : $"{number}+";

                OperationResult result = parts[i].Length == 0
                    ? speech.PlaySilentUtterance(HeadingPauseMilliseconds, QueueMode.Add, id)
                    : speech.Speak(parts[i], QueueMode.Add, Bundle.Empty, id);

                if (result != OperationResult.Success)
                {
                    End(number);

                    return;
                }
            }
        }

        /// <summary>Stops at once. What was being said counts as ended.</summary>
        public void StopSpeaking()
        {
            List<(int Number, string Text)> unsaid;
            int number;

            lock (speechLock)
            {
                unsaid = [.. waiting];
                waiting.Clear();

                number = current;
            }

            speech.Stop();

            End(number);

            foreach ((int unsaidNumber, _) in unsaid)
            {
                Ended?.Invoke(unsaidNumber);
            }
        }

        // once for each text, whoever is first to say that it has ended
        private void End(int number)
        {
            lock (speechLock)
            {
                if (!isSpeaking || number != current)
                {
                    return;
                }

                isSpeaking = false;
            }

            Ended?.Invoke(number);
        }

        public override void OnStart(string? utteranceId)
        {
        }

        public override void OnDone(string? utteranceId)
        {
            if (int.TryParse(utteranceId, out int number))
            {
                End(number);
            }
        }

        [Obsolete("Android calls the other one, but this is the one that has to be there.")]
        public override void OnError(string? utteranceId) => OnDone(utteranceId?.TrimEnd('+'));

        public override void OnError(string? utteranceId, TextToSpeechError errorCode) => OnDone(utteranceId?.TrimEnd('+'));

        /// <summary>Android only takes so much at once. Cut between lines or, failing that, words.</summary>
        private static List<string> Split(string text, int maxLength)
        {
            List<string> parts = [];

            while (text.Length > maxLength)
            {
                int end = text.LastIndexOf('\n', maxLength);

                if (end <= 0)
                {
                    end = text.LastIndexOf(' ', maxLength);
                }

                if (end <= 0)
                {
                    end = maxLength;
                }

                parts.Add(text[..end]);
                text = text[end..].TrimStart();
            }

            parts.Add(text);

            return parts;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                speech.Shutdown();
                speech.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
