using System.Diagnostics;
using System.Numerics;
using LibFopSLop.Avalonia.Audio.Voice;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client.Voice;

namespace LibFopSLop.Avalonia.Audio
{
    /// <summary>LLAudioEngine::AUDIO_TYPE_* secondary gain groups.</summary>
    public enum AudioCategory
    {
        Sfx,
        Ui,
        Ambient,
    }

    /// <summary>The listener (camera by default; MediaSoundsEarLocation) in scene coordinates.</summary>
    public readonly record struct AudioListener(Vector3 Position, Vector3 At, Vector3 Up, Vector3 Velocity, bool UnderWater);

    /// <summary>audio_update_volume inputs (llvieweraudio.cpp:403-470).</summary>
    public readonly record struct AudioLevels(
        float Master,
        float Sfx,
        float Ui,
        float Ambient,
        float Rolloff,
        float UnderwaterRolloff,
        float Doppler,
        bool Muted)
    {
        public static AudioLevels Defaults => new(1f, 0.5f, 0.5f, 0.5f, 1f, 5f, 1f, false);

        public float Category(AudioCategory category)
        {
            return category switch
            {
                AudioCategory.Ui => Ui,
                AudioCategory.Ambient => Ambient,
                _ => Sfx,
            };
        }
    }

    /// <summary>One sound source (<c>LLAudioSource</c>): a trigger one-shot or an object's attached sound.</summary>
    public sealed class AudioSource
    {
        internal AudioSource(Guid key, Guid soundId, Guid ownerId, AudioCategory category, float gain, Vector3? position, bool loop, double createdAt)
        {
            Key = key;
            SoundId = soundId;
            OwnerId = ownerId;
            Category = category;
            Gain = Math.Clamp(gain, 0f, 1f);
            Forced = position is null;
            Position = position ?? Vector3.Zero;
            CreatedAt = createdAt;
            Voice.Reset(null, loop);
        }

        public Guid Key { get; }

        public Guid SoundId { get; internal set; }

        public Guid OwnerId { get; internal set; }

        public AudioCategory Category { get; }

        public float Gain { get; set; }

        /// <summary>How loud the user wants this sound, 0 to 1.</summary>
        public float Level { get; internal set; } = 1f;

        /// <summary>UI and preview sounds: not positioned, priority 1 (<c>setForcedPriority</c>).</summary>
        public bool Forced { get; }

        public Vector3 Position { get; set; }

        public Vector3 Velocity { get; set; }

        /// <summary>Muted by the owner (cutoff radius, parcel hearing); keeps advancing as a virtual voice.</summary>
        public bool Muted { get; set; }

        public bool ClipFailed { get; internal set; }

        /// <summary>Why the owner muted it ("cutoff", "parcel"), for diagnostics.</summary>
        public string? MuteReason { get; set; }

        /// <summary>The object's sound cutoff radius (0 = none), for diagnostics.</summary>
        public float CutoffRadius { get; set; }

        /// <summary>LL_SOUND_FLAG_SYNC_MASTER: slaves start when the global master loops.</summary>
        public bool SyncMaster { get; internal set; }

        /// <summary>LL_SOUND_FLAG_SYNC_SLAVE: waits (silent, not advancing) for the master's next loop.</summary>
        public bool SyncSlave { get; internal set; }

        /// <summary>LL_SOUND_FLAG_QUEUE: the next sound, started when this one ends or its loop wraps.</summary>
        public Guid QueuedSoundId { get; internal set; }

        internal int LastWraps { get; set; }

        public double CreatedAt { get; }

        public float Priority { get; internal set; }

        public float Distance { get; internal set; }

        public bool HasChannel { get; internal set; }

        internal AudioVoice Voice { get; } = new();

        public bool Loop => Voice.Loop;

        public bool Playing => Voice.Clip is not null && Voice.Done == false;

        public bool Done => Voice.Done;
    }

