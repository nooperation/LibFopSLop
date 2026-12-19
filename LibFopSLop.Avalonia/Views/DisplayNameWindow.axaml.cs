using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// Change Display Name (DN1, <c>LLFloaterDisplayName</c>, llfloaterdisplayname.cpp): the new name typed twice, the
    /// once-a-week lockout from the name's next-update time, and Reset to the username. Unlike the official floater,
    /// which hides at once and reports through a notification, the window stays open and shows the grid's answer.
    /// </summary>
    public partial class DisplayNameWindow : Window
    {
        private readonly MainViewModel? _viewModel;
        private readonly CancellationTokenSource _closing = new();
        private AvatarDisplayName? _current;
        private bool _lockedOut;
        private bool _saving;

        public DisplayNameWindow()
        {
            InitializeComponent();
            InfoText.Text = DisplayNameForm.InfoText;
        }

        public DisplayNameWindow(MainViewModel viewModel)
            : this()
        {
            _viewModel = viewModel;
            Closed += (_, _) => _closing.Cancel();
            NameLoaded = LoadAsync();
        }

        /// <summary>The first name lookup; diagnostics wait on it before typing.</summary>
        public Task NameLoaded { get; } = Task.CompletedTask;

        public AvatarDisplayName? Current => _current;

        public bool IsLockedOut => _lockedOut;

        public string Status => StatusText.Text ?? string.Empty;

        private async Task LoadAsync()
        {
            SetEditable(false);
            StatusText.Text = "Loading your display name…";
            try
            {
                if (_viewModel?.Client is not { } client)
                {
                    StatusText.Text = "Not connected.";
                    return;
                }

                var info = await client.Names.GetOwnAsync(_closing.Token).ConfigureAwait(true);
                _current = info.Name;
                CurrentText.Text = $"Current: {info.Name.DisplayName} ({info.Name.Username})";
                _lockedOut = DisplayNameForm.IsLockedOut(info.Name.NextUpdate, DateTimeOffset.UtcNow);
                if (_lockedOut)
                {
                    LockoutText.Text = DisplayNameForm.LockoutText(info.Name.NextUpdate!.Value);
                    LockoutText.IsVisible = true;
                }

                StatusText.Text = info.CanSet ? string.Empty : "This region does not offer display name changes.";
                // The official lockout disables both boxes and Save; Reset can still enable Save.
                NameBox.IsEnabled = _lockedOut == false;
                ConfirmBox.IsEnabled = _lockedOut == false;
                SaveButton.IsEnabled = _lockedOut == false && info.CanSet;
                ResetButton.IsEnabled = true;
                (_lockedOut ? (Control)ResetButton : NameBox).Focus();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception) when (exception is GridException or InvalidOperationException)
            {
                StatusText.Text = "Could not read your display name.";
            }
        }

        private void SetEditable(bool enabled)
        {
            NameBox.IsEnabled = enabled;
            ConfirmBox.IsEnabled = enabled;
            SaveButton.IsEnabled = enabled;
            ResetButton.IsEnabled = enabled;
        }

        /// <summary>Fills both boxes (diagnostics).</summary>
        public void SetNames(string name, string confirm)
        {
            NameBox.Text = name;
            ConfirmBox.Text = confirm;
        }

        /// <summary>
        /// <c>onReset</c>: the username goes into the name box; locked out, into both boxes with Save enabled, otherwise
        /// the confirm box is cleared and focused.
        /// </summary>
        public void ResetToUsername()
        {
            if (_current is not { } current)
            {
                return;
            }

            NameBox.Text = current.Username;
            if (_lockedOut)
            {
                ConfirmBox.Text = current.Username;
                SaveButton.IsEnabled = true;
            }
            else
            {
                ConfirmBox.Text = string.Empty;
                ConfirmBox.Focus();
            }
        }

        /// <summary>Checks the boxes and sends the change; returns the grid's outcome, or null when the form was invalid.</summary>
        public async Task<DisplayNameChangeResult?> SaveAsync()
        {
            if (_saving || _current is not { } current || _viewModel?.Client is not { } client)
            {
                return null;
            }

            var name = NameBox.Text ?? string.Empty;
            var check = DisplayNameForm.Check(name, ConfirmBox.Text, current.Username);
            if (check.Kind == DisplayNameSaveKind.Invalid)
            {
                StatusText.Text = check.Error;
                Record(current, check.Kind, name, null);
                return null;
            }

            _saving = true;
            SetEditable(false);
            StatusText.Text = "Saving…";
            DisplayNameChangeResult result;
            try
            {
                result = check.Kind == DisplayNameSaveKind.Reset
                    ? await client.Names.ResetOwnAsync(_closing.Token).ConfigureAwait(true)
                    : await client.Names.SetOwnAsync(name, _closing.Token).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (Exception exception) when (exception is GridException or InvalidOperationException or ArgumentException)
            {
                result = new DisplayNameChangeResult(DisplayNameChangeOutcome.NotAvailable, Reason: exception.Message);
            }
            finally
            {
                _saving = false;
            }

            StatusText.Text = DisplayNameForm.Describe(result, check.Kind == DisplayNameSaveKind.Reset ? current.Username : name, current.NextUpdate);
            if (result.Outcome == DisplayNameChangeOutcome.Confirmed)
            {
                NameBox.Text = string.Empty;
                ConfirmBox.Text = string.Empty;
                CurrentText.Text = $"Current: {(check.Kind == DisplayNameSaveKind.Reset ? current.Username : name)} ({current.Username})";
                ResetButton.IsEnabled = false;
            }
            else
            {
                SetEditable(_lockedOut == false);
                ResetButton.IsEnabled = true;
            }

            Record(current, check.Kind, name, result);
            return result;
        }

        private void Record(AvatarDisplayName current, DisplayNameSaveKind kind, string requested, DisplayNameChangeResult? result)
        {
            DiagnosticsHub.Record("display-name", "Display name save.", new
            {
                current = current.DisplayName,
                username = current.Username,
                nextUpdate = current.NextUpdate,
                lockedOut = _lockedOut,
                kind = kind.ToString(),
                requested,
                outcome = result?.Outcome.ToString(),
                status = result?.Status,
                reason = result?.Reason,
                message = StatusText.Text,
            });
        }

        private async void OnSaveClick(object? sender, RoutedEventArgs e) => await SaveAsync();

        private void OnResetClick(object? sender, RoutedEventArgs e) => ResetToUsername();

        private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
    }
}
