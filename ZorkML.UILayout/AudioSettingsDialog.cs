using System.Diagnostics;
using AudioIOSharp;
using AudioIOSharp.UILayout;
using UILayout;

namespace ZorkML.UILayout
{
    /// <summary>Chooses the audio device: AudioIOSharp's panel, once the device is open.</summary>
    public class AudioSettingsDialog : PopupWrapper
    {
        private const float Width = 600;
        private const float Height = 520;

        private readonly VoiceControl voice;
        private readonly Task<AudioEngine> opening;
        private readonly Stopwatch sinceTick = Stopwatch.StartNew();

        private AudioSettingsPanel? panel;
        private bool hasFailed;

        public AudioSettingsDialog(VoiceControl voice)
            : base(CreateMessage("Opening the audio device..."))
        {
            this.voice = voice;

            DesiredWidth = Width;
            DesiredHeight = Height;
            HorizontalAlignment = EHorizontalAlignment.Center;
            VerticalAlignment = EVerticalAlignment.Center;

            opening = voice.BeginAudioSettingsAsync();
        }

        public override void HandleInput(InputManager inputManager)
        {
            base.HandleInput(inputManager);

            if (inputManager.WasPressed("Cancel"))
            {
                Close();

                return;
            }

            if (panel == null && opening.IsCompletedSuccessfully)
            {
                ShowPanel(opening.Result);
            }
            else if (opening.IsFaulted && !hasFailed)
            {
                hasFailed = true;

                Child = CreateMessage($"{opening.Exception.InnerException?.Message} Esc closes this.");

                Layout.Current.UpdateLayout();
            }

            panel?.Tick(sinceTick.Elapsed.TotalSeconds);

            sinceTick.Restart();
        }

        private static TextBlock CreateMessage(string text) => new(text)
        {
            HorizontalAlignment = EHorizontalAlignment.Center,
            VerticalAlignment = EVerticalAlignment.Center,
            TextColor = Layout.Current.Theme.MutedText,
        };

        private void ShowPanel(AudioEngine engine)
        {
            panel = new AudioSettingsPanel(engine, voice.AudioClient, new AudioSettingsPanelOptions
            {
                Applied = voice.SetAudioConfig,
                Close = Close,
            });

            Child = panel;

            panel.Refresh();

            Layout.Current.UpdateLayout();
        }

        private void Close()
        {
            Layout.Current.ClosePopup(this);

            voice.EndAudioSettings();
        }
    }
}
