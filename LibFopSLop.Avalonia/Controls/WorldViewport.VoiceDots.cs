using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// The voice dot (LLVoiceVisualizer, VoiceVisualizerEnabled): a camera-facing dot over each avatar in the spatial
    /// voice channel, with expanding waves while it speaks. It rides the name-tag quad pass as extra draw items (no extra
    /// program or pass): the world-size billboards are converted to pixels at the anchor's depth, depth tested like the
    /// official LLGLDepthTest(GL_TRUE, GL_FALSE).
    /// </summary>
    public sealed partial class WorldViewport
    {
        private const int VoiceRingTints = 10;
        private readonly Dictionary<Guid, WorldVoiceIndicator> _voiceDotFrame = [];
        private readonly Dictionary<Guid, WorldVoiceVisualizerState> _voiceDotStates = [];
        private readonly List<Guid> _voiceDotStale = [];
        private readonly uint[] _voiceRingTextures = new uint[VoiceRingTints];
        private uint _voiceDotTexture;
        private bool _voiceDotTexturesFailed;
        private long _voiceDotFrameCounter;

        /// <summary>The avatars in voice (set once by the view model; its contents change).</summary>
        public WorldVoiceIndicators? VoiceIndicators { get; set; }

        /// <summary>VoiceVisualizerEnabled.</summary>
        public bool ShowVoiceDots { get; set; } = true;

        /// <summary>Diagnostics: dots drawn last frame.</summary>
        internal int VoiceDotsDrawn { get; private set; }

        /// <summary>Diagnostics: waves drawn last frame.</summary>
        internal int VoiceWavesDrawn { get; private set; }

        private bool HasVoiceDots => ShowVoiceDots && VoiceIndicators is { Count: > 0 };

        private void CollectVoiceDotItems(
            OpenGlApi api,
            List<WorldSceneObject> avatars,
            IReadOnlySet<Guid>? hiddenAvatars,
            Guid selfId,
            WorldCameraPose pose,
            Vector3 cameraRender,
            Matrix4x4 viewProjection,
            int pixelWidth,
            int pixelHeight,
            long now,
            List<NameTagDrawItem> items)
        {
            VoiceDotsDrawn = 0;
            VoiceWavesDrawn = 0;
            if (VoiceIndicators is not { } indicators || EnsureVoiceDotTextures(api) == false)
            {
                return;
            }

            indicators.CopyTo(_voiceDotFrame);
            var frame = ++_voiceDotFrameCounter;
            var seconds = now / (double)Stopwatch.Frequency;
            var cameraUp = WorldScriptErrorIcon.CameraUpAxis(pose.Eye, pose.Focus, pose.Up);
            var animating = false;
            foreach (var avatar in avatars)
            {
                if (avatar.Shape != WorldPrimitiveShape.Avatar
                    || _voiceDotFrame.TryGetValue(avatar.Id, out var indicator) == false
                    // idleUpdateVoiceVisualizer: no dot over yourself in mouselook (llvoavatar.cpp:3083-3090).
                    || (avatar.Id == selfId && _mouselookMode)
                    || (hiddenAvatars is not null && hiddenAvatars.Contains(avatar.Id)))
                {
                    continue;
                }

                if (_voiceDotStates.TryGetValue(avatar.Id, out var state) == false)
                {
                    state = new WorldVoiceVisualizerState();
                    _voiceDotStates[avatar.Id] = state;
                }

                state.LastFrame = frame;
                state.Step(seconds, indicator.Speaking, indicator.Amplitude);
                animating |= state.Animating;
                var rootPosition = avatar.Position;
                if (_remoteSkin.State.TryGetRootMatrix(avatar.Id, out var rootMatrix)
                    || _selfSkin.State.TryGetRootMatrix(avatar.Id, out rootMatrix))
                {
                    rootPosition = rootMatrix.Translation;
                }

                var headHeight = _nameTagHeadHeights.TryGetValue(avatar.Id, out var measured) && measured > 0.1f
                    ? WorldAvatarNameTagLayout.WithHeadClearance(measured)
                    : _nameTagJointAnchors.TryGetValue(avatar.Id, out var jointAnchor)
                        ? jointAnchor
                        : WorldAvatarNameTagLayout.EstimateHeadHeight(avatar);
                var anchorSl = rootPosition + new Vector3(0, 0, headHeight + WorldVoiceVisualizerState.HeightAboveHead);
                var anchor = SecondLifeCoordinates.ToRenderPosition(anchorSl);
                if (WorldAvatarNameTagLayout.TryProjectToScreen(anchor, viewProjection, pixelWidth, pixelHeight, out var screen, out var windowDepth) == false
                    || WorldAvatarNameTagLayout.TryProjectToScreen(
                        SecondLifeCoordinates.ToRenderPosition(anchorSl + (cameraUp * 0.1f)),
                        viewProjection,
                        pixelWidth,
                        pixelHeight,
                        out var upScreen,
                        out _) == false)
                {
                    continue;
                }

                // Pixels per metre at the anchor: the billboards are camera aligned, so one scale serves both axes.
                var pixelsPerMetre = Vector2.Distance(screen, upScreen) / 0.1f;
                var distance = Vector3.Distance(anchor, cameraRender);
                var dotHalf = WorldVoiceVisualizerState.DotSize * pixelsPerMetre;
                if (dotHalf < 0.25f
                    || screen.X + dotHalf < 0 || screen.X - dotHalf > pixelWidth
                    || screen.Y + dotHalf < 0 || screen.Y - dotHalf > pixelHeight)
                {
                    continue;
                }

                items.Add(new NameTagDrawItem(
                    avatar.Id, _voiceDotTexture, screen.X - dotHalf, screen.Y - dotHalf, dotHalf * 2f, dotHalf * 2f,
                    WorldVoiceVisualizerState.DotOpacity, distance, windowDepth, true));
                VoiceDotsDrawn++;
                var ring = _voiceRingTextures[Math.Clamp(state.ColorBucket, 0, VoiceRingTints - 1)];
                for (var wave = 1; wave < WorldVoiceVisualizerState.WaveCount; wave++)
                {
                    if (state.TryGetWave(wave, out var half, out var opacity) == false)
                    {
                        continue;
                    }

                    var halfWidth = half.X * pixelsPerMetre;
                    var halfHeight = half.Y * pixelsPerMetre;
                    items.Add(new NameTagDrawItem(
                        avatar.Id, ring, screen.X - halfWidth, screen.Y - halfHeight, halfWidth * 2f, halfHeight * 2f,
                        opacity, distance, windowDepth, true));
                    VoiceWavesDrawn++;
                }
            }

            if ((frame & 63) == 0)
            {
                _voiceDotStale.Clear();
                foreach (var (id, state) in _voiceDotStates)
                {
                    if (frame - state.LastFrame > 120)
                    {
                        _voiceDotStale.Add(id);
                    }
                }

                foreach (var id in _voiceDotStale)
                {
                    _voiceDotStates.Remove(id);
                }
            }

            if (animating)
            {
                RequestNextFrameRendering();
            }
        }

        private bool EnsureVoiceDotTextures(OpenGlApi api)
        {
            if (_voiceDotTexture != 0)
            {
                return true;
            }

            if (_voiceDotTexturesFailed
                || WorldVoiceVisualizerState.DotAsset is not { } dot
                || WorldVoiceVisualizerState.RingsAsset is not { } rings)
            {
                _voiceDotTexturesFailed = true;
                return false;
            }

            _voiceDotTexture = UploadTintedTexture(api, dot, Vector3.One);
            for (var bucket = 0; bucket < VoiceRingTints; bucket++)
            {
                _voiceRingTextures[bucket] = UploadTintedTexture(api, rings, WorldVoiceVisualizerState.BucketColor(bucket));
            }

            return true;
        }

        /// <summary>Uploads <paramref name="asset"/> premultiplied (the tag pass blends One, OneMinusSourceAlpha) and tinted, like gGL.color4f on the official quad.</summary>
        private static uint UploadTintedTexture(OpenGlApi api, WorldTextureAsset asset, Vector3 tint)
        {
            var rgba = new byte[asset.Width * asset.Height * 4];
            var source = asset.Rgba;
            for (var offset = 0; offset + 3 < rgba.Length && offset + 3 < source.Length; offset += 4)
            {
                var alpha = source[offset + 3] / 255f;
                rgba[offset] = (byte)Math.Clamp((int)MathF.Round(source[offset] * tint.X * alpha), 0, 255);
                rgba[offset + 1] = (byte)Math.Clamp((int)MathF.Round(source[offset + 1] * tint.Y * alpha), 0, 255);
                rgba[offset + 2] = (byte)Math.Clamp((int)MathF.Round(source[offset + 2] * tint.Z * alpha), 0, 255);
                rgba[offset + 3] = source[offset + 3];
            }

            api.ActiveTexture(OpenGlApi.Texture0);
            api.GenTextures(1, out var handle);
            api.BindTexture(OpenGlApi.Texture2D, handle);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
            var pinned = GCHandle.Alloc(rgba, GCHandleType.Pinned);
            try
            {
                api.TexImage2D(OpenGlApi.Texture2D, 0, OpenGlApi.Rgba, asset.Width, asset.Height, 0, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, pinned.AddrOfPinnedObject());
            }
            finally
            {
                pinned.Free();
            }

            return handle;
        }

        private void DeleteVoiceDotResources(OpenGlApi api)
        {
            if (_voiceDotTexture != 0)
            {
                api.DeleteTextures(1, ref _voiceDotTexture);
            }

            for (var bucket = 0; bucket < VoiceRingTints; bucket++)
            {
                if (_voiceRingTextures[bucket] != 0)
                {
                    api.DeleteTextures(1, ref _voiceRingTextures[bucket]);
                }
            }

            ResetVoiceDotHandles();
        }

        private void ResetVoiceDotHandles()
        {
            _voiceDotTexture = 0;
            Array.Clear(_voiceRingTextures);
            _voiceDotTexturesFailed = false;
            _voiceDotStates.Clear();
        }
    }
}
