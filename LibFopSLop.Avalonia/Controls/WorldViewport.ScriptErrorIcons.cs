using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Script error icons (official <c>LLHUDIcon</c>, <c>newview/llhudicon.cpp</c>): the official <c>script_error.j2c</c> floated over
    /// an object whose debug-channel message reached the Script Debug window. The icons ride the name-tag/hover-text quad
    /// pass (one extra draw item each, no extra pass or program), and a left click on one asks for that object's Script
    /// Debug tab (<c>lltoolpie.cpp:418-422</c>).
    /// </summary>
    public sealed partial class WorldViewport
    {
        /// <summary>Objects currently showing the icon; supplied by the view model, which restarts an entry per new error.</summary>
        public static readonly StyledProperty<IReadOnlyList<WorldScriptErrorIconEntry>?> ScriptErrorIconsProperty =
            AvaloniaProperty.Register<WorldViewport, IReadOnlyList<WorldScriptErrorIconEntry>?>(nameof(ScriptErrorIcons));

        public IReadOnlyList<WorldScriptErrorIconEntry>? ScriptErrorIcons
        {
            get => GetValue(ScriptErrorIconsProperty);
            set => SetValue(ScriptErrorIconsProperty, value);
        }

        /// <summary>A left click landed on a script error icon; the id is the object it floats over.</summary>
        public event EventHandler<Guid>? ScriptErrorIconClicked;

        private uint _scriptErrorIconTexture;
        private bool _scriptErrorIconTextureFailed;

        // Last drawn icon rectangles in device pixels (left, top, width, height) for the click test, and the
        // device pixels per DIP they were laid out with.
        private readonly List<(Guid ObjectId, Vector4 Rect)> _scriptErrorIconRects = [];
        private float _scriptErrorIconPixelScale = 1f;

        /// <summary>Diagnostics: the icons drawn last frame as DIP rectangles (x, y, width, height) for click tests.</summary>
        public object ScriptErrorIconDiagnostics => _scriptErrorIconRects
            .Select(entry => new
            {
                entry.ObjectId,
                rect = new[]
                {
                    Math.Round(entry.Rect.X / _scriptErrorIconPixelScale, 1),
                    Math.Round(entry.Rect.Y / _scriptErrorIconPixelScale, 1),
                    Math.Round(entry.Rect.Z / _scriptErrorIconPixelScale, 1),
                    Math.Round(entry.Rect.W / _scriptErrorIconPixelScale, 1),
                },
            })
            .ToArray();

        /// <summary>True when any icon may still be visible, so the tag pass must run even with tags and hover text off.</summary>
        private bool HasLiveScriptErrorIcons(long now)
        {
            if (ScriptErrorIcons is not { Count: > 0 } icons)
            {
                return false;
            }

            foreach (var icon in icons)
            {
                if (Stopwatch.GetElapsedTime(icon.RestartedTimestamp, now).TotalSeconds <= WorldScriptErrorIcon.VisibleSeconds)
                {
                    return true;
                }
            }

            return false;
        }

        private void CollectScriptErrorIcons(
            OpenGlApi api,
            WorldScene scene,
            WorldCameraPose pose,
            Vector3 cameraRender,
            Matrix4x4 viewProjection,
            int pixelWidth,
            int pixelHeight,
            float pixelScale,
            long now,
            List<NameTagDrawItem> items)
        {
            _scriptErrorIconRects.Clear();
            _scriptErrorIconPixelScale = pixelScale;
            if (ScriptErrorIcons is not { Count: > 0 } icons || EnsureScriptErrorIconTexture(api) is not { } texture)
            {
                return;
            }

            var cameraUp = WorldScriptErrorIcon.CameraUpAxis(pose.Eye, pose.Focus, pose.Up);
            foreach (var icon in icons)
            {
                var sinceRestart = (float)Stopwatch.GetElapsedTime(icon.RestartedTimestamp, now).TotalSeconds;
                if (sinceRestart > WorldScriptErrorIcon.VisibleSeconds
                    || scene.TryGetObject(icon.ObjectId, out var worldObject) == false
                    || worldObject is null)
                {
                    continue;
                }

                // getRenderPosition/getRenderRotation: the presented (dead-reckoned, bone-following) transform when known.
                var position = worldObject.Position;
                var rotation = worldObject.Rotation;
                if (worldObject.Shape == WorldPrimitiveShape.Avatar
                    && (_selfSkin.State.TryGetRootMatrix(icon.ObjectId, out var root)
                        || _remoteSkin.State.TryGetRootMatrix(icon.ObjectId, out root)))
                {
                    position = root.Translation;
                }
                else if (scene.TryGetAvatarAttachmentTransform(icon.ObjectId, out var attachment)
                    || scene.TryGetRigidRenderTransform(icon.ObjectId, out attachment))
                {
                    position = attachment.Translation;
                    if (Matrix4x4.Decompose(attachment, out _, out var decomposedRotation, out _))
                    {
                        rotation = decomposedRotation;
                    }
                }

                // The drawable radius is half the bounding box diagonal.
                var anchorSl = WorldScriptErrorIcon.Anchor(
                    position,
                    rotation,
                    worldObject.Scale,
                    worldObject.Scale.Length() * 0.5f,
                    cameraUp,
                    pose.Eye);
                var anchor = SecondLifeCoordinates.ToRenderPosition(anchorSl);
                var distance = Vector3.Distance(anchor, cameraRender);
                var alpha = WorldScriptErrorIcon.Alpha(distance, sinceRestart);
                if (alpha <= 0.01f
                    || WorldAvatarNameTagLayout.TryProjectToScreen(
                        anchor,
                        viewProjection,
                        pixelWidth,
                        pixelHeight,
                        out var screen,
                        out var windowDepth) == false)
                {
                    continue;
                }

                var sinceCreated = (float)Stopwatch.GetElapsedTime(icon.CreatedTimestamp, now).TotalSeconds;
                var height = pixelHeight * WorldScriptErrorIcon.WindowHeightFraction * WorldScriptErrorIcon.ScaleFactor(sinceCreated);
                if (height < 0.5f)
                {
                    continue;
                }

                var width = height * texture.Width / Math.Max(1, texture.Height);
                // The anchor is the quad's bottom centre (lower_left = position - x/2, upper = + y).
                var rect = new Vector4(screen.X - (width * 0.5f), screen.Y - height, width, height);
                if (rect.X + rect.Z < 0 || rect.X > pixelWidth || rect.Y + rect.W < 0 || rect.Y > pixelHeight)
                {
                    continue;
                }

                items.Add(new NameTagDrawItem(icon.ObjectId, texture.Handle, rect.X, rect.Y, rect.Z, rect.W, alpha, distance, windowDepth, true));
                _scriptErrorIconRects.Add((icon.ObjectId, rect));
            }
        }

        /// <summary>The object of the nearest-drawn icon under a DIP point, if any.</summary>
        private bool TryHitScriptErrorIcon(Point position, out Guid objectId)
        {
            var x = (float)position.X * _scriptErrorIconPixelScale;
            var y = (float)position.Y * _scriptErrorIconPixelScale;
            // Drawn back to front in collection order is not guaranteed, so take the last match (latest drawn wins ties).
            for (var index = _scriptErrorIconRects.Count - 1; index >= 0; index--)
            {
                var (id, rect) = _scriptErrorIconRects[index];
                if (x >= rect.X && x <= rect.X + rect.Z && y >= rect.Y && y <= rect.Y + rect.W)
                {
                    objectId = id;
                    return true;
                }
            }

            objectId = Guid.Empty;
            return false;
        }

        private bool TryHandleScriptErrorIconClick(Point position)
        {
            if (_mouselookMode || TryHitScriptErrorIcon(position, out var objectId) == false)
            {
                return false;
            }

            ScriptErrorIconClicked?.Invoke(this, objectId);
            return true;
        }

        private NameTagTexture? _scriptErrorIconTextureInfo;

        private NameTagTexture? EnsureScriptErrorIconTexture(OpenGlApi api)
        {
            if (_scriptErrorIconTextureInfo is { } existing)
            {
                return existing;
            }

            if (_scriptErrorIconTextureFailed || WorldScriptErrorIcon.Asset is not { } asset)
            {
                _scriptErrorIconTextureFailed = true;
                return null;
            }

            // The tag pass blends premultiplied (One, OneMinusSourceAlpha).
            var rgba = new byte[asset.Width * asset.Height * 4];
            var source = asset.Rgba;
            for (var offset = 0; offset + 3 < rgba.Length && offset + 3 < source.Length; offset += 4)
            {
                var alpha = source[offset + 3];
                rgba[offset] = (byte)((source[offset] * alpha + 127) / 255);
                rgba[offset + 1] = (byte)((source[offset + 1] * alpha + 127) / 255);
                rgba[offset + 2] = (byte)((source[offset + 2] * alpha + 127) / 255);
                rgba[offset + 3] = alpha;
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
                api.TexImage2D(
                    OpenGlApi.Texture2D,
                    0,
                    OpenGlApi.Rgba,
                    asset.Width,
                    asset.Height,
                    0,
                    OpenGlApi.Rgba,
                    OpenGlApi.UnsignedByte,
                    pinned.AddrOfPinnedObject());
            }
            finally
            {
                pinned.Free();
            }

            _scriptErrorIconTexture = handle;
            _scriptErrorIconTextureInfo = new NameTagTexture { Handle = handle, Width = asset.Width, Height = asset.Height };
            return _scriptErrorIconTextureInfo;
        }

        private void DeleteScriptErrorIconResources(OpenGlApi api)
        {
            if (_scriptErrorIconTexture != 0)
            {
                api.DeleteTextures(1, ref _scriptErrorIconTexture);
            }

            ResetScriptErrorIconHandles();
        }

        private void ResetScriptErrorIconHandles()
        {
            _scriptErrorIconTexture = 0;
            _scriptErrorIconTextureInfo = null;
            _scriptErrorIconTextureFailed = false;
            _scriptErrorIconRects.Clear();
        }
    }
}
