using System.Numerics;
using Avalonia;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// DV1: the Develop "avatar draw info" text over remote avatars (LLVOAvatar::idleUpdateDebugInfo,
    /// llvoavatar.cpp:11319-11397). Each line is its own cached hover-text quad, so per-line colours need no new
    /// bitmap path; the block sits above the official LLHUDText anchor (render position + scale.z * 0.6, pushed
    /// toward the camera by the radius) and fades from 20 m over 5 m. Nothing runs while the set is empty.
    /// </summary>
    public sealed partial class WorldViewport
    {
        public static readonly StyledProperty<WorldAvatarDrawInfoSet?> AvatarDrawInfoProperty =
            AvaloniaProperty.Register<WorldViewport, WorldAvatarDrawInfoSet?>(nameof(AvatarDrawInfo));

        private readonly Dictionary<Guid, int> _avatarDrawInfoRanks = [];
        private readonly List<(string Text, Vector4 Color)> _avatarDrawInfoLines = [];
        private int _avatarDrawInfoDrawnLines;

        public WorldAvatarDrawInfoSet? AvatarDrawInfo
        {
            get => GetValue(AvatarDrawInfoProperty);
            set => SetValue(AvatarDrawInfoProperty, value);
        }

        private bool HasAvatarDrawInfo => AvatarDrawInfo is { Avatars.Count: > 0 };

        /// <summary>Diagnostics: draw-info lines added last frame.</summary>
        internal int AvatarDrawInfoDrawnLines => Volatile.Read(ref _avatarDrawInfoDrawnLines);

        private void CollectAvatarDrawInfoItems(
            OpenGlApi api,
            List<WorldSceneObject> avatars,
            IReadOnlySet<Guid>? hiddenAvatars,
            Guid selfId,
            Vector3 cameraRender,
            Matrix4x4 viewProjection,
            int pixelWidth,
            int pixelHeight,
            float pixelScale,
            long now,
            List<NameTagDrawItem> items)
        {
            var drawn = 0;
            if (AvatarDrawInfo is not { Avatars.Count: > 0 } set)
            {
                Volatile.Write(ref _avatarDrawInfoDrawnLines, 0);
                return;
            }

            // Visibility rank as the impostor pass last ordered it; cards draw grey.
            var ranks = _avatarDrawInfoRanks;
            ranks.Clear();
            for (var index = 0; index < _impostorRanked.Count; index++)
            {
                ranks[_impostorRanked[index].Id] = index;
            }

            var lines = _avatarDrawInfoLines;
            foreach (var avatar in avatars)
            {
                if (avatar.Shape != WorldPrimitiveShape.Avatar
                    || avatar.Id == selfId
                    || (hiddenAvatars is not null && hiddenAvatars.Contains(avatar.Id))
                    || set.Avatars.TryGetValue(avatar.Id, out var info) == false)
                {
                    continue;
                }

                var rootPosition = _remoteSkin.State.TryGetRootMatrix(avatar.Id, out var rootMatrix)
                    ? rootMatrix.Translation
                    : avatar.Position;
                var anchor = SecondLifeCoordinates.ToRenderPosition(rootPosition + new Vector3(0, 0, avatar.Scale.Z * 0.6f));
                if (WorldAvatarNameTagLayout.TryPushTowardCamera(anchor, cameraRender, viewProjection, avatar.Scale.Length() * 0.5f, out var textPosition) == false)
                {
                    continue;
                }

                var distance = Vector3.Distance(textPosition, cameraRender);
                var alpha = WorldAvatarDrawInfoText.Alpha(distance);
                if (alpha <= 0.01f
                    || WorldAvatarNameTagLayout.TryProjectToScreen(textPosition, viewProjection, pixelWidth, pixelHeight, out var screen, out var windowDepth) == false)
                {
                    continue;
                }

                var impostor = _impostorActive.Contains(avatar.Id) || _impostorForced.Contains(avatar.Id);
                WorldAvatarDrawInfoText.Lines(
                    info,
                    ranks.TryGetValue(avatar.Id, out var rank) ? rank : -1,
                    impostor,
                    set.MaxComplexity,
                    set.MaxAttachmentArea,
                    lines);
                // The block hangs above the anchor (LLHUDText ALIGN_VERT_TOP); the last line sits on it.
                var bottom = screen.Y - 2f;
                for (var index = lines.Count - 1; index >= 0; index--)
                {
                    var (text, color) = lines[index];
                    var colorKey = (PackColorByte(color.X) << 24)
                        | (PackColorByte(color.Y) << 16)
                        | (PackColorByte(color.Z) << 8)
                        | PackColorByte(color.W);
                    if (GetOrCreateHoverTextTexture(api, text, color, colorKey, pixelScale, now) is not { } texture)
                    {
                        continue;
                    }

                    var height = (float)Math.Max(1, texture.Height);
                    var width = height * texture.Width / Math.Max(1, texture.Height);
                    bottom -= height;
                    items.Add(new NameTagDrawItem(
                        avatar.Id,
                        texture.Handle,
                        screen.X - width * 0.5f,
                        bottom,
                        width,
                        height,
                        alpha,
                        distance,
                        windowDepth,
                        true));
                    drawn++;
                }
            }

            Volatile.Write(ref _avatarDrawInfoDrawnLines, drawn);
        }
    }
}
