using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Finding a group and joining it.</summary>
    public sealed partial class MainViewModel
    {
        public async Task<IReadOnlyList<DirectoryGroup>> FindGroupsAsync(string wanted, CancellationToken token)
        {
            var client = _session.Client ?? throw new InvalidOperationException("Not connected.");
            return await client.Directory.FindGroupsAsync(wanted, cancellationToken: token).ConfigureAwait(true);
        }

        /// <summary>Asks first, with the price. False when the user did not want to; a refusal by the grid throws.</summary>
        public async Task<bool> JoinGroupAsync(Guid groupId, string groupName, int fee)
        {
            if (_session.Client is not { } client || ConfirmAsync is null)
            {
                return false;
            }

            if (await ConfirmAsync($"Join {groupName}?", JoinQuestion(fee)).ConfigureAwait(true) == false)
            {
                return false;
            }

            var result = await client.Groups.JoinAsync(groupId, fee, _sessionLifetime.Token).ConfigureAwait(true);
            if (result.Success == false)
            {
                throw new GroupException("GroupJoinRefused");
            }

            return true;
        }

        internal static string JoinQuestion(int fee) => fee > 0 ? $"Joining costs L${fee:N0}." : "Joining is free. You will get its chat and notices.";
    }
}
