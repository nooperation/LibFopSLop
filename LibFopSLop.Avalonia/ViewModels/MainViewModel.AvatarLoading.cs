using System.Diagnostics;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Avatar load-state rules shared by the appearance path and the 4 Hz cloud refresh: the first-reveal
    /// gate (LLVOAvatar::updateIsFullyLoaded), the previous-bake hold on outfit changes
    /// (updateMeshTextures) and the on-demand download of universal bakes.
    /// </summary>
    public sealed partial class MainViewModel
    {
        /// <summary>MAX_ATTACHMENT_WAIT_TIME_SEC (llvoavatar.cpp:212).</summary>
        private const double AttachmentWaitSeconds = 60;

        /// <summary>FIRST_APPEARANCE_CLOUD_MIN_DELAY (llvoavatar.cpp:137): the settle time after loading ends.</summary>
        private const double FirstRevealSettleSeconds = 3;

        /// <summary>Universal bakes a worn Bakes-on-Mesh face of the avatar refers to.</summary>
        private readonly Dictionary<Guid, AvatarBakeMask> _avatarUniversalBakeDemand = new();

        /// <summary>Avatars whose scene materials still show a previous bake while the new one downloads.</summary>
        private readonly HashSet<Guid> _avatarPendingBakeSwaps = new();

        /// <summary>Non-HUD attachments the simulator listed in the avatar's last AvatarAppearance.</summary>
        private readonly Dictionary<Guid, int> _avatarSimAttachmentCounts = new();

        /// <summary>First-reveal bookkeeping for avatars that have not been revealed yet.</summary>
        private readonly Dictionary<Guid, AvatarRevealProgress> _avatarRevealProgress = new();

        private Func<Guid, bool>? _isRenderTextureResident;

        /// <summary>Per-avatar <see cref="AvatarShowsClassicBody"/> result, valid for one scene avatar revision.</summary>
        private readonly Dictionary<Guid, (long Epoch, long Revision, bool Shows)> _avatarClassicMorphParts = new();

        private sealed class AvatarRevealProgress
        {
            /// <summary>Attachment roots present in the scene at the last refresh.</summary>
            public int AttachedCount = -1;

            /// <summary>When the attached count (or the simulator's list) last changed.</summary>
            public long AttachmentChangeTimestamp;

            /// <summary>Any worn mesh piece still downloading at the last refresh.</summary>
            public bool MeshesPending;

            /// <summary>When loading last finished; 0 while still loading.</summary>
            public long SettledSince;
        }

        private Func<Guid, bool> IsRenderTextureResident =>
            _isRenderTextureResident ??= textureId => RenderScene.TryGetTexture(textureId, out _);

        /// <summary>
        /// The materials the scene shows for an avatar: the appearance's materials, except that a bake
        /// face keeps its previous, resident texture until the new bake has downloaded.
        /// </summary>
        private IReadOnlyList<WorldSurfaceMaterial> ResolveShownAvatarMaterials(
            Guid avatarId,
            IReadOnlyList<WorldSurfaceMaterial> target,
            IReadOnlyList<WorldSurfaceMaterial>? shown)
        {
            var result = WorldAvatarBakeVisibility.HoldPreviousBakes(target, shown, IsRenderTextureResident, out var pending);
            if (pending == true)
            {
                _avatarPendingBakeSwaps.Add(avatarId);
            }
            else
            {
                _avatarPendingBakeSwaps.Remove(avatarId);
            }

            return result;
        }

        /// <summary>Records the simulator's attachment list from an AvatarAppearance (mSimAttachments).</summary>
        private void RecordAvatarSimAttachments(Guid avatarId, IReadOnlyList<SimAvatarAttachment>? attachments)
        {
            if (avatarId == Guid.Empty || attachments is null)
            {
                return;
            }

            // Only non-null ids count (llvoavatar.cpp:9790). HUD attachments of other residents are never
            // sent to this viewer, so counting them would hold every HUD wearer for the full wait.
            var count = 0;
            foreach (var attachment in attachments)
            {
                if (attachment.ObjectId != Guid.Empty && attachment.AttachmentPoint is not (>= 31 and <= 38))
                {
                    count++;
                }
            }

            if (TryEnterAvatarState() == false)
            {
                DeferSimAttachmentCount(avatarId, count);
                return;
            }

            try
            {
                StoreSimAttachmentCountLocked(avatarId, count);
            }
            finally
            {
                ExitAvatarState();
            }
        }

        // Separate method so the closure is only allocated when the animation worker holds the lock.
        private void DeferSimAttachmentCount(Guid avatarId, int count)
        {
            DeferAvatarState(() => StoreSimAttachmentCountLocked(avatarId, count));
        }

        private void StoreSimAttachmentCountLocked(Guid avatarId, int count)
        {
            var previous = _avatarSimAttachmentCounts.GetValueOrDefault(avatarId, -1);
            _avatarSimAttachmentCounts[avatarId] = count;
            if (previous != count && _avatarRevealProgress.TryGetValue(avatarId, out var progress) == true)
            {
                // A changed list restarts the attachment wait (mLastCloudAttachmentChangeTime.reset()).
                progress.AttachmentChangeTimestamp = Stopwatch.GetTimestamp();
            }
        }

        /// <summary>
        /// First-reveal gate for an avatar whose bakes are defined and that has not been revealed yet:
        /// LLVOAvatar::updateIsFullyLoaded waits for the bake downloads (up to 60 s), for the simulator's
        /// attachment count (up to 60 s after the last change) and for pending attachment meshes, then
        /// holds FIRST_APPEARANCE_CLOUD_MIN_DELAY before the avatar leaves the cloud.
        /// </summary>
        internal static bool IsFirstRevealLoading(
            bool bakesReady,
            int simAttachmentCount,
            int attachedCount,
            double secondsSinceAttachmentChange,
            bool meshesPending,
            double secondsSinceFirstSeen)
        {
            if (bakesReady == false)
            {
                return true;
            }

            if (simAttachmentCount > 0
                && attachedCount >= 0
                && attachedCount < simAttachmentCount
                && secondsSinceAttachmentChange < AttachmentWaitSeconds)
            {
                return true;
            }

            // The official waits for meshes without a time limit unless the asset failed; a failed or
            // unreachable mesh is not tracked here, so the wait shares the bake cap.
            return meshesPending && secondsSinceFirstSeen < CloudTextureWaitSeconds;
        }

        /// <summary>
        /// Runs the first-reveal gate for one not-yet-revealed avatar; returns true while it stays clouded.
        /// <paramref name="bakesReady"/> is the existing bake-download test (resident or 60 s elapsed).
        /// </summary>
        private bool EvaluateFirstReveal(Guid avatarId, bool bakesReady, long now, long firstSeen)
        {
            if (_avatarRevealProgress.TryGetValue(avatarId, out var progress) == false)
            {
                progress = new AvatarRevealProgress { AttachmentChangeTimestamp = now };
                _avatarRevealProgress[avatarId] = progress;
            }

            var loading = IsFirstRevealLoading(
                bakesReady,
                _avatarSimAttachmentCounts.GetValueOrDefault(avatarId),
                progress.AttachedCount,
                Stopwatch.GetElapsedTime(progress.AttachmentChangeTimestamp, now).TotalSeconds,
                progress.MeshesPending,
                Stopwatch.GetElapsedTime(firstSeen, now).TotalSeconds);
            if (loading == true)
            {
                progress.SettledSince = 0;
                return true;
            }

            if (progress.SettledSince == 0)
            {
                progress.SettledSince = now;
            }

            return Stopwatch.GetElapsedTime(progress.SettledSince, now).TotalSeconds < FirstRevealSettleSeconds;
        }

        /// <summary>
        /// 4 Hz pass over the avatar forest (avatar roots each followed by their worn linksets): updates the
        /// attachment counts and pending meshes of avatars still waiting for their first reveal, records
        /// which universal bakes worn faces use (and starts those downloads), and swaps in held bakes whose
        /// replacement has arrived.
        /// </summary>
        private void RefreshAvatarLoadStateCore(List<WorldSceneObject> forest, long now)
        {
            var client = _session.Client;
            WorldSceneObject? avatar = null;
            AvatarRevealProgress? progress = null;
            var attached = 0;
            var meshesPending = false;
            var universalCandidates = AvatarBakeMask.None;
            foreach (var worldObject in forest)
            {
                if (worldObject.Shape == WorldPrimitiveShape.Avatar)
                {
                    FinishAvatar();
                    avatar = worldObject;
                    progress = _avatarRevealProgress.GetValueOrDefault(worldObject.Id);
                    attached = 0;
                    meshesPending = false;
                    universalCandidates = UndemandedUniversalBakes(worldObject.Id);
                    continue;
                }

                if (avatar is null)
                {
                    continue;
                }

                if (progress is not null)
                {
                    if (worldObject.ParentLocalId == avatar.LocalId)
                    {
                        attached++;
                    }

                    if (meshesPending == false && WorldAvatarBakeVisibility.IsMeshGeometryPending(worldObject) == true)
                    {
                        meshesPending = true;
                    }
                }

                if (universalCandidates != AvatarBakeMask.None)
                {
                    var used = WorldAvatarBakeVisibility.CollectUsedBakes(worldObject) & universalCandidates;
                    if (used != AvatarBakeMask.None)
                    {
                        universalCandidates &= ~used;
                        _avatarUniversalBakeDemand[avatar.Id] = _avatarUniversalBakeDemand.GetValueOrDefault(avatar.Id) | used;
                        if (client is not null)
                        {
                            QueueAvatarBakedTextures(client, avatar);
                        }
                    }
                }
            }

            FinishAvatar();
            RefreshHeldAvatarBakes();

            void FinishAvatar()
            {
                if (avatar is null || progress is null)
                {
                    return;
                }

                if (progress.AttachedCount != attached)
                {
                    progress.AttachedCount = attached;
                    progress.AttachmentChangeTimestamp = now;
                }

                progress.MeshesPending = meshesPending;
            }
        }

        /// <summary>Universal bake faces the avatar has a real bake for that no worn face has asked for yet.</summary>
        private AvatarBakeMask UndemandedUniversalBakes(Guid avatarId)
        {
            if (_avatarAppearanceMaterials.TryGetValue(avatarId, out var materials) == false
                || materials.Count <= SecondLifeAvatarTextureIds.LeftArmBakedFace)
            {
                return AvatarBakeMask.None;
            }

            var demanded = _avatarUniversalBakeDemand.GetValueOrDefault(avatarId);
            var candidates = AvatarBakeMask.None;
            for (var face = SecondLifeAvatarTextureIds.LeftArmBakedFace;
                face <= SecondLifeAvatarTextureIds.Aux3BakedFace && face < materials.Count;
                face++)
            {
                var bake = WorldAvatarBakeVisibility.BakeOfFace(face);
                if ((demanded & bake) == 0 && SecondLifeAvatarTextureIds.IsRenderable(materials[face].TextureId) == true)
                {
                    candidates |= bake;
                }
            }

            return candidates;
        }

        /// <summary>Re-resolves avatars that still show a previous bake; swaps once the new one is resident.</summary>
        private void RefreshHeldAvatarBakes()
        {
            if (_avatarPendingBakeSwaps.Count == 0)
            {
                return;
            }

            Guid[]? finished = null;
            var finishedCount = 0;
            foreach (var avatarId in _avatarPendingBakeSwaps)
            {
                if (_avatarAppearanceMaterials.TryGetValue(avatarId, out var appearance) == false
                    || RenderScene.TryGetObject(avatarId, out var current) == false
                    || current is null)
                {
                    finished ??= new Guid[_avatarPendingBakeSwaps.Count];
                    finished[finishedCount++] = avatarId;
                    continue;
                }

                var target = ApplyAvatarComposition(avatarId, appearance);
                var shown = WorldAvatarBakeVisibility.HoldPreviousBakes(target, current.FaceMaterials, IsRenderTextureResident, out var pending);
                if (pending == false)
                {
                    finished ??= new Guid[_avatarPendingBakeSwaps.Count];
                    finished[finishedCount++] = avatarId;
                }

                if (shown.SequenceEqual(current.FaceMaterials) == false)
                {
                    RenderScene.AddOrUpdate(current with { FaceMaterials = shown });
                }
            }

            for (var index = 0; index < finishedCount; index++)
            {
                _avatarPendingBakeSwaps.Remove(finished![index]);
            }
        }

        /// <summary>
        /// <see cref="AvatarShowsClassicBody"/> for the animation tick, rescanned only when the avatar's scene
        /// revision (bumped by any change to its attachments) moves: the scan reads every worn face.
        /// </summary>
        private bool AvatarShowsClassicBodyCached(Guid avatarId, IReadOnlyList<WorldSceneObject> worn)
        {
            if (RenderScene.TryGetAvatarRevision(avatarId, out var epoch, out var revision) == false)
            {
                return AvatarShowsClassicBody(worn);
            }

            if (_avatarClassicMorphParts.TryGetValue(avatarId, out var cached) == true
                && cached.Epoch == epoch
                && cached.Revision == revision)
            {
                return cached.Shows;
            }

            var shows = AvatarShowsClassicBody(worn);
            _avatarClassicMorphParts[avatarId] = (epoch, revision, shows);
            return shows;
        }

        /// <summary>
        /// A jelly doll's body includes the head, upper, lower and eyes meshes whatever their bakes, so an
        /// avatar entering or leaving the jelly set rebuilds its body geometry with the matching options.
        /// </summary>
        private void RebuildAvatarGeometryForJellyChange(
            IReadOnlyDictionary<Guid, System.Numerics.Vector4> previous,
            IReadOnlyDictionary<Guid, System.Numerics.Vector4> current)
        {
            if (previous.Count == 0 && current.Count == 0)
            {
                return;
            }

            lock (_avatarStateLock)
            {
                foreach (var avatarId in previous.Keys)
                {
                    if (current.ContainsKey(avatarId) == false)
                    {
                        RebuildAvatarGeometryOptions(avatarId, jelly: false);
                    }
                }

                foreach (var avatarId in current.Keys)
                {
                    if (previous.ContainsKey(avatarId) == false)
                    {
                        RebuildAvatarGeometryOptions(avatarId, jelly: true);
                    }
                }
            }
        }

        private void RebuildAvatarGeometryOptions(Guid avatarId, bool jelly)
        {
            if (_avatarAppearanceMaterials.TryGetValue(avatarId, out var baked) == false
                || _avatarAppearanceParameters.TryGetValue(avatarId, out var parameters) == false)
            {
                return;
            }

            var options = CreateAvatarGeometryOptions(ApplyAvatarComposition(avatarId, baked), jelly) with
            {
                LodBucket = _avatarLodBuckets.GetValueOrDefault(avatarId),
            };
            if (_avatarAppearanceOptions.TryGetValue(avatarId, out var cached) == true && cached == options)
            {
                return;
            }

            _avatarAppearanceOptions[avatarId] = options;
            var geometry = TryBuildAvatarGeometry(
                avatarId,
                parameters,
                options,
                GetAvatarWearableWeights(avatarId),
                _avatarHandPoses.GetValueOrDefault(avatarId, DefaultHandPose));
            if (geometry is not null)
            {
                _avatarAppearanceGeometry[avatarId] = geometry;
                RenderScene.SetAvatarGeometry(avatarId, geometry);
            }
        }

        /// <summary>Drops the load-state bookkeeping of one avatar.</summary>
        private void ForgetAvatarLoadState(Guid avatarId)
        {
            _avatarClassicMorphParts.Remove(avatarId);
            _avatarUniversalBakeDemand.Remove(avatarId);
            _avatarPendingBakeSwaps.Remove(avatarId);
            _avatarSimAttachmentCounts.Remove(avatarId);
            _avatarRevealProgress.Remove(avatarId);
        }

        /// <summary>Drops every avatar's load-state bookkeeping (session reset).</summary>
        private void ClearAvatarLoadState()
        {
            _avatarClassicMorphParts.Clear();
            _avatarUniversalBakeDemand.Clear();
            _avatarPendingBakeSwaps.Clear();
            _avatarSimAttachmentCounts.Clear();
            _avatarRevealProgress.Clear();
        }
    }
}
