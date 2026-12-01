using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    public partial class FriendRightsWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly FriendViewModel? _friend;

        public FriendRightsWindow()
        {
            InitializeComponent();
        }

        public FriendRightsWindow(MainViewModel owner, FriendViewModel friend)
            : this()
        {
            _owner = owner;
            _friend = friend;
            Title = $"Friend rights — {friend.Name}";
            HeadingText.Text = $"Rights for {friend.Name}";
            OnlineCheck.IsChecked = (friend.RightsTo & 1) != 0;
            MapCheck.IsChecked = (friend.RightsTo & 2) != 0;
            ModifyCheck.IsChecked = (friend.RightsTo & 4) != 0;
            GrantedText.Text = DescribeGrantedToYou(friend.RightsFrom);
        }

        private async void OnSaveClick(object? sender, RoutedEventArgs e)
        {
            if (_owner?.Client is not { } client || _friend is null)
            {
                Close();
                return;
            }

            var mask = 0;
            if (OnlineCheck.IsChecked == true)
            {
                mask |= 1;
            }

            if (MapCheck.IsChecked == true)
            {
                mask |= 2;
            }

            if (ModifyCheck.IsChecked == true)
            {
                mask |= 4;
            }

            try
            {
                await client.Friends.GrantRightsAsync(_friend.AgentId, mask, _owner.SessionToken);
                _friend.UpdateRights((uint)mask, _friend.RightsFrom);
                _owner.Announcer.Announce($"Rights for {_friend.Name} saved.", AnnouncementPriority.Polite);
                Close();
            }
            catch (Exception exception)
            {
                ErrorLabel.Text = ErrorText.Describe(exception);
                ErrorLabel.IsVisible = true;
                _owner.Announcer.Announce(ErrorLabel.Text, AnnouncementPriority.Assertive);
            }
        }

        private void OnCancelClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }

        private static string DescribeGrantedToYou(uint rightsFrom)
        {
            var parts = new List<string>();
            if ((rightsFrom & 1) != 0)
            {
                parts.Add("see your online status");
            }

            if ((rightsFrom & 2) != 0)
            {
                parts.Add("see your map location");
            }

            if ((rightsFrom & 4) != 0)
            {
                parts.Add("modify your objects");
            }
            return parts.Count == 0
                ? "This friend has granted you no rights."
                : $"This friend has granted you the right to {string.Join(", ", parts)}.";
        }
    }
}
