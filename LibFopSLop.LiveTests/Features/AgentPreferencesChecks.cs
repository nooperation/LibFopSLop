using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class AgentPreferencesChecks
    {
        private const float TestHoverHeight = 0.75f;

        // The viewer's Permissions tab can only produce these shapes: group gets Copy/Move/Modify when sharing is
        // enabled (getGroupPerms), everyone only Copy (getEveryonePerms), next owner always Move plus its three
        // checkboxes (getNextOwnerPerms, llfloaterperms.cpp:61-95).
        private const ObjectPermissionBits TestGroup = ObjectPermissionBits.Copy | ObjectPermissionBits.Modify | ObjectPermissionBits.Move;
        private const ObjectPermissionBits TestEveryone = ObjectPermissionBits.Copy;
        private const ObjectPermissionBits TestNextOwner = ObjectPermissionBits.Copy | ObjectPermissionBits.Modify
            | ObjectPermissionBits.Transfer | ObjectPermissionBits.Move;
        private const ObjectPermissionBits WireMask = ObjectPermissionBits.Copy | ObjectPermissionBits.Modify | ObjectPermissionBits.Transfer;

        /// <summary>
        /// The AgentPreferences capability has no read operation, so both writes are verified through server state.
        /// Hover: the simulator rebroadcasts AvatarAppearance with the AppearanceHover block, which the second
        /// viewer reads (llvoavatar.cpp:9760-9775,10139-10146; llvoavatarself.cpp:2818-2836). Default object
        /// permissions: the simulator stamps the stored masks onto a newly rezzed object, so a probe cube first
        /// captures the account's current values for restoration and a second cube is created after the post.
        /// </summary>
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            var position = owner.Avatar.Location?.Position ?? throw new LiveCheckException("AgentPreferencesPositionUnavailable");
            var originalHover = owner.Agent.HoverHeight;
            var createdIds = new List<Guid>();
            (uint Group, uint Everyone, uint NextOwner)? originalMasks = null;
            try
            {
                var probe = await CreateCubeAsync(owner, position, token);
                createdIds.Add(probe.Id);
                var probeProperties = await owner.Objects.GetPropertiesAsync(probe.Id, token);
                originalMasks = (probeProperties.GroupMask, probeProperties.EveryoneMask, probeProperties.NextOwnerMask);

                using var appearances = observer.Subscribe<AvatarAppearanceReceivedEvent>();
                var hoverConfirmed = false;
                try
                {
                    await owner.Agent.SetHoverHeightAsync(TestHoverHeight, token);
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                    using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
                    await using var reader = appearances.ReadAllAsync(stop.Token).GetAsyncEnumerator(stop.Token);
                    while (await reader.MoveNextAsync() == true)
                    {
                        if (reader.Current.AvatarId == owner.Avatar.Id
                            && reader.Current.Appearance.HoverHeight is { } hover
                            && MathF.Abs(hover.Z - TestHoverHeight) <= 0.02f)
                        {
                            hoverConfirmed = true;
                            break;
                        }
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested == false)
                {
                }

                if (hoverConfirmed == false)
                {
                    throw new LiveCheckException("HoverHeightNotObservedByPeer");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "agent-preferences",
                    code = "HoverHeightPropagatedToObserver",
                    hover = TestHoverHeight,
                    originalHover,
                }));

                await owner.Agent.SetDefaultObjectPermissionsAsync(TestGroup, TestEveryone, TestNextOwner, token);
                var created = await CreateCubeAsync(owner, position, token);
                createdIds.Add(created.Id);
                var own = await owner.Objects.GetPropertiesAsync(created.Id, token);
                var peer = await observer.Objects.GetPropertiesAsync(created.Id, token);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "agent-preferences",
                    code = "DefaultObjectPermissionMasksRead",
                    probe = new
                    {
                        group = $"0x{originalMasks?.Group:X8}",
                        everyone = $"0x{originalMasks?.Everyone:X8}",
                        nextOwner = $"0x{originalMasks?.NextOwner:X8}",
                    },
                    requested = new { group = ((uint)TestGroup).ToString("X8"), everyone = ((uint)TestEveryone).ToString("X8"), nextOwner = ((uint)TestNextOwner).ToString("X8") },
                    own = new { group = $"0x{own.GroupMask:X8}", everyone = $"0x{own.EveryoneMask:X8}", nextOwner = $"0x{own.NextOwnerMask:X8}" },
                    peer = new { group = $"0x{peer.GroupMask:X8}", everyone = $"0x{peer.EveryoneMask:X8}", nextOwner = $"0x{peer.NextOwnerMask:X8}" },
                }));
                if ((own.GroupMask & (uint)WireMask) != ((uint)TestGroup & (uint)WireMask)
                    || (own.EveryoneMask & (uint)WireMask) != ((uint)TestEveryone & (uint)WireMask)
                    || (own.NextOwnerMask & (uint)WireMask) != ((uint)TestNextOwner & (uint)WireMask)
                    || (peer.GroupMask & (uint)WireMask) != ((uint)TestGroup & (uint)WireMask)
                    || (peer.EveryoneMask & (uint)WireMask) != ((uint)TestEveryone & (uint)WireMask)
                    || (peer.NextOwnerMask & (uint)WireMask) != ((uint)TestNextOwner & (uint)WireMask))
                {
                    throw new LiveCheckException("DefaultObjectPermissionsNotApplied");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "agent-preferences",
                    code = "DefaultObjectPermissionsAppliedToNewObject",
                    group = $"0x{own.GroupMask & (uint)WireMask:X8}",
                    everyone = $"0x{own.EveryoneMask & (uint)WireMask:X8}",
                    nextOwner = $"0x{own.NextOwnerMask & (uint)WireMask:X8}",
                    peerGroup = $"0x{peer.GroupMask & (uint)WireMask:X8}",
                }));
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                if (originalMasks is { } masks)
                {
                    try
                    {
                        // The wire masks can carry permission bits the AgentPreferences post rejects; restore only
                        // the four the viewer's Permissions tab can represent (llfloaterperms.cpp:61-95,177-247).
                        const ObjectPermissionBits Allowed = ObjectPermissionBits.Copy | ObjectPermissionBits.Modify
                            | ObjectPermissionBits.Transfer | ObjectPermissionBits.Move;
                        await owner.Agent.SetDefaultObjectPermissionsAsync(
                            (ObjectPermissionBits)masks.Group & Allowed,
                            (ObjectPermissionBits)masks.Everyone & Allowed,
                            (ObjectPermissionBits)masks.NextOwner & Allowed,
                            cleanup.Token);
                    }
                    catch (Exception)
                    {
                        // Best-effort restore; the test assertions above already ran.
                    }
                }

                try
                {
                    await owner.Agent.SetHoverHeightAsync(originalHover, cleanup.Token);
                }
                catch (Exception)
                {
                }

                foreach (var id in createdIds)
                {
                    try
                    {
                        await owner.Objects.DeleteAsync(id, cleanup.Token);
                    }
                    catch (ObjectException)
                    {
                    }
                }
            }
        }

        private static Task<WorldObjectSnapshot> CreateCubeAsync(SecondLifeClient owner, Vector3 position, CancellationToken token)
        {
            var target = position + new Vector3(2, 0, 0);
            return owner.Objects.CreateAsync(new ObjectCreation(target - new Vector3(0, 0, 10))
            {
                Placement = ObjectPlacement.Raycast,
                RayStart = target + new Vector3(0, 0, 2),
            }, token);
        }
    }
}
