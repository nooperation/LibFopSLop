using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Avatars held in a pose on this screen only: nothing is sent, and nobody else sees it. For fitting what one wears and
    /// for pictures.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private readonly ConcurrentDictionary<Guid, AvatarPoseHold> _poseHolds = [];
        private AvatarPoseStore? _poseStore;

        public AvatarPoseHold? PoseHoldOf(Guid avatarId) => _poseHolds.GetValueOrDefault(avatarId);

        public IReadOnlyCollection<Guid> HeldAvatars => [.. _poseHolds.Keys];

        /// <summary>Raised on the UI thread when an avatar is held in another pose or let go, not when a joint turns.</summary>
        public event EventHandler? PoseHoldsChanged;

        /// <summary>The poses of the animation the user is making.</summary>
        public ObservableCollection<AnimationStep> AnimationSteps { get; } = [];

        /// <summary>Holds an avatar as it stands now, or with the arms held out.</summary>
        public AvatarPoseHold HoldAvatarPose(Guid avatarId, bool asItIs)
        {
            var skeleton = SecondLifeAvatarGeometryBuilder.Skeleton;
            var hold = new AvatarPoseHold(skeleton, asItIs ? GetAvatarAnimationSample(avatarId) : null);
            HoldAvatarPose(avatarId, hold);
            return hold;
        }

        public void HoldAvatarPose(Guid avatarId, AvatarPoseHold hold)
        {
            _poseHolds[avatarId] = hold;
            DiagnosticsHub.Record("avatar-pose", "Avatar held in a pose.", new { avatarId, hold.IsFrozen, turns = hold.Turns.Count });
            PoseHoldsChanged?.Invoke(this, EventArgs.Empty);
        }

        public void ReleaseAvatarPose(Guid avatarId)
        {
            if (_poseHolds.TryRemove(avatarId, out _))
            {
                DiagnosticsHub.Record("avatar-pose", "Avatar moves again.", new { avatarId });
                PoseHoldsChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public void ReleaseAvatarPoses()
        {
            _poseHolds.Clear();
            PoseHoldsChanged?.Invoke(this, EventArgs.Empty);
        }

        private string PoseStorePath => Path.Combine(ViewerPaths.AccountDirectory(_settings.PathAccountName), AvatarPoseStore.FileName);

        /// <summary>The user's poses, read the first time they are asked for.</summary>
        public async Task<AvatarPoseStore> LoadPosesAsync()
        {
            if (_poseStore is { } known)
            {
                return known;
            }

            var path = PoseStorePath;
            string? json = null;
            try
            {
                json = await Task.Run(() => File.Exists(path) ? File.ReadAllText(path) : null).ConfigureAwait(true);
                if (json is not null && AvatarPoseStore.Parse(json) is null)
                {
                    // Keep the file that could not be read; the next save would replace it
                    await Task.Run(() => File.Copy(path, path + ".bad", overwrite: true)).ConfigureAwait(true);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                ReportError(exception);
            }

            return _poseStore = (json is null ? null : AvatarPoseStore.Parse(json)) ?? new AvatarPoseStore();
        }

        public async Task SavePosesAsync()
        {
            if (_poseStore is not { } store)
            {
                return;
            }

            var path = PoseStorePath;
            var json = store.Serialize();
            await Task.Run(() =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var written = path + ".tmp";
                File.WriteAllText(written, json);
                File.Move(written, path, overwrite: true);
            }).ConfigureAwait(true);
        }
    }
}