    /// <summary>
    /// The in-world sound engine (AU1; <c>LLAudioEngine</c>). Sources are ranked by priority on each update (50 ms)
    /// and the top <see cref="MaxChannels"/> become audible; the rest advance silently. A source whose clip is ready
    /// gets a free channel at once. Clips are fetched and decoded off the
    /// UI thread into an LRU cache. The output device opens on the first sound, so sessions without audio, the
    /// fixture and tests never touch the device.
    /// </summary>
    public sealed class WorldAudioEngine : IDisposable, ITrimmableCache
    {
        /// <summary>LL_MAX_AUDIO_CHANNELS (llaudioengine.h:53).</summary>
        public const int MaxChannels = 30;

        /// <summary>Upper bound on live sources; the official keeps every source but only 30 channels play.</summary>
        public const int MaxSources = 256;

        /// <summary>A one-shot whose sound has not arrived after this long is dropped instead of playing late.</summary>
        public const double PendingTriggerTimeoutSeconds = 10;

        private const long ClipCacheBytes = 64L * 1024 * 1024;

        /// <summary>Clips up to this size (3 s) stay when idle: footsteps and clicks come again, and should start at once.</summary>
        internal const long ShortClipBytes = 256 * 1024;

        internal static readonly TimeSpan ClipIdleTime = TimeSpan.FromMinutes(2);
        private static readonly TimeSpan s_pressureClipIdleTime = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan s_failedRetry = TimeSpan.FromSeconds(60);
        private readonly AudioMixer _mixer = new();
        private readonly Dictionary<Guid, AudioSource> _sources = [];
        private readonly List<AudioSource> _ranked = [];
        private readonly Dictionary<Guid, AudioClip> _clips = [];
        private readonly LinkedList<Guid> _clipOrder = new();
        private readonly Dictionary<Guid, LinkedListNode<Guid>> _clipNodes = [];
        private readonly Dictionary<Guid, long> _clipUsed = [];
        private readonly HashSet<Guid> _loading = [];
        private readonly Dictionary<Guid, DateTime> _failed = [];
        private readonly Func<IVoiceAudioDevice>? _outputFactory;
        private readonly object _clipGate = new();
        private Func<Guid, CancellationToken, Task<byte[]?>>? _fetch;
        private CancellationTokenSource _fetchLifetime = new();
        private IVoiceAudioDevice? _output;
        private long _clipBytes;
        private long _clipBytesReleased;
        private bool _disposed;
        private long _triggered;
        private long _dropped;

        /// <param name="outputFactory">Creates the output device; null keeps the engine silent (tests drive
        /// <see cref="Mixer"/> directly).</param>
        public WorldAudioEngine(Func<IVoiceAudioDevice>? outputFactory)
        {
            _outputFactory = outputFactory;
        }

        /// <summary>The platform device shared with voice (WASAPI shared-mode render on Windows, a pull clock elsewhere).</summary>
        public static IVoiceAudioDevice CreateDefaultOutput() => VoiceAudioDevices.CreateDefault(isForVoice: false);

        /// <summary>The render endpoint in use (empty while closed or before the device reports it).</summary>
        public string OutputName => _output?.OutputName ?? string.Empty;

        /// <summary>How often the output went along to another device.</summary>
        public int OutputMoves => _output?.RenderMoves ?? 0;

        /// <summary>Goes to the device the user picked, if the output is open. Later it opens there.</summary>
        public void MoveOutput()
        {
            _output?.StartPlayback(_mixer, SoundOutput.ChosenId);
        }

        internal void PretendDefaultOutputChanged()
        {
            if (OperatingSystem.IsWindows() && _output is Voice.WasapiVoiceDevice device)
            {
                device.PretendDefaultChanged();
            }
        }

        public AudioMixer Mixer => _mixer;

        public AudioLevels Levels { get; private set; } = AudioLevels.Defaults;

        public AudioListener Listener { get; private set; } = new(Vector3.Zero, Vector3.UnitX, Vector3.UnitZ, Vector3.Zero, false);

