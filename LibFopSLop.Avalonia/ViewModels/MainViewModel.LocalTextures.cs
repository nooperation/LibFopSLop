using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>What one local texture id swap changed (LLLocalBitmap::replaceIDs over the user's prims).</summary>
    public sealed record LocalTextureSwap(Guid OldId, Guid NewId, int Objects, int Faces, int Failed);

    /// <summary>
    /// Local textures (LT1): adds files to <see cref="LocalTextureRegistry"/>, runs its 3 s heartbeat while any are
    /// tracked, and when a unit's id changes (file edited) or the unit is removed, swaps the id on every owned modifiable
    /// prim face that used it with one ObjectImage per object, as updateUserPrims does (removal uses IMG_DEFAULT).
    /// </summary>
    public sealed partial class MainViewModel
    {
        private DispatcherTimer? _localTextureTimer;
        private bool _localTexturesHooked;

        /// <summary>Raised on the UI thread after each id swap, for the windows and diagnostics.</summary>
        public event EventHandler<LocalTextureSwap>? LocalTextureSwapped;

        public LocalTextureSwap? LastLocalTextureSwap { get; private set; }

        public async Task<(LocalTextureUnit? Unit, string? Error)> AddLocalTextureAsync(string path)
        {
            HookLocalTextures();
            var result = await LocalTextureRegistry.Shared.AddAsync(path).ConfigureAwait(true);
            DiagnosticsHub.Record("local-texture", result.Unit is null ? "Local texture was not added." : "Local texture added.", new
            {
                path,
                error = result.Error,
                worldId = result.Unit?.WorldId,
                width = result.Unit?.Width,
                height = result.Unit?.Height,
            });
            UpdateLocalTextureTimer();
            return result;
        }

        public bool RemoveLocalTexture(Guid trackingId)
        {
            HookLocalTextures();
            var removed = LocalTextureRegistry.Shared.Remove(trackingId);
            UpdateLocalTextureTimer();
            return removed;
        }

        /// <summary>Runs one heartbeat now (diagnostics); the timer does the same every 3 s.</summary>
        public Task<int> CheckLocalTexturesAsync() => LocalTextureRegistry.Shared.Heartbeat();

        private void HookLocalTextures()
        {
            if (_localTexturesHooked)
            {
                return;
            }

            _localTexturesHooked = true;
            LocalTextureRegistry.Shared.WorldIdReplaced += (unit, oldId, newId) =>
                Dispatcher.UIThread.Post(() => _ = SwapLocalTextureAsync(oldId, newId == Guid.Empty ? LocalTextureRegistry.DefaultTexture : newId));
        }

        private void UpdateLocalTextureTimer()
        {
            if (LocalTextureRegistry.Shared.Count == 0)
            {
                _localTextureTimer?.Stop();
                return;
            }

            if (_localTextureTimer is null)
            {
                _localTextureTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = LocalTextureRegistry.HeartbeatInterval };
                _localTextureTimer.Tick += (_, _) => _ = LocalTextureRegistry.Shared.Heartbeat();
            }

            _localTextureTimer.Start();
        }

        private async Task SwapLocalTextureAsync(Guid oldId, Guid newId)
        {
            var objects = 0;
            var faces = 0;
            var failed = 0;
            if (_session.Client is { } client)
            {
                // The texture entry stores ids as raw 16-byte UUIDs, so a byte search finds users without decoding.
                Span<byte> needle = stackalloc byte[16];
                oldId.TryWriteBytes(needle, bigEndian: true, out _);
                var targets = new List<Guid>();
                foreach (var item in client.Objects.GetObserved())
                {
                    if (item.TextureEntry is { } entry
                        && item.Flags.HasFlag(ObjectFlags.OwnedByYou)
                        && item.Flags.HasFlag(ObjectFlags.CanModify)
                        && entry.AsSpan().IndexOf(needle) >= 0)
                    {
                        targets.Add(item.Id);
                    }
                }

                var token = _sessionLifetime.Token;
                foreach (var target in targets)
                {
                    try
                    {
                        var changed = await client.Objects.ReplaceSurfaceTextureAsync(target, oldId, newId, token).ConfigureAwait(true);
                        if (changed > 0)
                        {
                            objects++;
                            faces += changed;
                        }
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        failed++;
                        DiagnosticsHub.Record("local-texture", "Local texture swap failed on an object.", new { target, exception.Message });
                    }
                }
            }

            var swap = new LocalTextureSwap(oldId, newId, objects, faces, failed);
            LastLocalTextureSwap = swap;
            DiagnosticsHub.Record("local-texture", "Local texture id swapped on prims.", swap);
            LocalTextureSwapped?.Invoke(this, swap);
        }
    }
}
