using System.Diagnostics;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Downloads and caches decoded .anm animation assets through the viewer asset capability.</summary>
    public sealed class WorldAnimationAssetService
    {
        private const int MaximumCacheEntries = 256;
        private const int MaximumSourceBytes = 8 * 1024 * 1024;
        private readonly Lock _gate = new();
        private readonly Dictionary<Guid, CacheEntry> _cache = [];
        private readonly Dictionary<Guid, Failure> _failures = [];
        private long _accessSequence;

        /// <summary>Diagnostics: decoded animations currently retained by the session cache.</summary>
        public int CachedEntryCount
        {
            get
            {
                lock (_gate)
                {
                    return _cache.Count;
                }
            }
        }

        /// <summary>Diagnostics: managed bytes held by completed animation curves.</summary>
        public long LiveResultBytes
        {
            get
            {
                lock (_gate)
                {
                    long bytes = 0;
                    foreach (var entry in _cache.Values)
                    {
                        var task = entry.Load;
                        if (task.IsCompletedSuccessfully == true && task.Result is { } animation)
                        {
                            bytes += animation.EstimateMemoryBytes();
                        }
                    }

                    return bytes;
                }
            }
        }

        /// <summary>Diagnostics: drops every decoded animation so the next request reloads it.</summary>
        public int ClearCache()
        {
            lock (_gate)
            {
                var count = _cache.Count;
                _cache.Clear();
                _failures.Clear();
                return count;
            }
        }

        /// <summary>Puts an animation in that is on no server, for <see cref="ViewModels.MainViewModel.TryAnimationAsync"/>.</summary>
        internal void Install(Guid animationId, SecondLifeAnimation animation)
        {
            lock (_gate)
            {
                _cache[animationId] = new CacheEntry(Task.FromResult<SecondLifeAnimation?>(animation)) { LastAccess = ++_accessSequence };
                TrimCompletedEntries();
            }
        }

        public Task<SecondLifeAnimation?> GetAsync(SecondLifeClient client, Guid animationId, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(client);
            if (animationId == Guid.Empty)
            {
                return Task.FromResult<SecondLifeAnimation?>(null);
            }

            Task<SecondLifeAnimation?> task;
            lock (_gate)
            {
                if (_cache.TryGetValue(animationId, out var entry) == false)
                {
                    if (_failures.TryGetValue(animationId, out var failure) == true
                        && Environment.TickCount64 < failure.RetryAtMilliseconds)
                    {
                        return Task.FromResult<SecondLifeAnimation?>(null);
                    }

                    entry = new CacheEntry(DownloadAndDecodeAsync(client, animationId));
                    _cache[animationId] = entry;
                    TrimCompletedEntries();
                    _ = entry.Load.ContinueWith(
                        completed => Complete(animationId, completed),
                        CancellationToken.None,
                        TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }

                entry.LastAccess = ++_accessSequence;
                task = entry.Load;
            }

            return task.WaitAsync(cancellationToken);
        }

        /// <summary>
        /// A failed download or decode must not stick as a permanently-null entry: the avatar would keep that animation
        /// missing for the whole session (a bento tail or face part frozen in its bind pose) even though the next
        /// animation-state update would have retried it. The entry goes, and a later request fetches again; each further
        /// failure waits longer, because an animation whose asset is gone is asked for on every state update.
        /// </summary>
        private void Complete(Guid animationId, Task<SecondLifeAnimation?> completed)
        {
            lock (_gate)
            {
                if (completed.Status == TaskStatus.RanToCompletion && completed.Result is not null)
                {
                    _failures.Remove(animationId);
                    return;
                }

                if (_cache.TryGetValue(animationId, out var current) == true
                    && ReferenceEquals(current.Load, completed) == true)
                {
                    _cache.Remove(animationId);
                }

                if (_failures.Count >= MaximumCacheEntries)
                {
                    _failures.Clear();
                }

                var count = _failures.TryGetValue(animationId, out var earlier) == true ? earlier.Count + 1 : 1;
                _failures[animationId] = new Failure(count, Environment.TickCount64 + (long)RetryDelay(count).TotalMilliseconds);
            }
        }

        /// <summary>The wait after the given number of failures in a row: 2 s, doubling up to five minutes.</summary>
        internal static TimeSpan RetryDelay(int failures)
        {
            return TimeSpan.FromSeconds(Math.Min(300, 2 * Math.Pow(2, Math.Clamp(failures - 1, 0, 10))));
        }

        /// <summary>Removes the least recently used finished entries past the limit; the caller holds the lock.</summary>
        private void TrimCompletedEntries()
        {
            while (_cache.Count > MaximumCacheEntries)
            {
                var oldest = Guid.Empty;
                var oldestAccess = long.MaxValue;
                foreach (var pair in _cache)
                {
                    if (pair.Value.Load.IsCompleted == true && pair.Value.LastAccess < oldestAccess)
                    {
                        oldest = pair.Key;
                        oldestAccess = pair.Value.LastAccess;
                    }
                }

                if (oldestAccess == long.MaxValue)
                {
                    return;
                }

                _cache.Remove(oldest);
            }
        }

        private sealed class CacheEntry(Task<SecondLifeAnimation?> load)
        {
            public Task<SecondLifeAnimation?> Load { get; } = load;

            public long LastAccess { get; set; }
        }

        private readonly record struct Failure(int Count, long RetryAtMilliseconds);

        private static async Task<SecondLifeAnimation?> DownloadAndDecodeAsync(SecondLifeClient client, Guid animationId)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var bytes = await client.Inventory
                    .GetAnimationAsync(animationId, timeout.Token)
                    .ConfigureAwait(false);
                if (bytes.Length == 0 || bytes.Length > MaximumSourceBytes)
                {
                    DiagnosticsHub.Record("animation", "Animation source size was rejected.", new
                    {
                        animationId,
                        bytes = bytes.Length,
                    });
                    return null;
                }

                var animation = await Task.Run(() => SecondLifeAnimation.Load(bytes)).ConfigureAwait(false);
                DiagnosticsHub.Record("animation", "Decoded avatar animation.", new
                {
                    animationId,
                    animation.BasePriority,
                    animation.Duration,
                    animation.Loop,
                    joints = animation.Joints.Count,
                    // Full joint list: bento animations that never reach a body part are invisible in a
                    // bare joint count, and tail/joint name mismatches are the usual cause.
                    jointNames = animation.Joints.Select(joint => joint.JointName).ToArray(),
                    rotationKeys = animation.Joints.Sum(joint => joint.RotationKeys.Count),
                    positionKeys = animation.Joints.Sum(joint => joint.PositionKeys.Count),
                    positionRanges = animation.Joints
                        .Where(joint => joint.PositionKeys.Count > 0)
                        .Select(joint => new
                        {
                            joint = joint.JointName,
                            keys = joint.PositionKeys.Count,
                            minimum = new[]
                            {
                                joint.PositionKeys.Min(key => key.Position.X),
                                joint.PositionKeys.Min(key => key.Position.Y),
                                joint.PositionKeys.Min(key => key.Position.Z),
                            },
                            maximum = new[]
                            {
                                joint.PositionKeys.Max(key => key.Position.X),
                                joint.PositionKeys.Max(key => key.Position.Y),
                                joint.PositionKeys.Max(key => key.Position.Z),
                            },
                            first = new[]
                            {
                                joint.PositionKeys[0].Position.X,
                                joint.PositionKeys[0].Position.Y,
                                joint.PositionKeys[0].Position.Z,
                            },
                        })
                        .ToArray(),
                });
                return animation;
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("animation", "Animation download or decode failed.", new
                {
                    animationId,
                    type = exception.GetType().Name,
                    code = (exception as GridException)?.Code.ToString(),
                    status = (exception as GridException)?.HttpStatus,
                    requestError = (exception as GridException)?.RequestError?.ToString(),
                    message = exception.Message,
                });
                Debug.WriteLine($"Animation {animationId} could not be loaded: {exception}");
                return null;
            }
        }
    }
}