        public long TriggeredCount => Interlocked.Read(ref _triggered);

        public long DroppedCount => Interlocked.Read(ref _dropped);

        public string? OutputError { get; private set; }

        public bool OutputOpen => _output is not null;

        /// <summary>Sets the sound fetcher (the session's asset download); resets in-flight loads.</summary>
        public void SetFetcher(Func<Guid, CancellationToken, Task<byte[]?>>? fetch)
        {
            _fetchLifetime.Cancel();
            _fetchLifetime.Dispose();
            _fetchLifetime = new CancellationTokenSource();
            _fetch = fetch;
            lock (_clipGate)
            {
                _loading.Clear();
            }
        }

        /// <summary>
        /// <c>LLAudioEngine::triggerSound</c> (:875-900): a one-shot at a scene position, or a forced-priority UI sound
        /// when <paramref name="position"/> is null. Dropped while muted, as the official returns early.
        /// </summary>
        public AudioSource? Trigger(Guid soundId, Guid ownerId, float gain, AudioCategory category, Vector3? position, double now)
        {
            if (_disposed || soundId == Guid.Empty || Levels.Muted)
            {
                return null;
            }

            lock (_mixer.Gate)
            {
                if (_sources.Count >= MaxSources && EvictLowestPriority() == false)
                {
                    Interlocked.Increment(ref _dropped);
                    return null;
                }

                var source = new AudioSource(Guid.NewGuid(), soundId, ownerId, category, gain, position, loop: false, now);
                Attach(source);
                // A cached one-shot starts now, not at the next engine update: until then its voice would advance
                // silently, and a short sound (a kiss, a footstep) would be over before it was ever heard.
                AdmitLocked(source);
                Interlocked.Increment(ref _triggered);
                return source;
            }
        }

        /// <summary>Adds an externally keyed source (object attached sounds); replaces an existing one with that key.</summary>
        public AudioSource AddSource(Guid key, Guid soundId, Guid ownerId, float gain, AudioCategory category, Vector3 position, bool loop, double now, bool syncMaster = false, bool syncSlave = false)
        {
            lock (_mixer.Gate)
            {
                RemoveLocked(key);
                var source = new AudioSource(key, soundId, ownerId, category, gain, position, loop, now)
                {
                    SyncMaster = syncMaster,
                    SyncSlave = syncSlave,
                };
                source.Voice.Waiting = syncSlave;
                Attach(source);
                return source;
            }
        }

        /// <summary>Fetches and decodes a sound ahead of use (<c>process_preload_sound</c>).</summary>
        public void Preload(Guid soundId)
        {
            if (soundId != Guid.Empty && TryGetClip(soundId) is null)
            {
                RequestClip(soundId);
            }
        }

        /// <summary>Queues the next sound on a source (LL_SOUND_FLAG_QUEUE).</summary>
        public void Queue(AudioSource source, Guid soundId)
        {
            lock (_mixer.Gate)
            {
                source.QueuedSoundId = soundId;
            }

            Preload(soundId);
        }

        public AudioSource? GetSource(Guid key)
        {
            lock (_mixer.Gate)
            {
                return _sources.GetValueOrDefault(key);
            }
        }

        public void RemoveSource(Guid key)
        {
            lock (_mixer.Gate)
            {
                RemoveLocked(key);
            }
        }

        /// <summary>Restarts a source with another sound (attached sound changes keep the source).</summary>
        public void Restart(AudioSource source, Guid soundId, bool loop, bool syncMaster = false, bool syncSlave = false)
        {
            lock (_mixer.Gate)
            {
                source.SoundId = soundId;
                source.ClipFailed = false;
                source.QueuedSoundId = Guid.Empty;
                source.SyncMaster = syncMaster;
                source.SyncSlave = syncSlave;
                source.LastWraps = 0;
                source.Voice.Reset(TryGetClip(soundId), loop);
                source.Voice.Waiting = syncSlave;
            }

            if (source.Voice.Clip is null)
            {
                RequestClip(soundId);
            }
        }

