using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// "Play Locally" (LLPreviewAnim::play, llpreviewanim.cpp:114): gAgentAvatarp->startMotion runs an animation on
    /// the own avatar without an AgentAnimation request, so only this viewer sees it. The ids join the self avatar's
    /// signalled set in RequestAvatarAnimationsCore; one-shot motions ease out on their own and are dropped after.
    /// </summary>
    public sealed partial class MainViewModel
    {
        // Guarded by _avatarStateLock, like the rest of the avatar animation state.
        private readonly Dictionary<Guid, int> _localSelfAnimations = new();
        private int _localAnimationGeneration;

        /// <summary>True while a Play Locally animation is part of the own avatar's set.</summary>
        public bool IsLocalAnimationPlaying(Guid assetId)
        {
            lock (_avatarStateLock)
            {
                return _localSelfAnimations.ContainsKey(assetId);
            }
        }

        /// <summary>Raised on the UI thread when a local animation starts or ends.</summary>
        public event EventHandler<Guid>? LocalAnimationChanged;

        /// <summary>
        /// Starts an animation on the own avatar for this viewer only. Returns the motion's play time in seconds
        /// (duration plus ease-out), or null for a looping motion that runs until stopped.
        /// </summary>
        public async Task<float?> PlayLocalAnimationAsync(Guid assetId)
        {
            if (assetId == Guid.Empty || _session.Client is not { } client)
            {
                throw new InvalidOperationException("NotConnected");
            }

            var animation = await _worldAnimations.GetAsync(client, assetId, _sessionLifetime.Token).ConfigureAwait(true)
                ?? throw new InvalidOperationException("AnimationUnavailable");
            var generation = ++_localAnimationGeneration;
            RunAvatarStateOrDefer(() =>
            {
                // Replaying restarts the motion: drop it from the playback first so its start time resets.
                if (_localSelfAnimations.ContainsKey(assetId) == true)
                {
                    _localSelfAnimations.Remove(assetId);
                    RefreshSelfAnimationsLocked();
                }

                _localSelfAnimations[assetId] = generation;
                RefreshSelfAnimationsLocked();
            });
            LocalAnimationChanged?.Invoke(this, assetId);
            float? playTime = animation.Loop ? null : animation.Duration + animation.EaseOutDuration;
            DiagnosticsHub.Record("local-animation", "Local animation started.", new
            {
                assetId,
                animation.Duration,
                animation.Loop,
                animation.BasePriority,
            });
            if (playTime is { } seconds)
            {
                _ = EndLocalAnimationAfterAsync(assetId, generation, seconds);
            }

            return playTime;
        }

        /// <summary>Stops a Play Locally animation (gAgentAvatarp->stopMotion).</summary>
        public void StopLocalAnimation(Guid assetId)
        {
            var removed = false;
            RunAvatarStateOrDefer(() =>
            {
                if (_localSelfAnimations.Remove(assetId) == true)
                {
                    removed = true;
                    RefreshSelfAnimationsLocked();
                }
            });
            if (removed == true)
            {
                LocalAnimationChanged?.Invoke(this, assetId);
                DiagnosticsHub.Record("local-animation", "Local animation stopped.", new { assetId });
            }
        }

        private async Task EndLocalAnimationAfterAsync(Guid assetId, int generation, float seconds)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(0.1f, seconds) + 0.1), _sessionLifetime.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var ended = false;
                RunAvatarStateOrDefer(() =>
                {
                    if (_localSelfAnimations.TryGetValue(assetId, out var current) == true && current == generation)
                    {
                        _localSelfAnimations.Remove(assetId);
                        ended = true;
                        RefreshSelfAnimationsLocked();
                    }
                });
                if (ended == true)
                {
                    LocalAnimationChanged?.Invoke(this, assetId);
                    DiagnosticsHub.Record("local-animation", "Local animation finished.", new { assetId });
                }
            });
        }

        /// <summary>Re-resolves the own avatar's animation set; caller holds _avatarStateLock.</summary>
        private void RefreshSelfAnimationsLocked()
        {
            if (_selfId == Guid.Empty)
            {
                return;
            }

            RequestAvatarAnimationsCore(_selfId, _avatarAnimationSignals.GetValueOrDefault(_selfId) ?? []);
        }

        /// <summary>Adds the Play Locally ids to the self avatar's resolved set; caller holds _avatarStateLock.</summary>
        private void AppendLocalSelfAnimationsLocked(Guid avatarId, List<Guid> animationIds)
        {
            if (avatarId != _selfId || _localSelfAnimations.Count == 0)
            {
                return;
            }

            foreach (var id in _localSelfAnimations.Keys)
            {
                if (animationIds.Contains(id) == false)
                {
                    animationIds.Add(id);
                }
            }
        }
    }
}
