using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>A group to set on an object. <see cref="Guid.Empty"/> is no group.</summary>
    public sealed record ObjectGroupChoice(Guid GroupId, string Name)
    {
        public override string ToString() => Name;
    }

    /// <summary>The group of an object and giving the object to it (LLPanelPermissions::onClickGroup and onClickDeedToGroup).</summary>
    public sealed partial class MainViewModel
    {
        public IReadOnlyList<ObjectGroupChoice> ObjectGroupChoices()
        {
            var choices = new List<ObjectGroupChoice> { new(Guid.Empty, "No group") };
            if (_session.Client is { } client)
            {
                choices.AddRange(client.Groups.Memberships
                    .Select(static membership => new ObjectGroupChoice(membership.GroupId, membership.Name))
                    .OrderBy(static choice => choice.Name, StringComparer.CurrentCultureIgnoreCase));
            }

            return choices;
        }

        public ulong GroupPowersIn(Guid groupId)
        {
            return _session.Client?.Groups.Memberships.FirstOrDefault(membership => membership.GroupId == groupId)?.GroupPowers ?? 0;
        }

        /// <summary>The group's name, or null when the grid does not tell it.</summary>
        public async Task<string?> FindGroupNameAsync(Guid groupId)
        {
            if (_session.Client is not { } client || groupId == Guid.Empty)
            {
                return null;
            }

            try
            {
                var name = client.Names.FindCachedGroupName(groupId)
                    ?? await client.Names.ResolveGroupNameAsync(groupId, _sessionLifetime.Token).ConfigureAwait(true);
                return string.IsNullOrWhiteSpace(name.Name) ? null : name.Name;
            }
            catch (Exception)
            {
                // The caller shows the group's id instead
                return null;
            }
        }

        public async Task<ObjectEditOutcome> SetObjectGroupAsync(IReadOnlyList<Guid> rootIds, Guid groupId)
        {
            if (_session.Client is not { } client)
            {
                return new ObjectEditOutcome(false, Error: "Not connected.");
            }

            try
            {
                await client.Objects.SetGroupsAsync(rootIds, groupId, _sessionLifetime.Token).ConfigureAwait(true);
                return CompleteEditAction("group", rootIds, null);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return CompleteEditAction("group", rootIds, ErrorText.Describe(exception));
            }
        }

        public async Task<ObjectEditOutcome> DeedObjectAsync(Guid rootId, Guid groupId)
        {
            if (_session.Client is not { } client)
            {
                return new ObjectEditOutcome(false, Error: "Not connected.");
            }

            try
            {
                await client.Objects.DelegateToGroupAsync(rootId, groupId, _sessionLifetime.Token).ConfigureAwait(true);
                return CompleteEditAction("deed", [rootId], null);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return CompleteEditAction("deed", [rootId], ErrorText.Describe(exception));
            }
        }
    }
}