        public void Stop(AudioSource source)
        {
            lock (_mixer.Gate)
            {
                source.Voice.Done = true;
            }
        }

        public int SourceCount
        {
            get
            {
                lock (_mixer.Gate)
                {
                    return _sources.Count;
                }
            }
        }

        public void Clear()
        {
            lock (_mixer.Gate)
            {
                foreach (var source in _sources.Values)
                {
                    _mixer.RemoveVoice(source.Voice);
                }

                _sources.Clear();
            }
        }

        private void Attach(AudioSource source)
        {
            _sources[source.Key] = source;
            _mixer.AddVoice(source.Voice);
            source.Voice.Clip = TryGetClip(source.SoundId);
            if (source.Voice.Clip is null)
            {
                RequestClip(source.SoundId);
            }
            else
            {
                EnsureOutput();
            }
        }

        private bool EvictLowestPriority()
        {
            AudioSource? lowest = null;
            foreach (var source in _sources.Values)
            {
                if (source.Loop == false && (lowest is null || source.Priority < lowest.Priority))
                {
                    lowest = source;
                }
            }

            if (lowest is null)
            {
                return false;
            }

            RemoveLocked(lowest.Key);
            return true;
        }

        private void RemoveLocked(Guid key)
        {
            if (_sources.Remove(key, out var existing))
            {
                _mixer.RemoveVoice(existing.Voice);
            }
        }

        /// <summary>
        /// Per world tick (<c>LLAudioEngine::idle</c> + the OpenAL channel updates): source gains, pan and Doppler from
        /// the listener, priority ranking into the channel limit, finished and stale sources removed.
        /// </summary>
        public void Update(AudioListener listener, AudioLevels levels, double now)
        {
            if (_disposed)
            {
                return;
            }

            Listener = listener;
            Levels = levels;
            var rolloff = listener.UnderWater ? levels.UnderwaterRolloff : levels.Rolloff;
            lock (_mixer.Gate)
            {
                _mixer.MasterGain = levels.Muted ? 0f : Math.Clamp(levels.Master, 0f, 1f);
                _ranked.Clear();
                List<Guid>? finished = null;
                foreach (var source in _sources.Values)
                {
                    var voice = source.Voice;
                    if (source.QueuedSoundId != Guid.Empty
                        && (voice.Done || voice.Clip is null || (voice.Loop && voice.Wraps != source.LastWraps)))
                    {
                        // LLAudioEngine::idle (:323-400): switch to the queued sound when the current one has finished
                        // or its loop just wrapped; a queued sound still loading keeps the source alive.
                        if (TryGetClip(source.QueuedSoundId) is { } queued)
                        {
                            source.SoundId = queued.Id;
                            source.QueuedSoundId = Guid.Empty;
                            var loop = voice.Loop;
                            voice.Reset(queued, loop);
                        }
                        else if (voice.Done)
                        {
                            RequestClip(source.QueuedSoundId);
                            continue;
                        }
                    }

                    source.LastWraps = voice.Wraps;
                    if (voice.Done
                        || source.ClipFailed
                        || (voice.Clip is null && source.Loop == false && now - source.CreatedAt > PendingTriggerTimeoutSeconds))
                    {
                        (finished ??= []).Add(source.Key);
                        continue;
                    }

                    ApplyGainsLocked(source, listener, levels, rolloff);
                    _ranked.Add(source);
                }

                if (finished is not null)
                {
                    foreach (var key in finished)
                    {
                        RemoveLocked(key);
                    }
                }

                // Highest priority first; muted sources (priority 0) never take a channel.
                _ranked.Sort(static (a, b) => b.Priority.CompareTo(a.Priority));
                SyncSlaves();
                for (var index = 0; index < _ranked.Count; index++)
                {
                    var source = _ranked[index];
                    var audible = index < MaxChannels && source.Muted == false && source.Voice.Clip is not null;
                    source.HasChannel = audible;
                    source.Voice.Audible = audible;
                }
            }
        }

