using System.Collections.Concurrent;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>One image file tracked as a local texture (LLLocalBitmap).</summary>
    public sealed class LocalTextureUnit
    {
        internal LocalTextureUnit(string path, Guid worldId, DateTime lastWriteUtc, int width, int height)
        {
            Path = path;
            ShortName = System.IO.Path.GetFileNameWithoutExtension(path);
            WorldId = worldId;
            LastWriteUtc = lastWriteUtc;
            Width = width;
            Height = height;
        }

        /// <summary>Stable id for the list (mTrackingID).</summary>
        public Guid TrackingId { get; } = Guid.NewGuid();

        public string Path { get; }

        public string ShortName { get; }

        /// <summary>The texture id faces use; regenerated whenever the file changes (mWorldID).</summary>
        public Guid WorldId { get; internal set; }

        public DateTime LastWriteUtc { get; internal set; }

        public int Width { get; internal set; }

        public int Height { get; internal set; }

        /// <summary>Update attempts left after a failed re-decode (LL_LOCAL_UPDATE_RETRIES).</summary>
        public int RetriesLeft { get; internal set; } = LocalTextureRegistry.UpdateRetries;

        /// <summary>The file disappeared or kept failing to decode; no further updates (LS_BROKEN).</summary>
        public bool Broken { get; internal set; }

        /// <summary>
        /// Earlier world ids of this file, oldest first. They keep resolving to the current file so faces the id swap
        /// could not rewrite (other owners' prims, normal/specular/PBR/light channels) reload the new pixels locally,
        /// as updateUserPrims/updateGLTFMaterials swap render state without a server change. Guarded by the registry.
        /// </summary>
        internal List<Guid> RetiredIds { get; } = [];
    }

    /// <summary>
    /// Local textures (LLLocalBitmapMgr, lllocalbitmaps.cpp): image files given client-only texture ids that faces can use.
    /// The texture services read a local id's pixels from its file instead of the grid; <see cref="Heartbeat"/> (every
    /// <see cref="HeartbeatInterval"/>, LL_LOCAL_TIMER_HEARTBEAT) re-decodes changed files, gives them a fresh world id and
    /// raises <see cref="WorldIdReplaced"/> so users of the old id switch over (replaceIDs). Lookups are lock-free for the
    /// texture decode threads.
    /// </summary>
    public sealed class LocalTextureRegistry
    {
        public const int UpdateRetries = 5;

        public static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(3);

        /// <summary>IMG_DEFAULT (indra_constants.cpp:43): what faces get when their local texture is removed.</summary>
        public static readonly Guid DefaultTexture = new("d2114404-dd59-4a4d-8e6c-49359e91bbf0");

        private readonly ConcurrentDictionary<Guid, LocalTextureUnit> _byWorldId = new();
        // Every id a removed unit ever had: fetches of these show DefaultTexture (LL_LOCAL_REPLACE_ON_DEL, IMG_DEFAULT).
        private readonly ConcurrentDictionary<Guid, byte> _removedIds = new();
        private readonly List<LocalTextureUnit> _units = [];
        private readonly object _gate = new();
        private int _heartbeatRunning;

        public static LocalTextureRegistry Shared { get; } = new();

        /// <summary>Raised (on a worker thread) with the unit, the old world id and the new one (Guid.Empty on removal).</summary>
        public event Action<LocalTextureUnit, Guid, Guid>? WorldIdReplaced;

        /// <summary>Raised after the list changes.</summary>
        public event Action? Changed;

        public int Count
        {
            get
            {
                lock (_gate)
                {
                    return _units.Count;
                }
            }
        }

        public LocalTextureUnit[] Snapshot()
        {
            lock (_gate)
            {
                return [.. _units];
            }
        }

        public bool IsLocal(Guid worldId) => _byWorldId.ContainsKey(worldId);

        /// <summary>True for any id of a removed unit; texture fetches substitute <see cref="DefaultTexture"/>.</summary>
        public bool IsRemoved(Guid worldId) => _removedIds.IsEmpty == false && _removedIds.ContainsKey(worldId);

        /// <summary>The unit's current and earlier world ids (renderers drop these to reload the file).</summary>
        public Guid[] AllWorldIds(LocalTextureUnit unit)
        {
            lock (_gate)
            {
                return [.. unit.RetiredIds, unit.WorldId];
            }
        }

        public bool TryGetPath(Guid worldId, out string path)
        {
            if (_byWorldId.TryGetValue(worldId, out var unit))
            {
                path = unit.Path;
                return true;
            }

            path = string.Empty;
            return false;
        }

        public LocalTextureUnit? Find(Guid trackingId)
        {
            lock (_gate)
            {
                return _units.Find(unit => unit.TrackingId == trackingId);
            }
        }

        /// <summary>
        /// Adds a file (LLLocalBitmapMgr::addUnit): checks the extension and dimensions (checkTextureDimensions) and that it
        /// decodes, off the calling thread. Returns the unit, or an error message.
        /// </summary>
        public async Task<(LocalTextureUnit? Unit, string? Error)> AddAsync(string path, CancellationToken cancellationToken = default)
        {
            if (LocalImageDecoder.IsSupportedExtension(path) == false)
            {
                return (null, $"{Path.GetFileName(path)}: not a supported image type ({string.Join(", ", LocalImageDecoder.Extensions)}).");
            }

            var probe = await Task.Run(() => Probe(path), cancellationToken).ConfigureAwait(false);
            if (probe.Error is not null)
            {
                return (null, probe.Error);
            }

            var unit = new LocalTextureUnit(Path.GetFullPath(path), Guid.NewGuid(), probe.LastWriteUtc, probe.Width, probe.Height);
            lock (_gate)
            {
                _units.Add(unit);
            }

            _byWorldId[unit.WorldId] = unit;
            Changed?.Invoke();
            return (unit, null);
        }

        /// <summary>Removes a unit (delUnit); users of its id are switched to <see cref="DefaultTexture"/> (LL_LOCAL_REPLACE_ON_DEL).</summary>
        public bool Remove(Guid trackingId)
        {
            LocalTextureUnit? unit;
            lock (_gate)
            {
                unit = _units.Find(candidate => candidate.TrackingId == trackingId);
                if (unit is null)
                {
                    return false;
                }

                _units.Remove(unit);
            }

            WorldIdReplaced?.Invoke(unit, unit.WorldId, Guid.Empty);
            foreach (var id in AllWorldIds(unit))
            {
                _removedIds[id] = 0;
                _byWorldId.TryRemove(id, out _);
            }
            Changed?.Invoke();
            return true;
        }

        /// <summary>
        /// One heartbeat (LLLocalBitmap::updateSelf for every unit): a missing file breaks the unit; a changed write time
        /// re-decodes it, and on success the unit gets a new world id and <see cref="WorldIdReplaced"/> fires; a decode failure
        /// retries on later beats until <see cref="UpdateRetries"/> run out (some editors lock the file while writing). Only
        /// file timestamps are read when nothing changed. Overlapping calls are skipped.
        /// </summary>
        public async Task<int> Heartbeat()
        {
            if (Interlocked.Exchange(ref _heartbeatRunning, 1) == 1)
            {
                return 0;
            }

            try
            {
                var updated = 0;
                foreach (var unit in Snapshot())
                {
                    if (unit.Broken)
                    {
                        continue;
                    }

                    if (File.Exists(unit.Path) == false)
                    {
                        unit.Broken = true;
                        DiagnosticsHub.Record("local-texture", "Local texture file was not found; updates stopped.", new { unit.Path });
                        Changed?.Invoke();
                        continue;
                    }

                    var lastWrite = File.GetLastWriteTimeUtc(unit.Path);
                    if (lastWrite == unit.LastWriteUtc)
                    {
                        continue;
                    }

                    var probe = await Task.Run(() => Probe(unit.Path)).ConfigureAwait(false);
                    if (probe.Error is not null)
                    {
                        if (unit.RetriesLeft > 0)
                        {
                            unit.RetriesLeft--;
                        }
                        else
                        {
                            unit.Broken = true;
                            DiagnosticsHub.Record("local-texture", "Local texture could not be decoded after retries; updates stopped.", new { unit.Path, retries = UpdateRetries });
                            Changed?.Invoke();
                        }

                        continue;
                    }

                    var oldId = unit.WorldId;
                    var newId = Guid.NewGuid();
                    unit.LastWriteUtc = probe.LastWriteUtc;
                    unit.Width = probe.Width;
                    unit.Height = probe.Height;
                    unit.RetriesLeft = UpdateRetries;
                    lock (_gate)
                    {
                        unit.RetiredIds.Add(oldId);
                        unit.WorldId = newId;
                    }

                    // The old id stays mapped to the unit so its users reload the edited file.
                    _byWorldId[newId] = unit;
                    WorldIdReplaced?.Invoke(unit, oldId, newId);
                    updated++;
                    DiagnosticsHub.Record("local-texture", "Local texture file changed; new texture id.", new { unit.Path, oldId, newId, unit.Width, unit.Height });
                    Changed?.Invoke();
                }

                return updated;
            }
            finally
            {
                Volatile.Write(ref _heartbeatRunning, 0);
            }
        }

        private static (string? Error, DateTime LastWriteUtc, int Width, int Height) Probe(string path)
        {
            try
            {
                var lastWrite = File.GetLastWriteTimeUtc(path);
                var bytes = File.ReadAllBytes(path);
                if (LocalImageDecoder.TryReadDimensions(bytes, out var width, out var height) == false)
                {
                    return ($"{Path.GetFileName(path)}: the image header could not be read.", lastWrite, 0, 0);
                }

                if (width > LocalImageDecoder.MaximumSourceDimension || height > LocalImageDecoder.MaximumSourceDimension)
                {
                    return ($"{Path.GetFileName(path)}: images may be at most {LocalImageDecoder.MaximumSourceDimension} × {LocalImageDecoder.MaximumSourceDimension}.", lastWrite, width, height);
                }

                var decoded = LocalImageDecoder.Decode(bytes);
                return decoded is null
                    ? ($"{Path.GetFileName(path)}: the image could not be decoded.", lastWrite, width, height)
                    : (null, lastWrite, decoded.Width, decoded.Height);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Jpeg2000.Jpeg2000Exception)
            {
                return ($"{Path.GetFileName(path)}: {exception.Message}", DateTime.MinValue, 0, 0);
            }
        }
    }
}
