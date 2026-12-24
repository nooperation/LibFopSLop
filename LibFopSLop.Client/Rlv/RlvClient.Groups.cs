using LibFopSLop.Rlv;

namespace LibFopSLop.Client
{
    public sealed partial class RlvClient
    {
        /// <summary>A script may change the active group once a minute; the object holding <c>@setgroup</c> gets one more.</summary>
        private const long GroupChangeThrottleMilliseconds = 60_000;

        private readonly Lock _groupGate = new();
        private Guid? _rememberedGroup;
        private long _groupChangeAllowedAt;
        private Guid? _groupChangeExtraUsedBy;

        /// <summary>
        /// The reference's <c>@setgroup</c> throttle: one change per minute, and inside that minute one more for an
        /// object that holds <c>@setgroup</c> itself.
        /// </summary>
        internal bool TryTakeGroupChange(Guid sender)
        {
            lock (_groupGate)
            {
                var now = Environment.TickCount64;
                if (now >= _groupChangeAllowedAt)
                {
                    _groupChangeAllowedAt = now + GroupChangeThrottleMilliseconds;
                    _groupChangeExtraUsedBy = null;
                    return true;
                }

                if (_groupChangeExtraUsedBy is null && Permissions.IsRestrictedBy(RlvRestrictionType.SetGroup, sender) == true)
                {
                    _groupChangeExtraUsedBy = sender;
                    _groupChangeAllowedAt = now + GroupChangeThrottleMilliseconds;
                    return true;
                }

                return false;
            }
        }

        /// <summary>
        /// The reference's name match for <c>@setgroup</c>: a case-insensitive prefix, an exact match winning and
        /// otherwise the last partial match.
        /// </summary>
        internal static T? MatchByPrefix<T>(IEnumerable<T> candidates, Func<T, string> name, string prefix) where T : class
        {
            T? partial = null;
            foreach (var candidate in candidates)
            {
                var candidateName = name(candidate);
                if (candidateName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == false)
                {
                    continue;
                }

                if (candidateName.Length == prefix.Length)
                {
                    return candidate;
                }

                partial = candidate;
            }

            return partial;
        }

        /// <summary>Records the active group the user is allowed to have, which <c>@setgroup</c> puts back.</summary>
        internal void RememberActiveGroup(Guid groupId)
        {
            lock (_groupGate)
            {
                _rememberedGroup = groupId;
            }
        }

        private void ForgetGroupState()
        {
            lock (_groupGate)
            {
                _rememberedGroup = null;
                _groupChangeAllowedAt = 0;
                _groupChangeExtraUsedBy = null;
            }
        }

        private void OnSetGroupRestrictionAdded()
        {
            lock (_groupGate)
            {
                if (_rememberedGroup is null && _client.GetActiveSessionOrNull() is { } session)
                {
                    _rememberedGroup = session.ActiveGroup?.GroupId ?? Guid.Empty;
                }
            }
        }

        /// <summary>
        /// While <c>@setgroup</c> is held, an active group that changes anyway (joining or creating a group makes the
        /// new one active) is changed back, as the reference does. Without the restriction the new group is simply
        /// remembered.
        /// </summary>
        private async Task PumpActiveGroupAsync(CancellationToken token)
        {
            while (token.IsCancellationRequested == false)
            {
                try
                {
                    using var subscription = _client.Subscribe<ActiveGroupEvent>(64).BufferOnOverflow();
                    await foreach (var change in subscription.ReadAllAsync(token).ConfigureAwait(false))
                    {
                        if (TryGetGroupToRestore(change.GroupId, out var restore) == false)
                        {
                            continue;
                        }

                        await RunForcedAsync(() => _client.Groups.ActivateAsync(restore, token)).ConfigureAwait(false);
                    }

                    return;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    ActionFailed?.Invoke("setgroup", exception);
                    await DelayQuietlyAsync(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
                }
            }
        }

        private bool TryGetGroupToRestore(Guid activeGroup, out Guid restore)
        {
            lock (_groupGate)
            {
                restore = Guid.Empty;
                if (Permissions.CanSetGroup() == true || _rememberedGroup is not { } remembered)
                {
                    _rememberedGroup = activeGroup;
                    return false;
                }

                if (remembered == activeGroup)
                {
                    return false;
                }

                // A group the user has left meanwhile cannot be restored; fall back to none
                var session = _client.GetActiveSessionOrNull();
                if (remembered != Guid.Empty && session?.GroupMemberships.Any(membership => membership.GroupId == remembered) != true)
                {
                    remembered = Guid.Empty;
                    _rememberedGroup = remembered;
                }

                restore = remembered;
                return restore != activeGroup;
            }
        }
    }
}
