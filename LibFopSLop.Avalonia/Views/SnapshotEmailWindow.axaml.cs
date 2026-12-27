using Avalonia.Controls;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Sends a snapshot by email (llpanelsnapshotpostcard.cpp). Closes with what to say about it, or null.</summary>
    public partial class SnapshotEmailWindow : Window
    {
        // LastPostcardRecipient, but only until the program ends: an address does not belong in a settings file
        private static string s_lastRecipients = string.Empty;

        private readonly MainViewModel? _owner;
        private readonly WorldViewportCapture? _capture;
        private readonly SnapshotPlace? _place;
        private readonly int _quality;
        private bool _busy;

        public SnapshotEmailWindow()
        {
            InitializeComponent();
        }

        public SnapshotEmailWindow(MainViewModel owner, WorldViewportCapture capture, SnapshotPlace place, int quality)
            : this()
        {
            _owner = owner;
            _capture = capture;
            _place = place;
            _quality = quality;
            ToBox.Text = s_lastRecipients;
            FromBox.Text = owner.SelfName;
            SubjectBox.Text = SnapshotSharing.DefaultSubject;
            MessageBox.PlaceholderText = SnapshotSharing.DefaultMessage;
            SendButton.Click += async (_, _) => await SendAsync();
            CancelButton.Click += (_, _) => Close(null);
            Closing += (_, e) => e.Cancel = _busy;
            Opened += (_, _) => ToBox.Focus();
        }

        private static string OrDefault(string? text, string other) => string.IsNullOrWhiteSpace(text) ? other : text;

        private async Task SendAsync()
        {
            if (_busy)
            {
                return;
            }

            var to = ToBox.Text ?? string.Empty;
            if (SnapshotSharing.AreRecipients(to) == false)
            {
                Status.Text = "Write a valid email address. Put commas between several.";
                ToBox.Focus();
                return;
            }

            _busy = true;
            SendButton.IsEnabled = CancelButton.IsEnabled = false;
            Status.Text = "Sending…";
            var jpeg = await Task.Run(() => SnapshotEncoder.Encode(_capture!, SnapshotFormat.Jpeg, _quality));
            var error = await _owner!.EmailSnapshotAsync(
                jpeg,
                _place!,
                to,
                OrDefault(FromBox.Text, _owner.SelfName),
                OrDefault(SubjectBox.Text, SnapshotSharing.DefaultSubject),
                OrDefault(MessageBox.Text, SnapshotSharing.DefaultMessage));
            _busy = false;
            if (error is null)
            {
                s_lastRecipients = to;
                Close("The email was handed to Second Life.");
                return;
            }

            SendButton.IsEnabled = CancelButton.IsEnabled = true;
            Status.Text = error;
        }
    }
}
