using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>
    /// The legacy profile text the viewer still requests over UDP for its legacy profile panel. Modern details come from the
    /// AgentProfile capability (<see cref="AvatarClient.GetProfileAsync"/>); this reply carries the older about/flags set.
    /// </summary>
    public sealed record LegacyAvatarProfile(
        Guid AvatarId,
        Guid ImageId,
        Guid FirstLifeImageId,
        Guid PartnerId,
        string AboutText,
        string FirstLifeAboutText,
        string BornOn,
        string ProfileUrl,
        byte CharterMemberIndex,
        string CharterMemberText,
        uint Flags);

    /// <summary>One group another resident lists in their profile, with the title they use in it.</summary>
    public sealed record LegacyAvatarGroup(ulong GroupPowers, bool AcceptNotices, string GroupTitle, Guid GroupId, string GroupName, Guid GroupInsigniaId);

    /// <summary>The groups another resident lists, from AvatarGroupsReply (sent alongside AvatarPropertiesReply).</summary>
    public sealed record LegacyAvatarGroups(Guid AvatarId, IReadOnlyList<LegacyAvatarGroup> Groups, bool ListInProfile);

    /// <summary>Published when an AvatarGroupsReply arrives.</summary>
    public sealed record AvatarGroupsEvent(LegacyAvatarGroups Groups) : ClientEvent;

    /// <summary>Published when an AvatarPropertiesReply arrives.</summary>
    public sealed record LegacyAvatarProfileEvent(LegacyAvatarProfile Profile) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, TaskCompletionSource<LegacyAvatarProfile>> _legacyProfiles = new();

        /// <summary>Requests the legacy profile text through AvatarPropertiesRequest and waits for the matching reply.</summary>
        public async Task<LegacyAvatarProfile> GetLegacyAvatarProfileAsync(Guid avatarId, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(avatarId, Guid.Empty);
            var login = _login!;
            var received = new TaskCompletionSource<LegacyAvatarProfile>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_legacyProfiles.TryAdd(avatarId, received) == false)
            {
                throw new ObjectException("LegacyProfileRequestInProgress", avatarId);
            }

            try
            {
                await SendRawAsync(MessageId.AvatarPropertiesRequest, SimMessages.AvatarPropertiesRequest(login.Agent, login.Session, avatarId), true, false, token).ConfigureAwait(false);
                var context = GetRegionContext();
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(linked.Token, deadline.Token);
                try
                {
                    return await received.Task.WaitAsync(stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && linked.IsCancellationRequested == false)
                {
                    throw new ObjectException("LegacyProfileTimeout", avatarId);
                }
            }
            finally
            {
                _legacyProfiles.TryRemove(avatarId, out _);
            }
        }

        /// <summary>
        /// Requests another resident's listed groups. The simulator sends AvatarGroupsReply alongside the legacy profile
        /// reply, so this reuses AvatarPropertiesRequest and waits for the groups message only.
        /// </summary>
        public async Task<LegacyAvatarGroups> GetLegacyAvatarGroupsAsync(Guid avatarId, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(avatarId, Guid.Empty);
            var login = _login!;
            using var subscription = _events.Subscribe<AvatarGroupsEvent>(4);
            await SendRawAsync(MessageId.AvatarPropertiesRequest, SimMessages.AvatarPropertiesRequest(login.Agent, login.Session, avatarId), true, false, token).ConfigureAwait(false);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                await foreach (var update in subscription.ReadAllAsync(linked.Token).ConfigureAwait(false))
                {
                    if (update.Groups.AvatarId == avatarId)
                    {
                        return update.Groups;
                    }
                }

                throw new ObjectException("AvatarGroupsClosed", avatarId);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                throw new ObjectException("AvatarGroupsTimeout", avatarId);
            }
        }

        private void ObserveAvatarGroups(Packet packet, LoginData login)
        {
            if (SimMessages.TryReadAvatarGroupsReply(packet.Body, out var read) == false || read.AgentId != login.Agent)
            {
                return;
            }

            var groups = read.Groups
                .Select(row => new LegacyAvatarGroup(row.GroupPowers, row.AcceptNotices, row.GroupTitle, row.GroupId, row.GroupName, row.GroupInsigniaId))
                .ToArray();
            _events.TryWrite(new AvatarGroupsEvent(new LegacyAvatarGroups(read.AvatarId, groups, read.ListInProfile)));
        }

        private void ObserveLegacyAvatarProfile(Packet packet, LoginData login)
        {
            if (SimMessages.TryReadLegacyAvatarProfile(packet.Body, out var read) == false || read.AgentId != login.Agent)
            {
                return;
            }

            var profile = new LegacyAvatarProfile(
                read.AvatarId,
                read.ImageId,
                read.FirstLifeImageId,
                read.PartnerId,
                read.AboutText,
                read.FirstLifeAboutText,
                read.BornOn,
                read.ProfileUrl,
                read.CharterMemberIndex,
                read.CharterMemberText,
                read.Flags);
            if (_legacyProfiles.TryGetValue(read.AvatarId, out var waiting) == true)
            {
                waiting.TrySetResult(profile);
                return;
            }

            _events.TryWrite(new LegacyAvatarProfileEvent(profile));
        }
    }
}