        /// <summary>
        /// How loud the user wants single sounds, 0 to 1; those that are missing are as loud as they come. Replaced as a whole, never changed.
        /// </summary>
        public IReadOnlyDictionary<Guid, float> SoundLevels { get; set; } = System.Collections.Frozen.FrozenDictionary<Guid, float>.Empty;

        private float SoundLevel(Guid soundId)
        {
            var levels = SoundLevels;
            return levels.Count > 0 && levels.TryGetValue(soundId, out var level) ? level : 1f;
        }

        /// <summary>Distance, priority, gains, pan and Doppler of one source for the listener; caller holds the gate.</summary>
        private void ApplyGainsLocked(AudioSource source, AudioListener listener, AudioLevels levels, float rolloff)
        {
            var voice = source.Voice;
            var toSource = source.Position - listener.Position;
            var distanceSquared = source.Forced ? 0f : toSource.LengthSquared();
            source.Distance = MathF.Sqrt(distanceSquared);
            source.Level = SoundLevel(source.SoundId);
            source.Priority = AudioSpatial.Priority(source.Gain * source.Level, distanceSquared, source.Forced, source.Muted);
            var gain = source.Gain * source.Level * Math.Clamp(levels.Category(source.Category), 0f, 1f);
            if (source.Forced || voice.Clip is { Channels: 2 })
            {
                // Forced sources are listener-relative at the origin; stereo buffers are never spatialised.
                var centre = voice.Clip is { Channels: 2 } ? gain : gain * MathF.Sqrt(0.5f);
                voice.TargetLeft = centre;
                voice.TargetRight = centre;
                voice.Pitch = 1f;
            }
            else
            {
                gain *= AudioSpatial.DistanceGain(source.Distance, rolloff);
                var (left, right) = AudioSpatial.Pan(toSource, listener.At, listener.Up);
                voice.TargetLeft = gain * left;
                voice.TargetRight = gain * right;
                voice.Pitch = AudioSpatial.DopplerPitch(toSource, listener.Velocity, source.Velocity, levels.Doppler);
            }
        }

        /// <summary>
        /// Gives a source whose clip is ready its gains and, when one of the <see cref="MaxChannels"/> channels is
        /// free, a channel straight away (the official engine assigns channels every frame in <c>LLAudioEngine::idle</c>).
        /// The next <see cref="Update"/> re-ranks it with the rest. Caller holds the gate.
        /// </summary>
        private void AdmitLocked(AudioSource source)
        {
            if (source.Voice.Clip is null || source.Muted || source.Voice.Audible)
            {
                return;
            }

            var levels = Levels;
            var listener = Listener;
            ApplyGainsLocked(source, listener, levels, listener.UnderWater ? levels.UnderwaterRolloff : levels.Rolloff);
            var channels = 0;
            foreach (var other in _sources.Values)
            {
                if (other.HasChannel)
                {
                    channels++;
                }
            }

            if (channels < MaxChannels)
            {
                source.HasChannel = true;
                source.Voice.Audible = true;
            }
        }

        private Guid _syncMasterKey;
        private int _syncMasterWraps;

        /// <summary>
        /// The global sync master is the highest-priority unmuted master (llaudioengine.cpp:416-470). When it has
        /// looped since the last tick, waiting slaves start at the master's playback offset (<c>playSynced</c>).
        /// </summary>
        private void SyncSlaves()
        {
            AudioSource? master = null;
            foreach (var source in _ranked)
            {
                if (source.SyncMaster && source.Muted == false && source.Playing && source.Voice.Waiting == false)
                {
                    master = source;
                    break;
                }
            }

            if (master is null)
            {
                _syncMasterKey = Guid.Empty;
                return;
            }

            var looped = master.Key == _syncMasterKey && master.Voice.Wraps != _syncMasterWraps;
            _syncMasterKey = master.Key;
            _syncMasterWraps = master.Voice.Wraps;
            if (looped == false || master.Voice.Clip is not { } masterClip)
            {
                return;
            }

            var offsetSeconds = master.Voice.Cursor / masterClip.SampleRate;
            foreach (var source in _ranked)
            {
                if (source.SyncSlave && source.Voice.Waiting && source.Voice.Clip is { Frames: > 0 } clip)
                {
                    source.Voice.Cursor = offsetSeconds * clip.SampleRate % clip.Frames;
                    source.Voice.Waiting = false;
                }
            }
        }

