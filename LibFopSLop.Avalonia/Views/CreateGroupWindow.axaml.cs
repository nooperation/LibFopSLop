using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>A new group (LLPanelGroupCreate). The fee is asked about before anything is sent.</summary>
    public partial class CreateGroupWindow : Window
    {
        private readonly MainViewModel? _owner;
        private bool _isSending;

        public CreateGroupWindow()
        {
            InitializeComponent();
        }

        public CreateGroupWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            Insignia.Attach(owner, Guid.Empty);
            CostText.Text = Cost is { } cost
                ? $"Creating a group costs L${cost}."
                : "Creating a group costs a fee.";
            Opened += (_, _) => NameBox.Focus();
            UnsavedChanges.Guard(this, () => string.IsNullOrWhiteSpace(CharterBox.Text) ? null : "The charter is");
        }

        private int? Cost => _owner?.Client?.Uploads.Benefits?.CreateGroupCost;

        private bool? IsModerate => ModerateContent.IsChecked == true ? true : GeneralContent.IsChecked == true ? false : null;

        private async void OnCreateClick(object? sender, RoutedEventArgs e)
        {
            if (_isSending || _owner is not { } owner)
            {
                return;
            }

            if (owner.Client is not { } client || owner.IsConnected == false)
            {
                StatusText.Text = "Not connected.";
                return;
            }

            var name = (NameBox.Text ?? string.Empty).Trim();
            var charter = (CharterBox.Text ?? string.Empty).ReplaceLineEndings("\n");
            if (GroupCreationForm.Check(name, charter, IsModerate, owner.Groups.Count, client.Groups.MembershipLimit, Cost, owner.Balance) is { } problem)
            {
                StatusText.Text = problem;
                return;
            }

            // Set before the question: a second click must not ask, and pay, twice
            _isSending = true;
            Fields.IsEnabled = false;
            CreateButton.IsEnabled = false;
            StatusText.Text = string.Empty;
            try
            {
                var confirm = new ConfirmWindow("Create a group?", GroupCreationForm.Question(name, Cost, owner.Balance), Cost is { } cost ? $"Create group for L${cost}" : "Create group", "Cancel");
                if (await confirm.ShowDialog<bool?>(this) == true)
                {
                    await SendAsync(owner, client, name, charter);
                }
            }
            finally
            {
                _isSending = false;
                Fields.IsEnabled = true;
                CreateButton.IsEnabled = true;
            }
        }

        private async Task SendAsync(MainViewModel owner, SecondLifeClient client, string name, string charter)
        {
            StatusText.Text = "Creating the group…";
            GroupCreationResult result;
            try
            {
                result = await client.Groups.CreateAsync(
                    name,
                    charter,
                    ShowInSearch.IsChecked == true,
                    Insignia.PictureId,
                    (int)Math.Clamp(Fee.Value ?? 0, 0, 99999),
                    OpenEnrollment.IsChecked == true,
                    allowPublish: false,
                    maturePublish: IsModerate == true,
                    owner.SessionToken);
            }
            catch (GroupException error) when (error.Code == "GroupCreationTimeout")
            {
                StatusText.Text = "The grid did not answer. The group may exist all the same: look at your groups and your balance before you try again.";
                owner.RefreshBalance();
                return;
            }
            catch (Exception exception)
            {
                StatusText.Text = $"The group was not created: {ErrorText.Describe(exception)}";
                return;
            }

            DiagnosticsHub.Record("group", "Group creation answered.", new { name, result.Success, result.GroupId, result.Message });
            owner.RefreshBalance();
            if (result.Success == false)
            {
                StatusText.Text = result.Message.Length == 0 ? "The grid refused to create the group." : $"The group was not created: {result.Message}";
                return;
            }

            owner.Announcer.Announce($"The group {name} is created. Invite somebody within 48 hours.", AnnouncementPriority.Assertive);
            owner.RequestGroupInfo(result.GroupId, name);
            UnsavedChanges.CloseWithoutAsking(this);
        }

        private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
    }
}
