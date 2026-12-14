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
        private readonly Dictionary<Guid, Task<SecondLifeAnimation?>> _cache = [];
        private readonly Queue<Guid> _order = new();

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
                    foreach (var task in _cache.Values)
                    {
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
                _order.Clear();
                return count;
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
                if (_cache.TryGetValue(animationId, out var existing) == false)
                {
                    existing = DownloadAndDecodeAsync(client, animationId);
                    _cache[animationId] = existing;
                    _order.Enqueue(animationId);
                    while (_order.Count > MaximumCacheEntries)
                    {
                        if (_cache.Remove(_order.Dequeue(), out var removed) == true)
                        {
                            _ = removed.ContinueWith(
                                completed => _ = completed.Exception,
                                CancellationToken.None,
                                TaskContinuationOptions.OnlyOnFaulted,
                                TaskScheduler.Default);
                        }
                    }
                }

                // A failed download or decode must not stick as a permanently-null entry: the avatar
                // would keep that animation missing for the whole session (a bento tail or face part
                // frozen in its bind pose) even though the next animation-state update would have
                // retried it. Evict failed tasks so the next request fetches again.
                if (existing.IsCompleted == false)
                {
                    _ = existing.ContinueWith(
                        completed =>
                        {
                            if (completed.Status == TaskStatus.RanToCompletion && completed.Result is not null)
                            {
                                return;
                            }

                            lock (_gate)
                            {
                                if (_cache.TryGetValue(animationId, out var current) == true
                                    && ReferenceEquals(current, completed) == true)
                                {
                                    _cache.Remove(animationId);
                                }
                            }
                        },
                        CancellationToken.None,
                        TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }

                task = existing;
            }

            return task.WaitAsync(cancellationToken);
        }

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
