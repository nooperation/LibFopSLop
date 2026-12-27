using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ObjectController
    {
        private const int MaximumDelinkBatch = 254;
        private static readonly TimeSpan s_unlinkPoll = TimeSpan.FromMilliseconds(200);
        private static readonly TimeSpan s_unlinkRefresh = TimeSpan.FromSeconds(3);

        /// <summary>Reads the physics of many parts with one request; unset where there is no capability.</summary>
        internal Func<IReadOnlyList<Guid>, CancellationToken, Task<IReadOnlyList<ObjectPhysicsFetch>>>? ReadPhysicsOfParts { get; set; }

        /// <summary>
        /// Takes a linkset apart. The simulator separates only the parts that are named, so all of them are
        /// (LLSelectMgr::sendDelink with SEND_INDIVIDUALS, llselectmgr.cpp:5201); with the root alone the rest stays linked.
        /// </summary>
        public async Task<IReadOnlyList<WorldObjectSnapshot>> UnlinkLinksetAsync(Guid rootId, CancellationToken token)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, sessionToken);
            await _mutations.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                var root = await EnsureCanModifyAsync(rootId, linked.Token).ConfigureAwait(false);
                if (root.ParentLocalId != 0)
                {
                    throw new ObjectException("UnlinkRequiresRootObject", rootId);
                }

                WorldObjectSnapshot[] parts = [root, .. GetLinkedParts(root)];
                if (parts.Length == 1)
                {
                    return parts;
                }

                await GivePartsAShapeAsync(parts, linked.Token).ConfigureAwait(false);
                var agent = login();
                foreach (var batch in parts.Select(static part => part.LocalId).Chunk(MaximumDelinkBatch))
                {
                    await sendToRegion(root.RegionHandle, MessageId.ObjectDelink, SimMessages.ObjectIds(agent.Agent, agent.Session, batch), true, linked.Token).ConfigureAwait(false);
                }

                var result = await ConfirmApartAsync(root.RegionHandle, [.. parts.Select(static part => part.Id)], linked.Token).ConfigureAwait(false);
                _linkOrder.RootUnlinked(rootId, []);
                return result;
            }
            finally
            {
                _mutations.Release();
            }
        }

        /// <summary>A part without a physics shape gets a convex hull: an object of its own must have one (llselectmgr.cpp:5208-5225).</summary>
        private async Task GivePartsAShapeAsync(WorldObjectSnapshot[] parts, CancellationToken token)
        {
            if (ReadPhysicsOfParts is not { } read)
            {
                return;
            }

            IReadOnlyList<ObjectPhysicsFetch> rows;
            try
            {
                rows = await read([.. parts.Select(static part => part.Id)], token).ConfigureAwait(false);
            }
            catch (GridException error) when (error.Code == GridErrorCode.CapabilityNotGranted)
            {
                return;
            }

            var agent = login();
            var byId = parts.ToDictionary(static part => part.Id);
            foreach (var row in rows)
            {
                if (row.Data is not { } physics
                    || (ObjectPhysicsShapeType)physics.ShapeType != ObjectPhysicsShapeType.None
                    || byId.TryGetValue(row.ObjectId, out var part) == false)
                {
                    continue;
                }

                var body = SimMessages.ObjectPhysics(
                    agent.Agent,
                    agent.Session,
                    part.LocalId,
                    (part.Flags & ObjectFlags.Physics) != 0,
                    (part.Flags & ObjectFlags.Temporary) != 0,
                    (part.Flags & ObjectFlags.Phantom) != 0,
                    (byte)ObjectPhysicsShapeType.ConvexHull,
                    physics.Density ?? 0,
                    physics.Friction ?? 0,
                    physics.Restitution ?? 0,
                    physics.GravityMultiplier ?? 0);
                await SendObjectAsync(part.Id, MessageId.ObjectFlagUpdate, body, token).ConfigureAwait(false);
            }
        }

        /// <summary>Waits until every part stands alone. The simulator sends each one; what is missing after a while is asked for.</summary>
        private async Task<IReadOnlyList<WorldObjectSnapshot>> ConfirmApartAsync(ulong region, Guid[] ids, CancellationToken token)
        {
            var started = time.GetTimestamp();
            var refreshed = started;
            while (true)
            {
                // A part that was deleted meanwhile is not waited for
                var states = ids.Where(id => TryGetRegionHandle(id, out _)).Select(GetStateSnapshot).ToArray();
                var waiting = states.Where(static state => state.ParentLocalId != 0).ToArray();
                if (waiting.Length == 0)
                {
                    return states;
                }

                if (time.GetElapsedTime(started) >= s_timeout)
                {
                    throw ReadbackTimeout(ids[0], "Unlink");
                }

                if (time.GetElapsedTime(refreshed) >= s_unlinkRefresh)
                {
                    refreshed = time.GetTimestamp();
                    var agent = login();
                    foreach (var batch in waiting.Select(static state => state.LocalId).Chunk(MaximumDelinkBatch))
                    {
                        await sendToRegion(region, MessageId.RequestMultipleObjects, SimMessages.RequestObjects(agent.Agent, agent.Session, batch), true, token).ConfigureAwait(false);
                    }
                }

                await Task.Delay(s_unlinkPoll, time, token).ConfigureAwait(false);
            }
        }
    }
}
