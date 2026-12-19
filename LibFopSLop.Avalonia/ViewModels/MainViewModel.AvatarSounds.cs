using System.Numerics;
using LibFopSLop.Avalonia.Audio;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Sounds an avatar makes by itself: footsteps (<c>LLVOAvatar::updateFootstepSounds</c>, llvoavatar.cpp:4402-4482)
    /// and the typing sound when ANIM_AGENT_TYPE starts (<c>LLVOAvatar::startMotion</c>, llvoavatar.cpp:6298-6318).
    /// </summary>
    public sealed partial class MainViewModel
    {
        /// <summary>STEP_VOLUME (llvoavatar.cpp:4472).</summary>
        private const float StepVolume = 0.1f;

        /// <summary>The foot is on the ground at or below this elevation above it (llvoavatar.cpp:4450).</summary>
        private const float StepGroundElevation = 0.05f;

        private static readonly Guid AnimationWalk = new("6ed24bd8-91aa-4b12-ccc7-c97c857ab4e0");
        private static readonly Guid AnimationRun = new("05ddbff8-aaa9-92a1-2b74-8fe77a29b445");
        private static readonly Guid AnimationLand = new("7a17b059-12b2-41b1-570a-186368b6aa6f");
        private static readonly Guid AnimationType = new("c541c47f-e0c0-058b-ad1a-d6ae3a4584d9");

        /// <summary>Per avatar: bit 0 left foot, bit 1 right foot was on the ground (mWasOnGroundLeft/Right). Pose worker only.</summary>
        private readonly Dictionary<Guid, byte> _avatarFeetOnGround = [];

        /// <summary>Footfalls found by the pose worker, played by the next audio update on the UI thread.</summary>
        private readonly List<(Guid AvatarId, Vector3 Position)> _pendingFootsteps = [];
        private readonly List<(Guid AvatarId, Vector3 Position)> _footstepScratch = [];
        private readonly object _footstepGate = new();
        private int _footLeftIndex = -2;
        private int _footRightIndex = -2;
        private long _footstepsPlayed;

        /// <summary>Avatars whose last animation set included ANIM_AGENT_TYPE. UI thread only.</summary>
        private readonly HashSet<Guid> _typingAvatars = [];
        private long _typingSoundsPlayed;

        public long FootstepsPlayed => Interlocked.Read(ref _footstepsPlayed);

        public long TypingSoundsPlayed => Interlocked.Read(ref _typingSoundsPlayed);

        /// <summary>
        /// The foot-contact half of updateFootstepSounds for one freshly posed avatar: while walk, run or land is
        /// signalled, a foot that comes within 0.05 m of the ground (land or the avatar's foot plane, over a 1 m
        /// segment) queues a step at that foot.
        /// </summary>
        private void UpdateAvatarFootsteps(WorldSceneObject avatar, SecondLifeSkeleton skeleton, SecondLifeSkeletonPose pose)
        {
            if (_avatarAnimationSignals.TryGetValue(avatar.Id, out var signals) == false || HasFootstepAnimation(signals) == false)
            {
                return;
            }

            if (_footLeftIndex == -2)
            {
                _footLeftIndex = skeleton.IndexOf("mFootLeft");
                _footRightIndex = skeleton.IndexOf("mFootRight");
            }

            var positions = pose.WorldPositions;
            if ((uint)_footLeftIndex >= (uint)positions.Length || (uint)_footRightIndex >= (uint)positions.Length)
            {
                return;
            }

            var rotation = avatar.Rotation.LengthSquared() < 0.000001f ? Quaternion.Identity : Quaternion.Normalize(avatar.Rotation);
            var origin = avatar.Position + new Vector3(0f, 0f, avatar.AvatarHoverHeight);
            var footPlane = _avatarFootPlanes.TryGetValue(avatar.Id, out var plane) == true ? plane : Vector4.Zero;
            var left = origin + Vector3.Transform(positions[_footLeftIndex], rotation);
            var right = origin + Vector3.Transform(positions[_footRightIndex], rotation);
            var onLeft = FootElevation(left, footPlane) <= StepGroundElevation;
            var onRight = FootElevation(right, footPlane) <= StepGroundElevation;
            var was = _avatarFeetOnGround.TryGetValue(avatar.Id, out var previous) == true ? previous : (byte)3;
            _avatarFeetOnGround[avatar.Id] = (byte)((onLeft ? 1 : 0) | (onRight ? 2 : 0));

            // The right foot wins when both land in the same update, as in the official order.
            Vector3? step = null;
            if (onLeft == true && (was & 1) == 0)
            {
                step = left;
            }

            if (onRight == true && (was & 2) == 0)
            {
                step = right;
            }

            if (step is { } footfall)
            {
                lock (_footstepGate)
                {
                    if (_pendingFootsteps.Count < 64)
                    {
                        _pendingFootsteps.Add((avatar.Id, footfall));
                    }
                }
            }
        }

        private static bool HasFootstepAnimation(IReadOnlyList<AvatarAnimationSignal> signals)
        {
            for (var index = 0; index < signals.Count; index++)
            {
                var id = signals[index].Id;
                if (id == AnimationWalk || id == AnimationRun || id == AnimationLand)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>The foot's height over <c>resolveHeightGlobal</c>'s ground (a 1 m segment centred on it).</summary>
        private float FootElevation(Vector3 foot, Vector4 footPlane)
        {
            if (RenderScene.TryGetLandHeight(foot.X, foot.Y, out var land) == false)
            {
                // Outside the world the official resolves to the segment midpoint: the foot itself.
                return 0f;
            }

            var (ground, _) = SecondLifeStandMotion.ResolveGround(foot, land, Vector3.UnitZ, footPlane, 0.5f);
            return foot.Z - ground.Z;
        }

        /// <summary>Plays the queued footfalls (UI thread): parcel hearing and the avatar's sound mute gate each.</summary>
        private void PlayPendingFootsteps(SecondLifeClient? client)
        {
            lock (_footstepGate)
            {
                if (_pendingFootsteps.Count == 0)
                {
                    return;
                }

                _footstepScratch.AddRange(_pendingFootsteps);
                _pendingFootsteps.Clear();
            }

            foreach (var (avatarId, position) in _footstepScratch)
            {
                if (CanHearAvatarSound(client, avatarId, position) == true)
                {
                    EnsureAudioFetcher();
                    _audio.Trigger(SoundIds.StepOnLand, avatarId, StepVolume, AudioCategory.Ambient, position, AudioNow);
                    Interlocked.Increment(ref _footstepsPlayed);
                }
            }

            _footstepScratch.Clear();
        }

        /// <summary>
        /// The typing half of startMotion: an avatar whose signalled set gains ANIM_AGENT_TYPE plays UISndTyping (SFX,
        /// full gain) at its position. UI thread; called for every AvatarAnimation update before it is applied.
        /// </summary>
        private void ObserveTypingAnimation(AvatarAnimationState state)
        {
            var typing = false;
            var animations = state.Animations;
            for (var index = 0; index < animations.Count; index++)
            {
                if (animations[index].Id == AnimationType)
                {
                    typing = true;
                    break;
                }
            }

            if (typing == false)
            {
                _typingAvatars.Remove(state.AvatarId);
                return;
            }

            if (_typingAvatars.Add(state.AvatarId) == false)
            {
                return;
            }

            var client = _session.Client;
            string? skipped = null;
            if (TryGetAvatarScenePosition(client, state.AvatarId, out var scene) == false)
            {
                skipped = "position";
            }
            else if (CanHearAvatarSound(client, state.AvatarId, scene) == false)
            {
                skipped = "hearing";
            }

            if (skipped is not null)
            {
                if (DiagnosticsHub.IsEnabled == true)
                {
                    var observed = client?.Objects.FindObserved(state.AvatarId);
                    DiagnosticsHub.Record("audio", "Typing sound not played.", new
                    {
                        avatarId = state.AvatarId,
                        reason = skipped,
                        observed = observed is not null,
                        observedPosition = observed?.Position is not null,
                        parent = observed?.ParentLocalId,
                    });
                }

                return;
            }

            EnsureAudioFetcher();
            _audio.Trigger(SoundIds.Typing, state.AvatarId, 1f, AudioCategory.Sfx, scene, AudioNow);
            Interlocked.Increment(ref _typingSoundsPlayed);
        }

        /// <summary>
        /// An avatar's scene position (<c>getCharacterPosition</c>): the rendered avatar when the scene has it, else the
        /// agent's own location for self or the library's resolved object transform.
        /// </summary>
        private bool TryGetAvatarScenePosition(SecondLifeClient? client, Guid avatarId, out Vector3 scene)
        {
            if (RenderScene.TryGetObject(avatarId, out var rendered) == true && rendered is not null)
            {
                scene = rendered.Position;
                return true;
            }

            scene = default;
            if (client is null)
            {
                return false;
            }

            try
            {
                if (avatarId == SelfId && client.Avatar.Location is { } self)
                {
                    return TryGetAudioScenePosition(self.RegionHandle, self.Position, out scene);
                }

                return client.Objects.FindObserved(avatarId) is { } avatar
                    && client.Objects.TryGetObservedPosition(avatarId, out var position) == true
                    && TryGetAudioScenePosition(avatar.RegionHandle, position, out scene);
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        /// <summary><c>canHearSound(pos)</c> and <c>!isMuted(avatar, flagObjectSounds)</c> for a scene position.</summary>
        private bool CanHearAvatarSound(SecondLifeClient? client, Guid avatarId, Vector3 scene)
        {
            if (client is null)
            {
                return false;
            }

            try
            {
                if (client.Chat.IsSoundMuted(avatarId) == true)
                {
                    return false;
                }

                return AudioIgnoreParcelHearing == true
                    || TrySceneToRegion(client, scene, out var handle, out var local) == false
                    || client.Parcels.CanHearSound(handle, local) == true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        /// <summary>Scene (agent-region-relative) position to the region that contains it and the region-local position.</summary>
        private bool TrySceneToRegion(SecondLifeClient client, Vector3 scene, out ulong handle, out Vector3 local)
        {
            handle = 0;
            local = scene;
            return client.Avatar.Location is { } location
                && WorldTerrainCoordinates.TrySceneToRegion(RenderFrameRegion(location.RegionHandle), scene, out handle, out local);
        }
    }
}
