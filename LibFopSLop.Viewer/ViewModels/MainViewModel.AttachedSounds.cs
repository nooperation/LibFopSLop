using System.Numerics;
using LibFopSLop.Avalonia.Audio;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Attached and looping object sounds (AU3; <c>LLViewerObject::setAttachedSound</c>, <c>LLAudioSourceVO</c>). Driven by
    /// AttachedSound messages and by the sound block of object updates; positions, cutoff radius and parcel hearing are
    /// refreshed each world tick for the (few) objects that have a sound.
    /// </summary>
    public sealed partial class MainViewModel
    {
        // LL_SOUND_FLAG_* (llaudioengine.h).
        private const byte SoundFlagLoop = 0x01;
        private const byte SoundFlagSyncMaster = 0x02;
        private const byte SoundFlagSyncSlave = 0x04;
        private const byte SoundFlagQueue = 0x10;
        private const byte SoundFlagStop = 0x20;

        private readonly Dictionary<Guid, ObjectSoundState> _objectSounds = [];
        private readonly List<Guid> _objectSoundScratch = [];

        /// <summary>Diagnostics only: treat every parcel as audible, to hear emitters in sound-local parcels one cannot enter.</summary>
        public bool AudioIgnoreParcelHearing { get; set; }

        private sealed class ObjectSoundState
        {
            public Guid SoundId;
            public Guid OwnerId;
            public float Gain;
            public byte Flags;
            public float CutoffRadius;
            public ulong RegionHandle;
            public Vector3 RegionPosition;
            public bool HasRegionPosition;
            public uint RootLocalId;

            // The sound that is in the list of heard sounds
            public Guid NotedSoundId;
        }

        /// <summary>The sound block of an object update (full or compressed with the sound flag).</summary>
        private void ObserveObjectSound(ObjectChangedEvent changed)
        {
            var snapshot = changed.Object;
            if (changed.Change == SceneChange.Removed)
            {
                if (_objectSounds.Remove(snapshot.Id))
                {
                    _audio.RemoveSource(snapshot.Id);
                }

                return;
            }

            var known = _objectSounds.TryGetValue(snapshot.Id, out var state);
            if (known == false && snapshot.AttachedSoundId == Guid.Empty)
            {
                return;
            }

            if (state is not null)
            {
                state.CutoffRadius = snapshot.AttachedSoundRadius;
                if (state.SoundId == snapshot.AttachedSoundId
                    && state.Flags == snapshot.AttachedSoundFlags
                    && state.OwnerId == snapshot.AttachedSoundOwnerId
                    && state.Gain == snapshot.AttachedSoundGain)
                {
                    // The same sound block again (repeated full updates, or the echo of an AttachedSound message).
                    return;
                }
            }

            SetAttachedSound(snapshot.Id, snapshot.AttachedSoundId, snapshot.AttachedSoundOwnerId, snapshot.AttachedSoundGain,
                snapshot.AttachedSoundFlags, snapshot.AttachedSoundRadius);
        }

        private void HandleAttachedSound(AttachedSoundEvent attached)
        {
            var sound = attached.Sound;
            var radius = _objectSounds.TryGetValue(sound.ObjectId, out var state) ? state.CutoffRadius : 0f;
            if (_session.Client?.Objects.FindObserved(sound.ObjectId) is { } snapshot)
            {
                radius = snapshot.AttachedSoundRadius;
            }

            SetAttachedSound(sound.ObjectId, sound.SoundId, sound.OwnerId, sound.Gain, sound.Flags, radius);
        }

        private void HandleAttachedSoundGain(AttachedSoundGainChangedEvent changed)
        {
            // LLViewerObject::adjustAudioGain.
            if (_audio.GetSource(changed.Change.ObjectId) is { } source)
            {
                source.Gain = Math.Clamp(changed.Change.Gain, 0f, 1f);
            }

            if (_objectSounds.TryGetValue(changed.Change.ObjectId, out var state))
            {
                state.Gain = changed.Change.Gain;
            }
        }

        private void HandleSoundPreload(SoundPreloadRequestedEvent preload)
        {
            if (IsTextOnly)
            {
                return;
            }

            EnsureAudioFetcher();
            foreach (var row in preload.Sounds)
            {
                _audio.Preload(row.SoundId);
            }
        }

        /// <summary><c>LLViewerObject::setAttachedSound</c> (llviewerobject.cpp:6592-6669).</summary>
        private void SetAttachedSound(Guid objectId, Guid soundId, Guid ownerId, float gain, byte flags, float cutoffRadius)
        {
            // Nobody hears it. The objects are gone through again when the 3D view opens.
            if (IsTextOnly)
            {
                return;
            }

            if (_objectSounds.TryGetValue(objectId, out var state) == false)
            {
                state = new ObjectSoundState();
                _objectSounds[objectId] = state;
            }

            (state.SoundId, state.OwnerId, state.Gain, state.Flags, state.CutoffRadius) = (soundId, ownerId, gain, flags, cutoffRadius);
            var source = _audio.GetSource(objectId);
            if (soundId == Guid.Empty)
            {
                if (source is null)
                {
                    _objectSounds.Remove(objectId);
                    return;
                }

                if (source.Loop && source.QueuedSoundId == Guid.Empty)
                {
                    // A null sound ends a loop (scripts' llStopSound); a one-shot plays out unless told to stop.
                    _audio.RemoveSource(objectId);
                    _objectSounds.Remove(objectId);
                }
                else if ((flags & SoundFlagStop) != 0)
                {
                    _audio.Stop(source);
                }

                return;
            }

            var loop = (flags & SoundFlagLoop) != 0;
            if (loop && source is { Loop: true, Done: false } && source.SoundId == soundId)
            {
                // Already playing this sound on a loop.
                source.Gain = Math.Clamp(gain, 0f, 1f);
                return;
            }

            if (source is { Done: true })
            {
                _audio.RemoveSource(objectId);
                source = null;
            }

            if (source is { Muted: true } && source.SoundId == soundId)
            {
                return;
            }

            EnsureAudioFetcher();
            var syncMaster = (flags & SoundFlagSyncMaster) != 0;
            var syncSlave = (flags & SoundFlagSyncSlave) != 0;
            if (source is null)
            {
                // An object whose linkset cannot be placed yet stays silent rather than playing at the listener.
                if (ResolveObjectSoundPosition(objectId, state, out var velocity) is not { } position)
                {
                    _objectSounds.Remove(objectId);
                    return;
                }

                source = _audio.AddSource(objectId, soundId, ownerId, gain, AudioCategory.Sfx, position, loop, AudioNow, syncMaster, syncSlave);
                source.Velocity = velocity;
            }
            else
            {
                source.Gain = Math.Clamp(gain, 0f, 1f);
                if ((flags & SoundFlagQueue) != 0 && source.Playing)
                {
                    _audio.Queue(source, soundId);
                }
                else
                {
                    // Without the queue flag the current sound stops first (SL-1541).
                    _audio.Restart(source, soundId, loop, syncMaster, syncSlave);
                    state.NotedSoundId = Guid.Empty;
                }
            }

            UpdateObjectSoundMute(source, objectId, state);
        }

        /// <summary>Without the 3D view the world is silent: nothing of it is fetched, kept or mixed.</summary>
        private void ForgetObjectSounds()
        {
            foreach (var objectId in _objectSounds.Keys)
            {
                _audio.RemoveSource(objectId);
            }

            _objectSounds.Clear();
            _audio.ReleaseIdleClips(TimeSpan.Zero, keepBytes: 0);
        }

        /// <summary>Per world tick, before the engine update: positions, cutoff radius and parcel hearing.</summary>
        private void UpdateObjectSounds()
        {
            if (_objectSounds.Count == 0)
            {
                return;
            }

            _objectSoundScratch.Clear();
            foreach (var (objectId, state) in _objectSounds)
            {
                if (_audio.GetSource(objectId) is not { } source)
                {
                    _objectSoundScratch.Add(objectId);
                    continue;
                }

                if (ResolveObjectSoundPosition(objectId, state, out var velocity) is not { } position)
                {
                    // The object (or its linkset parent) is gone.
                    _audio.RemoveSource(objectId);
                    _objectSoundScratch.Add(objectId);
                    continue;
                }

                source.Position = position;
                source.Velocity = velocity;
                UpdateObjectSoundMute(source, objectId, state);
            }

            foreach (var objectId in _objectSoundScratch)
            {
                _objectSounds.Remove(objectId);
            }
        }

        /// <summary>
        /// <c>LLAudioSourceVO::updateMute</c>: outside the cutoff radius (when above 0.1 m) from the ear, or in a parcel the
        /// agent cannot hear (unless the agent sits on the same linkset), the source is muted.
        /// </summary>
        private void UpdateObjectSoundMute(AudioSource source, Guid objectId, ObjectSoundState state)
        {
            var muted = false;
            string? reason = null;
            source.CutoffRadius = state.CutoffRadius;
            if (state.CutoffRadius > 0.1f
                && Vector3.Distance(source.Position, _audio.Listener.Position) >= state.CutoffRadius)
            {
                muted = true;
                reason = "cutoff";
            }
            else if (state.HasRegionPosition
                && AudioIgnoreParcelHearing == false
                && _session.Client is { } client
                && client.Parcels.CanHearSound(state.RegionHandle, state.RegionPosition) == false
                && IsSelfSeatedOn(client, state) == false)
            {
                muted = true;
                reason = "parcel";
            }

            if (muted == false)
            {
                if (state.NotedSoundId != source.SoundId && state.HasRegionPosition)
                {
                    state.NotedSoundId = source.SoundId;
                    NoteHeardSound(objectId, source.SoundId, state.OwnerId, state.RegionHandle, state.RegionPosition, source.Loop);
                }

                if (IsSoundSilenced(source.SoundId))
                {
                    muted = true;
                    reason = "silenced";
                }
            }

            source.Muted = muted;
            source.MuteReason = reason;
        }

        /// <summary>
        /// <c>LLAudioSourceVO::getPosGlobal</c>: an attachment sounds from its wearer; other prims from their linkset
        /// position. Returns scene coordinates, or null when the object is no longer known.
        /// </summary>
        private Vector3? ResolveObjectSoundPosition(Guid objectId, ObjectSoundState state, out Vector3 velocity)
        {
            velocity = Vector3.Zero;
            state.HasRegionPosition = false;
            var client = _session.Client;
            if (client is null || client.Objects.FindObserved(objectId) is not { } snapshot)
            {
                return null;
            }

            // Walk to the root. The library's object table holds no avatars, so a parent it cannot find is looked up in
            // the render scene: an avatar there means this is an attachment, which sounds from its wearer.
            var current = snapshot;
            for (var depth = 0; depth < 16 && current.ParentLocalId != 0; depth++)
            {
                if (client.Objects.TryGetObservedByLocalId(current.RegionHandle, current.ParentLocalId, out var parent) == false)
                {
                    return ResolveWearerSoundPosition(client, current, state, out velocity);
                }

                current = parent;
            }

            Vector3 regionPosition;
            if (client.Objects.TryGetObservedPosition(objectId, out var prim) == false)
            {
                return null;
            }
            else
            {
                regionPosition = prim;
            }

            velocity = current.Velocity ?? Vector3.Zero;
            state.RegionHandle = snapshot.RegionHandle;
            state.RegionPosition = regionPosition;
            state.RootLocalId = current.LocalId;
            state.HasRegionPosition = true;
            return TryGetAudioScenePosition(snapshot.RegionHandle, regionPosition, out var scene) ? scene : null;
        }

        private Vector3? ResolveWearerSoundPosition(SecondLifeClient client, WorldObjectSnapshot attachmentRoot, ObjectSoundState state, out Vector3 velocity)
        {
            velocity = Vector3.Zero;
            if (RenderScene.TryGetObjectByLocalId(attachmentRoot.ParentLocalId, out var wearer) == false
                || wearer is null
                || wearer.Shape != WorldPrimitiveShape.Avatar)
            {
                return null;
            }

            velocity = wearer.Velocity;
            state.RootLocalId = attachmentRoot.ParentLocalId;
            state.HasRegionPosition = TrySceneToRegion(client, wearer.Position, out state.RegionHandle, out state.RegionPosition);
            return wearer.Position;
        }

        /// <summary>updateMute's exception: a sound on the linkset the agent sits on stays audible.</summary>
        private bool IsSelfSeatedOn(SecondLifeClient client, ObjectSoundState state)
        {
            return client.Avatar.FindSeat(SelfId) is { } seat && seat.RegionHandle == state.RegionHandle && seat.LocalId == state.RootLocalId;
        }
    }
}