        private AudioClip? TryGetClip(Guid soundId)
        {
            lock (_clipGate)
            {
                if (_clips.TryGetValue(soundId, out var clip))
                {
                    var node = _clipNodes[soundId];
                    _clipOrder.Remove(node);
                    _clipOrder.AddFirst(node);
                    _clipUsed[soundId] = Stopwatch.GetTimestamp();
                    return clip;
                }

                return null;
            }
        }

        private void RequestClip(Guid soundId)
        {
            var fetch = _fetch;
            if (fetch is null)
            {
                return;
            }

            var recentlyFailed = false;
            lock (_clipGate)
            {
                if (_clips.ContainsKey(soundId) || _loading.Contains(soundId))
                {
                    return;
                }

                recentlyFailed = _failed.TryGetValue(soundId, out var failedAt) && TrueTime.UtcNow.UtcDateTime - failedAt < s_failedRetry;
                if (recentlyFailed == false)
                {
                    _loading.Add(soundId);
                }
            }

            // Lock order is always mixer -> clip; never take the mixer lock while holding the clip lock.
            if (recentlyFailed)
            {
                MarkFailed(soundId);
                return;
            }

            var token = _fetchLifetime.Token;
            _ = Task.Run(async () =>
            {
                AudioClip? clip = null;
                try
                {
                    var bytes = await fetch(soundId, token).ConfigureAwait(false);
                    if (bytes is { Length: > 0 })
                    {
                        // A Vorbis decode is tens of milliseconds of processor time: below the frame's threads, like
                        // the other asset decodes (not paced: a sound should start close to its trigger).
                        using (World.WorldWorkBudget.EnterBackground(paced: false))
                        {
                            clip = AudioClip.Decode(soundId, bytes);
                        }
                    }
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    clip = null;
                }

                if (token.IsCancellationRequested)
                {
                    return;
                }

                lock (_clipGate)
                {
                    _loading.Remove(soundId);
                    if (clip is null)
                    {
                        _failed[soundId] = TrueTime.UtcNow.UtcDateTime;
                    }
                    else
                    {
                        _failed.Remove(soundId);
                        AddClip(clip);
                    }
                }

                if (clip is null)
                {
                    MarkFailed(soundId);
                }
                else
                {
                    DeliverClip(clip);
                }
            });
        }

        private void MarkFailed(Guid soundId)
        {
            lock (_mixer.Gate)
            {
                foreach (var source in _sources.Values)
                {
                    if (source.SoundId == soundId && source.Voice.Clip is null)
                    {
                        source.ClipFailed = true;
                    }
                }
            }
        }

        internal void DeliverClip(AudioClip clip)
        {
            var delivered = false;
            lock (_mixer.Gate)
            {
                foreach (var source in _sources.Values)
                {
                    if (source.SoundId == clip.Id && source.Voice.Clip is null)
                    {
                        source.Voice.Clip = clip;
                        // Starts at the right gain at once (see Trigger); mute state set since the source was
                        // added still applies.
                        AdmitLocked(source);
                        delivered = true;
                    }
                }
            }

            if (delivered)
            {
                EnsureOutput();
            }
        }

        private void AddClip(AudioClip clip)
        {
            _clips[clip.Id] = clip;
            _clipNodes[clip.Id] = _clipOrder.AddFirst(clip.Id);
            _clipUsed[clip.Id] = Stopwatch.GetTimestamp();
            _clipBytes += clip.Bytes;
            // Evict least recently used clips over the budget; a playing voice keeps its own reference.
            while (_clipBytes > ClipCacheBytes && _clipOrder.Last is { } last && last.Value != clip.Id)
            {
                RemoveClip(last.Value);
            }
        }

