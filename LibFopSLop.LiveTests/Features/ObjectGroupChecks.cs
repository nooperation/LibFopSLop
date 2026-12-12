using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Exercises the ObjectGroup message on an owned root: set the fixture cube's group to Bad Coders (the only
    /// permitted group fixture), read the group back through the observer's server-side properties request, then
    /// restore the original group. The restore is best effort if the first write fails.
    /// </summary>
    internal static class ObjectGroupChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            // Use the membership roster: the directory has multiple groups named "Bad Coders" and only the
            // original one (79f9ab8a-...) is the sanctioned fixture the account belongs to.
            for (var attempt = 0; attempt < 20 && owner.Groups.Memberships.Count == 0; attempt++)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(300), token);
            }

            var membership = owner.Groups.Memberships
                .FirstOrDefault(row => string.Equals(row.Name, "Bad Coders", StringComparison.OrdinalIgnoreCase));
            if (membership is null)
            {
                throw new LiveCheckException("BadCodersMembershipMissing");
            }

            var groupId = membership.GroupId;
            var original = await owner.Objects.GetPropertiesAsync(objectId, token);
            var restored = false;
            try
            {
                // New objects inherit the agent's active group, so the fixture often already carries Bad Coders.
                // Exercise ObjectGroup in both directions with the sanctioned group: clear it, then set it back
                // (or set it and restore the original when the object started with no group).
                if (original.GroupId == groupId)
                {
                    var cleared = await owner.Objects.SetGroupAsync(objectId, Guid.Empty, token);
                    var peerCleared = await observer.Objects.GetPropertiesAsync(objectId, token);
                    if (cleared.GroupId != Guid.Empty || peerCleared.GroupId != Guid.Empty)
                    {
                        throw new LiveCheckException("ObjectGroupClearNotConfirmed");
                    }

                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "object-group",
                        code = "GroupClearedAndObservedByPeer",
                        objectId,
                        before = original.GroupId,
                    }));
                }

                var updated = await owner.Objects.SetGroupAsync(objectId, groupId, token);
                var peer = await observer.Objects.GetPropertiesAsync(objectId, token);
                if (updated.GroupId != groupId || peer.GroupId != groupId)
                {
                    throw new LiveCheckException("ObjectGroupNotConfirmed");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "object-group",
                    code = "GroupSetAndObservedByPeer",
                    objectId,
                    groupId,
                    before = original.GroupId,
                    after = peer.GroupId,
                }));

                if (original.GroupId != groupId)
                {
                    await owner.Objects.SetGroupAsync(objectId, original.GroupId, token);
                    var restoredPeer = await observer.Objects.GetPropertiesAsync(objectId, token);
                    if (restoredPeer.GroupId != original.GroupId)
                    {
                        throw new LiveCheckException("ObjectGroupRestoreNotConfirmed");
                    }

                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "object-group",
                        code = "OriginalGroupRestoredAndObserved",
                        objectId,
                        groupId = restoredPeer.GroupId,
                    }));
                }

                restored = true;
            }
            finally
            {
                if (restored == false)
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    try
                    {
                        if (original.GroupId != groupId)
                        {
                            await owner.Objects.SetGroupAsync(objectId, original.GroupId, cleanup.Token);
                        }
                    }
                    catch (Exception error) when (error is ObjectException or TimeoutException or OperationCanceledException)
                    {
                        // Best effort; the lifecycle harness still deletes the cube.
                    }
                }
            }
        }
    }
}
