using System.Diagnostics;

namespace ZorkML.Narration
{
    /// <summary>
    /// Reads texts with an <see cref="IVoice"/>, one at a time: a sentence is made while the ones before it are played. When the
    /// voice is changed, what was made ahead with the old one is dropped, from the next sentence on, and made again.
    /// </summary>
    public class SpeechMaker(ISpeaker speaker)
    {
        // A heading stands out by these: the voice can't be told to emphasize something
        private const float HeadingGain = 1.4f;
        private const float PauseBeforeHeading = 0.4f;
        private const float PauseAfterHeading = 0.8f;

        // besides what the voice itself leaves after a sentence
        private const float PauseAfterParagraph = 0.4f;

        // How long before the sound runs out the next has to be there
        private const double SpareSeconds = 0.3;

        // how much sound is made ahead, at most
        private const double MaxSecondsAhead = 10;

        // A text is only completed when this much of it is left, as the voice can't be changed after that
        private const double SecondsLeftAtEnd = 0.5;

        // sound is handed over in pieces of this length, to notice a change in between
        private const double PieceSeconds = 0.1;

        // the voice's speed is measured with texts of at least this length: short ones take longer for each letter
        private const int MinMeasuredLength = 40;

        private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(20);

        // set from other threads; the rest belongs to the one that speaks
        private volatile ReadingSettings settings = new();
        private volatile bool isVoiceChanged;

        // how long the voice takes before the first sound, for each letter of a text; 0 until it's known
        private double secondsPerLetter;

        private readonly Stopwatch clock = new();
        private readonly List<Place> places = [];

        private IVoice voice = null!;
        private int number;
        private Func<bool> isOver = null!;

        // when what's been made so far will have been played
        private double soundEnd;

        // whether anything was handed over since the last place
        private bool hasPlayedSincePlace;

        // where to go on from, after a change of voice
        private Place? restart;

        /// <summary>Somewhere in the text that another voice can take over: the start of a sentence, or of a part of one.</summary>
        /// <param name="PartIndex">Of the text's <see cref="SpokenPart"/>s.</param>
        /// <param name="Rest">What was left to say of that.</param>
        /// <param name="SoundEnd">When the sound before it will have been played.</param>
        private record Place(int PartIndex, string Rest, double SoundEnd);

        /// <summary>How to read. Another narrator is heard from the next sentence on, the rest when it's made.</summary>
        public ReadingSettings Settings
        {
            get => settings;
            set
            {
                bool isOtherNarrator = value.Narrator != settings.Narrator;

                settings = value;

                if (isOtherNarrator)
                {
                    isVoiceChanged = true;
                }
            }
        }

        /// <summary>Says that the voice speaks with another model now, to have it heard from the next sentence on.</summary>
        /// <param name="newSettings">How to read with that one.</param>
        public void ChangeVoice(ReadingSettings newSettings)
        {
            settings = newSettings;

            // it's as fast as it is
            secondsPerLetter = 0;

            isVoiceChanged = true;
        }

        /// <summary>Speaks a text, playing it while it's being made. Returns shortly before all of it has been played.</summary>
        /// <param name="number">The text's, for the speaker.</param>
        /// <param name="isOver">Whether it was stopped.</param>
        public void Speak(IVoice voice, int number, string text, Func<bool> isOver)
        {
            this.voice = voice;
            this.number = number;
            this.isOver = isOver;

            places.Clear();
            clock.Restart();
            soundEnd = 0;
            restart = null;
            isVoiceChanged = false;

            try
            {
                List<SpokenPart> parts = [.. SentenceSplitter.Split(text, settings.IsJoined)];

                SpeakFrom(parts, 0, null);

                while (!isOver() && IsRestarting())
                {
                    Place from = restart!;

                    restart = null;

                    SpeakFrom(parts, from.PartIndex, from.Rest);
                }
            }
            finally
            {
                speaker.Complete(number);
            }
        }

        /// <summary>Waits until a text has nearly been played.</summary>
        /// <returns>Whether some of it has to be made again.</returns>
        private bool IsRestarting()
        {
            while (restart == null && !isOver() && soundEnd - clock.Elapsed.TotalSeconds > SecondsLeftAtEnd)
            {
                if (!TryGoBack())
                {
                    Thread.Sleep(PollInterval);
                }
            }

            return restart != null;
        }