        private long RemoveClip(Guid soundId)
        {
            if (_clips.Remove(soundId, out var clip) == false)
            {
                return 0;
            }

            _clipOrder.Remove(_clipNodes[soundId]);
            _clipNodes.Remove(soundId);
            _clipUsed.Remove(soundId);
            _clipBytes -= clip.Bytes;
            return clip.Bytes;
        }

        string ITrimmableCache.Name => "sounds";

        int ITrimmableCache.TrimPriority => 4;

        long ITrimmableCache.EstimatedBytes => ClipStats().Bytes;

        long ITrimmableCache.Trim(MemoryPressure level) => level switch
        {
            MemoryPressure.Critical => ReleaseIdleClips(TimeSpan.Zero, 0),
            MemoryPressure.Elevated => ReleaseIdleClips(s_pressureClipIdleTime, ShortClipBytes),
            _ => 0,
        };

        void ITrimmableCache.TidyIdle() => ReleaseIdleClips(ClipIdleTime, ShortClipBytes);

        /// <summary>
        /// Decoded sounds are about ten times their files, which stay in the disk cache. In a busy city 62 of 69 clips, 60 MB,
        /// belonged to no source. A clip that a source holds stays: dropping it would free nothing and decode it twice.
        /// </summary>
        internal long ReleaseIdleClips(TimeSpan idle, long keepBytes)
        {
            long released = 0;
            lock (_mixer.Gate)
            {
                lock (_clipGate)
                {
                    foreach (var source in _sources.Values)
                    {
                        if (source.Voice.Clip is { } held && _clipUsed.ContainsKey(held.Id))
                        {
                            _clipUsed[held.Id] = Stopwatch.GetTimestamp();
                        }
                    }

                    HashSet<Guid> inUse = [.. _sources.Values.Select(static source => source.Voice.Clip?.Id ?? Guid.Empty)];
                    foreach (var clip in _clips.Values.ToArray())
                    {
                        if (clip.Bytes > keepBytes && inUse.Contains(clip.Id) == false && Stopwatch.GetElapsedTime(_clipUsed[clip.Id]) >= idle)
                        {
                            released += RemoveClip(clip.Id);
                        }
                    }
                }
            }

            Interlocked.Add(ref _clipBytesReleased, released);
            return released;
        }

        internal long ClipBytesReleased => Interlocked.Read(ref _clipBytesReleased);

        internal void CacheClipForTests(AudioClip clip)
        {
            lock (_clipGate)
            {
                AddClip(clip);
            }
        }

        public (int Clips, long Bytes, int Loading) ClipStats()
        {
            lock (_clipGate)
            {
                return (_clips.Count, _clipBytes, _loading.Count);
            }
        }

        /// <summary>A snapshot of live sources for diagnostics.</summary>
        public IReadOnlyList<AudioSource> SnapshotSources()
        {
            lock (_mixer.Gate)
            {
                return [.. _sources.Values];
            }
        }

        /// <summary>Opens the device for a stream that has no clip (wind noise).</summary>
        public void EnsureOutputOpen() => EnsureOutput();

        private void EnsureOutput()
        {
            if (_output is not null || _outputFactory is null || _disposed || OutputError is not null)
            {
                return;
            }

            try
            {
                var output = _outputFactory();
                output.StartPlayback(_mixer, SoundOutput.ChosenId);
                if (output.IsPlaying == false && output.LastError is { } failure)
                {
                    output.Dispose();
                    OutputError = failure;
                    return;
                }

                _output = output;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // No device (headless, remote session): stay silent but keep the sources and statistics.
                OutputError = error.Message;
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _fetchLifetime.Cancel();
            _output?.StopPlayback();
            _output?.Dispose();
            _output = null;
            Clear();
        }
    }
}
