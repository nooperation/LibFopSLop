using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>What the outfit locks of RLV leave of the wear, take off and detach entries.</summary>
    public sealed partial class MainViewModel
    {
        private static readonly TimeSpan s_rlvOutfitLocksAge = TimeSpan.FromSeconds(3);

        private RlvOutfitLocks? _rlvOutfitLocks;
        private bool _rlvOutfitLocksLoading;
        private bool _rlvOutfitLocksStale;

        /// <summary>The locks changed; entries that depend on them should ask again.</summary>
        public event EventHandler? RlvOutfitLocksChanged;

        /// <summary>
        /// The locks as last read, or null when nothing is locked. Asking for ones that are a few seconds old reads them
        /// again for the next time; the client refuses a locked change in any case.
        /// </summary>
        public RlvOutfitLocks? RlvOutfitLocks
        {
            get
            {
                if (_rlv is not { Enabled: true })
                {
                    return null;
                }

                if (_rlvOutfitLocks is { } locks && DateTimeOffset.UtcNow - locks.ReadAt > s_rlvOutfitLocksAge)
                {
                    _ = RefreshRlvOutfitLocksAsync();
                }

                return _rlvOutfitLocks;
            }
        }

        /// <summary>Whether a worn attachment may be detached as far as the locks go.</summary>
        public bool RlvAllowsDetaching(Guid objectId)
        {
            return RlvOutfitLocks?.CanDetachObject(objectId) != false;
        }

        /// <summary>Whether something may be attached to this point; null when no lock is in force.</summary>
        public Func<AttachmentPoint, bool>? RlvAttachPermit => RlvOutfitLocks is { } locks ? locks.CanAttachTo : null;

        private async Task RefreshRlvOutfitLocksAsync()
        {
            if (_rlvOutfitLocksLoading)
            {
                _rlvOutfitLocksStale = true;
                return;
            }

            _rlvOutfitLocksLoading = true;
            try
            {
                do
                {
                    _rlvOutfitLocksStale = false;
                    var had = _rlvOutfitLocks is not null;
                    _rlvOutfitLocks = _rlv is { } rlv
                        ? await rlv.GetOutfitLocksAsync(_sessionLifetime.Token).ConfigureAwait(true)
                        : null;
                    if (had || _rlvOutfitLocks is not null)
                    {
                        RlvOutfitLocksChanged?.Invoke(this, EventArgs.Empty);
                    }
                }
                while (_rlvOutfitLocksStale);
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("rlv", "Reading the outfit locks failed.", new { type = exception.GetType().Name, exception.Message });
            }
            finally
            {
                _rlvOutfitLocksLoading = false;
            }
        }

        /// <summary>
        /// Leaves out what a lock holds on, so taking off everything takes off the rest (removeAllClothesFromAvatar and
        /// removeAllAttachmentsFromAvatar in the reference). Says so when something stays.
        /// </summary>
        private async Task<RlvOutfitLocks?> KeepLockedAsync(List<Guid> itemIds, List<Guid>? objectIds = null)
        {
            if (_rlv is not { } rlv || await rlv.GetOutfitLocksAsync(_sessionLifetime.Token).ConfigureAwait(true) is not { } locks)
            {
                return null;
            }

            var kept = itemIds.RemoveAll(id => locks.CanRemoveItem(id) == false)
                + (objectIds?.RemoveAll(id => locks.CanDetachObject(id) == false) ?? 0);
            if (kept > 0)
            {
                AddSystemMessage(
                    kept == 1 ? "One item stays on due to RLV restrictions." : $"{kept} items stay on due to RLV restrictions.",
                    Models.ChatMessageKind.Notice);
            }

            return locks;
        }
    }
}