        /// <summary>Speaks the parts from one on, until the end or a change of voice.</summary>
        /// <param name="rest">What's left of the first one; null for all of it.</param>
        private void SpeakFrom(List<SpokenPart> parts, int first, string? rest)
        {
            for (int i = first; i < parts.Count; i++)
            {
                SpokenPart part = parts[i];

                rest ??= part.Text;

                while (rest.Length > 0)
                {
                    MarkPlace(i, rest);

                    if (rest.Length == part.Text.Length && i > 0)
                    {
                        PlaySilence(part.IsHeading ? PauseBeforeHeading : parts[i - 1].EndsParagraph ? PauseAfterParagraph : 0);
                    }

                    string next = rest;
                    double untilSilence = soundEnd - clock.Elapsed.TotalSeconds - SpareSeconds;

                    rest = "";

                    // It would be silent in the middle of the text: better a part of the sentence in time
                    if (i > 0 && !part.IsHeading && secondsPerLetter > 0 && next.Length * secondsPerLetter > untilSilence)
                    {
                        (next, rest) = SentenceSplitter.Cut(next, (int)(Math.Max(0, untilSilence) / secondsPerLetter));
                    }

                    if (restart == null && !isOver())
                    {
                        SpeakPart(next, part.IsHeading ? HeadingGain : 1);
                    }

                    if (restart != null || isOver())
                    {
                        return;
                    }
                }

                if (part.IsHeading)
                {
                    PlaySilence(PauseAfterHeading);
                }

                if (restart != null)
                {
                    return;
                }

                rest = null;
            }
        }

        private void SpeakPart(string spoken, float gain)
        {
            Stopwatch making = Stopwatch.StartNew();
            bool hasSound = false;

            voice.Speak(spoken, settings.Narrator, samples =>
            {
                if (!hasSound && spoken.Length >= MinMeasuredLength)
                {
                    secondsPerLetter = making.Elapsed.TotalSeconds / spoken.Length;
                }

                hasSound = true;

                return Play(samples, gain);
            });
        }

        private void MarkPlace(int partIndex, string rest)
        {
            speaker.MarkPlace(number, places.Count);

            places.Add(new Place(partIndex, rest, soundEnd));
            hasPlayedSincePlace = false;
        }

        /// <summary>If the voice was changed: drops what was made with the old one, from the next place on.</summary>
        /// <returns>False if there's nothing to make again. The sentence being made then keeps its voice.</returns>
        private bool TryGoBack()
        {
            if (!isVoiceChanged)
            {
                return false;
            }

            isVoiceChanged = false;

            int place = speaker.DropFromNextPlace(number);

            // the last one can't be found there if nothing came after it
            if (place < 0 && !hasPlayedSincePlace)
            {
                place = places.Count - 1;
            }

            if (place < 0)
            {
                return false;
            }

            restart = places[place];
            soundEnd = restart.SoundEnd;
            places.RemoveRange(place, places.Count - place);

            return true;
        }

        private void PlaySilence(float seconds) => Play(new float[(int)(seconds * voice.SampleRate)], 1);

        /// <returns>False if no more of this is wanted.</returns>
        private bool Play(ReadOnlySpan<float> samples, float gain)
        {
            int pieceLength = (int)(PieceSeconds * voice.SampleRate);

            while (samples.Length > 0)
            {
                float[] piece = samples[..Math.Min(samples.Length, pieceLength)].ToArray();

                samples = samples[piece.Length..];

                do
                {
                    if (restart != null || isOver() || TryGoBack())
                    {
                        return false;
                    }
                }
                while (IsFarAhead());

                for (int i = 0; gain != 1 && i < piece.Length; i++)
                {
                    piece[i] = Math.Clamp(piece[i] * gain, -1f, 1f);
                }

                soundEnd = Math.Max(soundEnd, clock.Elapsed.TotalSeconds) + (double)piece.Length / voice.SampleRate;
                hasPlayedSincePlace = true;

                speaker.Play(number, voice.SampleRate, piece);
            }

            return true;
        }

        /// <summary>Whether enough was made ahead, after waiting a little if so.</summary>
        private bool IsFarAhead()
        {
            if (soundEnd - clock.Elapsed.TotalSeconds <= MaxSecondsAhead)
            {
                return false;
            }

            Thread.Sleep(PollInterval);

            return true;
        }
    }
}
