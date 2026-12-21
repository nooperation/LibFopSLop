using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// floater_voice_volume (llfloatervoicevolume.cpp:140-196): one resident's voice volume and voice mute. The slider uses
    /// the official 0..1 scale shown as 0-100 with 50 = normal; while voice is muted the slider is disabled and reads 0.
    /// </summary>
    public partial class VoiceVolumeWindow : Window
    {
        private readonly MainViewModel? _viewModel;
        private readonly Guid _agentId;
        private readonly string _name = string.Empty;
        private bool _updating;

        public VoiceVolumeWindow()
        {
            InitializeComponent();
        }

        public VoiceVolumeWindow(MainViewModel viewModel, Guid agentId, string name)
            : this()
        {
            _viewModel = viewModel;
            _agentId = agentId;
            _name = name;
            Title = $"Voice volume: {name}";
            NameText.Text = name;
            UpdateControls();
            Opened += (_, _) => VolumeSlider.Focus();
        }

        private void UpdateControls()
        {
            if (_viewModel is null)
            {
                return;
            }

            _updating = true;
            var muted = _viewModel.IsVoiceSpeakerMuted(_agentId);
            var linden = _name.EndsWith(" Linden", StringComparison.Ordinal);
            MuteButton.IsChecked = muted;
            MuteButton.IsEnabled = !linden;
            MuteButton.Content = muted ? "Unmute voice" : "Mute voice";
            VolumeSlider.IsEnabled = !muted;
            VolumeSlider.Value = muted ? 0 : Math.Round(_viewModel.GetVoiceSpeakerVolume(_agentId) * 100);
            VolumeText.Text = $"{VolumeSlider.Value:0}";
            StateText.Text = muted
                ? "Their voice is muted. You will not hear them until you unmute."
                : "50 is normal. Changes are remembered for this person.";
            _updating = false;
        }

        private void OnVolumeChanged(object? sender, RangeBaseValueChangedEventArgs e)
        {
            VolumeText.Text = $"{e.NewValue:0}";
            if (_updating == false && _viewModel is not null)
            {
                _viewModel.SetVoiceSpeakerVolume(_agentId, e.NewValue / 100d);
            }
        }

        private void OnResetClick(object? sender, RoutedEventArgs e)
        {
            VolumeSlider.Value = 50;
        }

        private async void OnMuteClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is null)
            {
                return;
            }

            MuteButton.IsEnabled = false;
            try
            {
                await _viewModel.ToggleVoiceSpeakerMuteAsync(_agentId, _name);
            }
            catch (Exception error) when (error is InvalidOperationException or LibFopSLop.Client.MuteListException or TimeoutException)
            {
                StateText.Text = $"Could not change the mute: {error.Message}";
            }

            UpdateControls();
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
