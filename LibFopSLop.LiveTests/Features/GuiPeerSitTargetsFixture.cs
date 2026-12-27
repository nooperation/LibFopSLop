using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// ST1 reproduction: the peer account rezzes three seats with llSitTarget scripts and holds them while a viewer logged
    /// in as the first account sits on each (the `sitOn` diagnostics action), then deletes them. Seat A is an unrotated
    /// cube with the usual target; seat B is turned 90 degrees with an offset, rotated target; seat C is a two-prim linkset
    /// whose child carries the target; seat D moves its sitter eight seconds after they sit, as furniture with poses does;
    /// seat E is tilted. Run it where rezzing and scripts are allowed (Sandbox Island).
    /// </summary>
    internal static class GuiPeerSitTargetsFixture
    {
        private const int HoldSeconds = 540;

        /// <summary>Cleanup only: waits for the region's objects to stream in, then deletes leftover seats.</summary>
        public static async Task CleanupAsync(SecondLifeClient peer, CancellationToken token)
        {
            await Task.Delay(TimeSpan.FromSeconds(20), token);
            var deleted = await DeleteLeftoversAsync(peer, token);

            // Scripts a failed run uploaded but never removed.
            var scriptsDeleted = 0;
            var skeleton = peer.Inventory.GetSkeleton() ?? throw new LiveCheckException("PersonalInventorySkeletonMissing");
            if (skeleton.Folders.FirstOrDefault(candidate => candidate.PreferredType == 10) is { } folder)
            {
                var contents = await peer.Inventory.FetchFolderAsync(folder.Id, cancellationToken: token);
                foreach (var item in contents.Items)
                {
                    if (item.Name.StartsWith("Sit target ", StringComparison.Ordinal) && item.Description == "ST1 fixture.")
                    {
                        await peer.Inventory.TrashItemAsync(item.Id, token);
                        await peer.Inventory.DeleteTrashedItemAsync(item.Id, token);
                        scriptsDeleted++;
                    }
                }
            }

            Console.WriteLine(JsonSerializer.Serialize(new { kind = "gui-peer-sit-targets-cleanup", code = "Done", deleted, scriptsDeleted }));
        }

        /// <summary>Deletes this account's seats left by an earlier run that did not finish its cleanup.</summary>
        private static async Task<int> DeleteLeftoversAsync(SecondLifeClient peer, CancellationToken token)
        {
            var deleted = 0;
            foreach (var observed in peer.Objects.GetObserved().ToArray())
            {
                if (observed.ParentLocalId != 0)
                {
                    continue;
                }

                try
                {
                    var properties = await peer.Objects.GetPropertiesAsync(observed.Id, token);
                    if (properties.OwnerId == peer.Avatar.Id && properties.Name.StartsWith("LibFopSLop seat", StringComparison.Ordinal))
                    {
                        await peer.Objects.DeleteAsync(observed.Id, token);
                        deleted++;
                        Console.WriteLine(JsonSerializer.Serialize(new { kind = "gui-peer-sit-targets", code = "LeftoverDeleted", objectId = observed.Id, name = properties.Name }));
                    }
                }
                catch (Exception error) when (error is ObjectException or InvalidOperationException)
                {
                }
            }

            return deleted;
        }

        public static async Task RunAsync(SecondLifeClient peer, CancellationToken token)
        {
            var location = peer.Avatar.Location ?? throw new LiveCheckException("AvatarPositionUnavailable");
            var created = new List<Guid>();
            var scripts = new List<InventoryItem>();
            try
            {
                await DeleteLeftoversAsync(peer, token);
                var skeleton = peer.Inventory.GetSkeleton() ?? throw new LiveCheckException("PersonalInventorySkeletonMissing");
                var folder = skeleton.Folders.FirstOrDefault(candidate => candidate.PreferredType == 10)
                    ?? throw new LiveCheckException("ScriptsFolderMissing");

                async Task<Guid> RezAsync(Vector3 offset, Vector3 scale, Quaternion rotation, string name)
                {
                    var position = location.Position + offset;
                    var cube = await peer.Objects.CreateAsync(new ObjectCreation(position - new Vector3(0, 0, 10))
                    {
                        Scale = scale,
                        Rotation = rotation,
                        Placement = ObjectPlacement.Raycast,
                        RayStart = position + new Vector3(0, 0, 3),
                    }, token);
                    created.Add(cube.Id);
                    await peer.Objects.SetNameAsync(cube.Id, name, token);
                    return cube.Id;
                }

                Task AddSitTargetAsync(Guid objectId, string target)
                {
                    return AddScriptAsync(objectId, "default { state_entry() { " + target + " } }");
                }

                async Task AddScriptAsync(Guid objectId, string source)
                {
                    var script = await peer.Inventory.CreateScriptAsync(folder.Id, "Sit target " + Guid.NewGuid().ToString("N")[..6], "ST1 fixture.", token);
                    scripts.Add(script);
                    var compiled = await peer.Inventory.UploadScriptAsync(script.Id, source, token);
                    if (compiled.Compiled != true)
                    {
                        throw new LiveCheckException("SitTargetCompileFailed");
                    }

                    var inserted = await peer.Objects.InsertScriptAsync(objectId, script.Id, running: true, token);
                    if (inserted.State?.Running != true)
                    {
                        throw new LiveCheckException("SitTargetNotRunning");
                    }
                }

                var seatA = await RezAsync(new Vector3(3, -3, 0), new Vector3(1f, 1f, 0.5f), Quaternion.Identity, "LibFopSLop seat A");
                await AddSitTargetAsync(seatA, "llSitTarget(<0.0, 0.0, 0.6>, ZERO_ROTATION);");

                var seatB = await RezAsync(
                    new Vector3(3, 0, 0),
                    new Vector3(1.5f, 1f, 0.5f),
                    Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f),
                    "LibFopSLop seat B");
                await AddSitTargetAsync(seatB, "llSitTarget(<0.4, 0.0, 0.6>, llEuler2Rot(<0.0, 0.0, PI_BY_TWO>));");

                var seatRoot = await RezAsync(new Vector3(3, 3, 0), new Vector3(1f, 1f, 0.5f), Quaternion.Identity, "LibFopSLop seat C root");
                var seatChild = await RezAsync(new Vector3(3, 4.5f, 0), new Vector3(1f, 1f, 0.5f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 4f), "LibFopSLop seat C child");
                // Scripts go into roots only, so the child gets its target before it is linked (the target is per prim).
                await AddSitTargetAsync(seatChild, "llSitTarget(<0.0, 0.0, 0.6>, ZERO_ROTATION);");
                await peer.Objects.LinkAsync(seatRoot, [seatChild], token);
                created.Remove(seatChild);

                var seatD = await RezAsync(new Vector3(0, 4, 0), new Vector3(1f, 1f, 0.5f), Quaternion.Identity, "LibFopSLop seat D");
                await AddScriptAsync(seatD, """
                    default
                    {
                        state_entry() { llSitTarget(<0.0, 0.0, 0.6>, ZERO_ROTATION); }
                        changed(integer change)
                        {
                            if (change & CHANGED_LINK) { llSetTimerEvent(8.0 * (llAvatarOnSitTarget() != NULL_KEY)); }
                        }
                        timer()
                        {
                            llSetTimerEvent(0.0);
                            llSetLinkPrimitiveParamsFast(llGetNumberOfPrims(), [PRIM_POS_LOCAL, <1.0, 0.0, 1.5>, PRIM_ROT_LOCAL, llEuler2Rot(<0.0, 0.0, PI_BY_TWO>)]);
                        }
                    }
                    """);
                var seatE = await RezAsync(new Vector3(0, -4, 0.3f), new Vector3(1f, 1f, 0.5f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 6f), "LibFopSLop seat E");
                await AddSitTargetAsync(seatE, "llSitTarget(<0.0, 0.0, 0.6>, ZERO_ROTATION);");

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "gui-peer-sit-targets",
                    code = "Ready",
                    seatD,
                    seatE,
                    seatA,
                    seatB,
                    seatRoot,
                    seatChild,
                    holdSeconds = HoldSeconds,
                }));
                await Task.Delay(TimeSpan.FromSeconds(HoldSeconds), token);
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                if (created.Count > 0)
                {
                    // The linked child goes with its root. A failure here must not skip the script cleanup below;
                    // `gui-peer-sit-targets-cleanup` removes whatever is left.
                    try
                    {
                        await peer.Objects.DeRezAsync(created, ObjectDeRezDestination.Trash, cancellationToken: cleanup.Token);
                        Console.WriteLine(JsonSerializer.Serialize(new { kind = "gui-peer-sit-targets", code = "Deleted", count = created.Count }));
                    }
                    catch (Exception error) when (error is ObjectException or InvalidOperationException or OperationCanceledException)
                    {
                        Console.WriteLine(JsonSerializer.Serialize(new { kind = "gui-peer-sit-targets", code = "DeleteFailed", error = error.Message }));
                    }
                }

                foreach (var script in scripts)
                {
                    try
                    {
                        await peer.Inventory.TrashItemAsync(script.Id, cleanup.Token);
                        await peer.Inventory.DeleteTrashedItemAsync(script.Id, cleanup.Token);
                    }
                    catch (Exception error) when (error is ObjectException or InvalidOperationException or OperationCanceledException)
                    {
                    }
                }
            }
        }
    }
}
