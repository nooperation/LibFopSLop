using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Without the 3D world, for the phone: chat, people and places work, and nothing is loaded, kept, animated or heard for
    /// a view that is not there. Not a setting, but what is on the screen now. The session still knows the objects around, so
    /// the scene is made from them when the view is opened, as after a teleport.
    /// </summary>
    public sealed partial class MainViewModel
    {
        /// <summary>The least the official viewer offers (RenderFarClip): the simulator then sends little of what nobody sees.</summary>
        private const float TextOnlyDrawDistance = 32;

        // One large picture leaves 25 MB
        private const long TextOnlyHeapGrowth = 10L * 1024 * 1024;

        // At once what the scene took. The runtime's array pools let go of what was not used for a minute, but only while
        // memory is collected, and it is free at the collection after that.
        private static readonly TimeSpan[] s_textOnlySettling = [TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(72), TimeSpan.FromSeconds(80)];

        private static readonly TimeSpan s_audioPace = TimeSpan.FromMilliseconds(50);
        private static readonly TimeSpan s_lodScanPace = TimeSpan.FromMilliseconds(100);
        private static readonly TimeSpan s_animationPace = TimeSpan.FromMilliseconds(33);
        private static readonly TimeSpan s_calmPace = TimeSpan.FromMilliseconds(250);
        private static readonly TimeSpan s_idlePace = TimeSpan.FromSeconds(2);

        private volatile bool _isTextOnly;

        public bool IsTextOnly
        {
            get => _isTextOnly;
            set
            {
                if (_isTextOnly == value)
                {
                    return;
                }

                _isTextOnly = value;
                OnPropertyChanged();
                SetTimerPace(value);
                _session.ObjectCacheKeepsIndexOnly = value;
                TextureImageService.KeepsDecodeBuffers = value == false;
                if (_session.Client is { } client)
                {
                    client.MaximumNeighborRegions = NeighborRegionLimit;
                }

                MemoryBudget.Shared.SmallHeapGrowthBytes = value ? TextOnlyHeapGrowth : 0;
                TickWorldRest();
                if (value)
                {
                    EndWorldSettling();
                    DropSceneForTextOnly();
                }
                else
                {
                    MakeSceneAfterTextOnly();
                }

                _ = UpdateSimulatorDrawDistanceAsync();
                DiagnosticsHub.Record("text-only", value ? "Text only." : "The 3D world is shown.", new { objects = RenderScene.ObjectCount });
            }
        }

        private float SimulatorDrawDistance => IsTextOnly ? TextOnlyDrawDistance : EffectiveWorldDrawDistance;

        /// <summary>
        /// Text only has no use for the regions around: their objects, land and connections are for a view. A teleport to the
        /// region next door then leaves the old one, as a far one does, in place of keeping all it holds. The people nearby are
        /// those of this region.
        /// </summary>
        private int NeighborRegionLimit => IsTextOnly ? 0 : _settings.NeighborRegionLimit;

        /// <summary>
        /// How often the timers wake the processor. For the view that is up to 90 times a second, which in text only did nothing
        /// but empty the battery: no avatar moves, no object is drawn, and sound is the message tones, voice and music.
        /// </summary>
        private void SetTimerPace(bool isCalm)
        {
            _audioTimer.Interval = isCalm ? s_calmPace : s_audioPace;
            _lodScanTimer.Interval = isCalm ? s_idlePace : s_lodScanPace;
            _avatarAnimationTimer.Interval = isCalm ? s_idlePace : s_animationPace;
            _session.SetDispatchPace(isCalm);
        }

        private void DropSceneForTextOnly()
        {
            lock (_avatarStateLock)
            {
                // A pose on its way was made for the old scene
                _avatarSessionEpoch++;
                // The avatars stay: they are few, and what they look like is not told twice
                WorldSceneObject[] avatars = [.. RenderScene.Capture().Objects.Where(static worldObject => worldObject.Shape == WorldPrimitiveShape.Avatar)];
                RenderScene.Clear();
                RenderScene.ReplaceObjects(avatars);
                foreach (var avatar in avatars)
                {
                    if (avatar.AvatarGeometry is { } geometry)
                    {
                        RenderScene.SetAvatarGeometry(avatar.Id, geometry);
                    }
                }

                ForgetAnimatedScene();
            }

            ForgetObjectSounds();
            _renderObjectLodScanObjects.Clear();
            _farObjectSleep.Clear();
            _cloudParticleTextureApplied = false;
            _worldGeometryAssets.DropWaiting();
            _renderMaterialCache.Clear();
            _renderMaterialCache.TrimExcess();
            _textureDemandPositions.Clear();
            _textureDemandPositions.TrimExcess();
            _selfWearables.ReleaseIfIdle(TimeSpan.Zero);
            FreeUnseenWorldMemory(TimeSpan.Zero);
            // What a view keeps at hand for its next picture, and which nothing else ever gives back
            _worldGeometryAssets.TrimCompletedTo(0);
            WorldSurfaceMaterialInterner.Reset();
            WorldTerrainNoiseField.Forget();
            WorldVolumeMeshBuilder.ForgetTemplates();
            WorldAvatarOverlayBuilder.DropAllScratch();
            WorldAvatarProxyBuilder.DropPooledLists();
            WorldMeshBuilder.DropPooledLists();
            WorldSnapshotIndex.Forget();
            CompactTextOnlyMemory();
        }

        /// <summary>
        /// What the last animation tick worked with: everything worn in sight with its meshes (120 MB in Ahern). Only the next
        /// tick would replace it. The caller holds <see cref="_avatarStateLock"/>.
        /// </summary>
        private void ForgetAnimatedScene()
        {
            _animationObjectBuffer.Clear();
            _animationAvatarIndices.Clear();
            _animationAvatars.Clear();
            _animationObjectsByLocalId.Clear();
            _animationWornObjectsByAvatar.Clear();
            _attachmentFrames.Clear();
            _avatarAttachmentFrames.Clear();
            _avatarForestGeneration = -1;
            _groupedForestCapture = -1;
        }

        /// <summary>
        /// After the view was closed, after signing in, which needs much for a moment too, and when the app leaves the screen:
        /// Android then closes the largest apps first. Does nothing with the 3D view open.
        /// </summary>
        public void CompactTextOnlyMemory()
        {
            if (IsTextOnly)
            {
                MemoryBudget.Shared.CompactAfter("text-only", s_textOnlySettling);
            }
        }

        private void MakeSceneAfterTextOnly()
        {
            MemoryBudget.Shared.CompactAfter("shown");
            if (IsConnected == false || _session.Client is not { } client)
            {
                return;
            }

            BeginWorldSettling();
            RefreshTerrainMaterial(client);
            lock (_avatarStateLock)
            {
                RestoreCachedTerrain();
                _worldSettlingKnownObjects = RestoreKnownRegions();
            }

            // The own avatar's clothes were not put together either
            _ = RecomposeSelfFromOutfitAsync();
        }
    }
}
