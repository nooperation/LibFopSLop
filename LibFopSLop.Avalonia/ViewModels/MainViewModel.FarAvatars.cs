using System.Numerics;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// In a crowd only the nearest avatars are drawn with what they wear
    /// (<see cref="WorldAvatarOverlayBuilder.DefaultMaximumBuiltRemoteAvatars"/>); the others are stand-in figures. The shapes,
    /// materials, textures and bakes of those others wait until their avatar comes nearer.
    /// </summary>
    public sealed partial class MainViewModel
    {
        /// <summary>Avatars loaded beyond the drawn ones, so that one is ready when it becomes one of them.</summary>
        internal const int DressedAvatarMargin = 8;

        /// <summary>Places in the order an avatar may lose before it no longer counts as near.</summary>
        internal const int DressedAvatarSlack = 8;

        private readonly Dictionary<Guid, HashSet<Guid>> _farAvatarAssets = [];
        private readonly List<WorldSceneObject> _dressedAvatarRoots = [];
        private readonly List<(Guid Id, float DistanceSquared)> _dressedAvatarOrder = [];
        private long _farAvatarDeferredTotal;
        private long _farAvatarWakes;
        private int _dressedAvatarTick;

        internal object FarAvatarDiagnostics
        {
            get
            {
                lock (_farAvatarAssets)
                {
                    return new
                    {
                        dressed = RenderScene.DressedAvatars?.Count,
                        waitingAvatars = _farAvatarAssets.Count,
                        waitingObjects = _farAvatarAssets.Values.Sum(static objects => objects.Count),
                        deferredTotal = _farAvatarDeferredTotal,
                        wakes = _farAvatarWakes,
                    };
                }
            }
        }

        /// <summary>Which avatars are near enough to be dressed, or null for all: <paramref name="order"/> is sorted by distance.</summary>
        internal static HashSet<Guid>? SelectDressedAvatars(
            IReadOnlyList<(Guid Id, float DistanceSquared)> order,
            IReadOnlySet<Guid>? current,
            Guid selfId)
        {
            const int Wanted = WorldAvatarOverlayBuilder.DefaultMaximumBuiltRemoteAvatars + DressedAvatarMargin;
            if (order.Count <= Wanted)
            {
                return null;
            }

            var dressed = new HashSet<Guid> { selfId };
            for (var index = 0; index < order.Count && index < Wanted + DressedAvatarSlack; index++)
            {
                if (index < Wanted || current?.Contains(order[index].Id) == true)
                {
                    dressed.Add(order[index].Id);
                }
            }

            return dressed;
        }

        /// <summary>On the 100 ms timer, twice a second.</summary>
        private void RefreshDressedAvatars()
        {
            if (++_dressedAvatarTick % 5 != 0 || _session.Client is null)
            {
                return;
            }

            var current = RenderScene.DressedAvatars;
            if (current is null && RenderScene.AvatarCount <= WorldAvatarOverlayBuilder.DefaultMaximumBuiltRemoteAvatars + DressedAvatarMargin)
            {
                return;
            }

            var eye = RenderCamera.CapturePose().Eye;
            RenderScene.CaptureAvatarRoots(_dressedAvatarRoots);
            _dressedAvatarOrder.Clear();
            foreach (var avatar in _dressedAvatarRoots)
            {
                if (avatar.Id != _selfId)
                {
                    // As WorldAvatarLodSelector orders them; one that is not drawn takes no place.
                    var offset = RootPosition(avatar) - eye;
                    _dressedAvatarOrder.Add((avatar.Id, HiddenAvatars.Contains(avatar.Id) ? float.MaxValue : (offset.X * offset.X) + (offset.Y * offset.Y)));
                }
            }

            _dressedAvatarRoots.Clear();
            _dressedAvatarOrder.Sort(static (left, right) => left.DistanceSquared.CompareTo(right.DistanceSquared));
            var dressed = SelectDressedAvatars(_dressedAvatarOrder, current, _selfId);
            if (dressed is null ? current is null : current is not null && current.SetEquals(dressed))
            {
                return;
            }

            WakeNearAvatars(dressed);
        }

        private void WakeNearAvatars(HashSet<Guid>? dressed)
        {
            lock (_farAvatarAssets)
            {
                RenderScene.DressedAvatars = dressed;
                // Nearest first
                foreach (var (avatarId, _) in _dressedAvatarOrder)
                {
                    if ((dressed is null || dressed.Contains(avatarId)) && _farAvatarAssets.Remove(avatarId, out var objects))
                    {
                        _farAvatarWakes++;
                        foreach (var objectId in objects)
                        {
                            _worldWakeQueue.Enqueue(objectId);
                        }
                    }
                }

                // Avatars that left
                foreach (var gone in _farAvatarAssets.Keys.Where(id => RenderScene.TryGetObject(id, out _) == false).ToArray())
                {
                    _farAvatarAssets.Remove(gone);
                }
            }
        }

        /// <summary>Whether the object is, or is worn by, an avatar too far to be drawn dressed. Its assets then wait.</summary>
        private bool DeferAssetsForFarAvatar(WorldSceneObject worldObject)
        {
            if (RenderScene.DressedAvatars is not { } dressed)
            {
                return false;
            }

            var avatarId = worldObject.Shape == WorldPrimitiveShape.Avatar
                ? worldObject.Id
                : worldObject.ParentLocalId == 0 ? Guid.Empty : TryFindAvatarAncestorInScene(worldObject)?.Id ?? Guid.Empty;
            if (avatarId == Guid.Empty || dressed.Contains(avatarId))
            {
                return false;
            }

            lock (_farAvatarAssets)
            {
                if (RenderScene.DressedAvatars?.Contains(avatarId) != false)
                {
                    // Came nearer meanwhile
                    return false;
                }

                if (_farAvatarAssets.TryGetValue(avatarId, out var objects) == false)
                {
                    _farAvatarAssets[avatarId] = objects = [];
                }

                if (objects.Add(worldObject.Id))
                {
                    _farAvatarDeferredTotal++;
                }
            }

            return true;
        }

        private void ForgetFarAvatars()
        {
            lock (_farAvatarAssets)
            {
                RenderScene.DressedAvatars = null;
                _farAvatarAssets.Clear();
            }
        }
    }
}
