using System.Numerics;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// One resolved name-tag text: the display name (or the legacy name until a display name is
    /// known), the account name shown on the smaller second line, the official status line
    /// (Away / Do Not Disturb), and the resident's active group title, all shown above the name.
    /// </summary>
    public sealed record WorldAvatarNameTag(string PrimaryLine, string SecondaryLine, string StatusLine = "", string TitleLine = "", uint? NameRgb = null)
    {
        /// <summary>NameTagFriend, which is EmphasisColor (0.3 0.82 1, colors.xml).</summary>
        public const uint FriendRgb = 0x4DD1FF;

        public bool IsEmpty => PrimaryLine.Length == 0;

        /// <summary>The tag with the whole metres to its resident in the status line.</summary>
        public WorldAvatarNameTag WithDistance(float metres)
        {
            var text = $"{MathF.Round(metres):0} m";
            return this with { StatusLine = StatusLine.Length == 0 ? text : $"{StatusLine}, {text}" };
        }

        /// <summary>
        /// Chooses the tag lines from whatever name data has arrived. Display names stream in
        /// after the legacy name, so the tag starts as a single legacy line and gains the second
        /// line when the display name resolves. An empty legacy name with a known username still
        /// produces a tag; no name information at all produces no tag. Away and busy follow the
        /// signaled ANIM_AGENT_AWAY / ANIM_AGENT_DO_NOT_DISTURB animations as LLVOAvatar::idleUpdateNameTagText
        /// does, not the AgentUpdate control flags; the title is the avatar's Title name-value pair.
        /// </summary>
        public static WorldAvatarNameTag? Create(
            string? displayName,
            string? username,
            string? legacyName,
            bool away = false,
            bool busy = false,
            string? title = null,
            bool loading = false,
            PersonLabel? label = null,
            bool showUsername = true,
            bool isFriend = false,
            uint? rgb = null,
            bool typing = false)
        {
            var display = Clean(displayName);
            var legacy = Clean(legacyName);
            var accountName = Clean(username);
            if (accountName.Length == 0 && display.Length > 0)
            {
                accountName = ViewerNameFormatter.UsernameFromLegacy(legacy);
            }

            // The grid's default display name repeats the legacy or account name; the official viewer
            // suppresses the username line in that case, and so do we.
            var displayIsDefault = display.Length == 0
                || SameName(display, legacy)
                || SameName(display, accountName);
            var primary = displayIsDefault
                ? display.Length > 0 ? display : legacy.Length > 0 ? legacy : accountName
                : display;
            if (primary.Length == 0)
            {
                return null;
            }

            var secondary = displayIsDefault || showUsername == false ? string.Empty : accountName;
            if (label is { Name.Length: > 0 })
            {
                // The user's own name for them comes first; the account name under it says who it is
                primary = label.Name;
                secondary = accountName.Length > 0 ? accountName : legacy;
            }

            if (secondary.Length > 0 && SameName(secondary, primary))
            {
                secondary = string.Empty;
            }

            // The official status line joins every active state in this order (llvoavatar.cpp:
            // 3721-3753). Loading is getHasMissingParts, i.e. the avatar still shows the cloud.
            var statusParts = new List<string>(3);
            if (away)
            {
                statusParts.Add("Away");
            }

            if (busy)
            {
                statusParts.Add("Do Not Disturb");
            }

            if (loading)
            {
                statusParts.Add("Loading");
            }

            // Not in the official tag, which leaves it to the chat bubble
            if (typing)
            {
                statusParts.Add("Typing");
            }

            var status = string.Join(", ", statusParts);
            return new WorldAvatarNameTag(primary, secondary, status, CleanTitle(title), label?.Rgb ?? rgb ?? (isFriend ? FriendRgb : null));
        }

        private static string CleanTitle(string? value)
        {
            var text = value?.Trim() ?? string.Empty;
            if (text.Length == 0)
            {
                return string.Empty;
            }

            var characters = text.ToCharArray();
            for (var index = 0; index < characters.Length; index++)
            {
                if (char.IsControl(characters[index]))
                {
                    characters[index] = '?';
                }
            }

            return new string(characters);
        }

        private static string Clean(string? value)
        {
            var text = value?.Trim() ?? string.Empty;
            return text is "" or "??" or "Resolving name…" or "Resolving name..." ? string.Empty : text;
        }

        /// <summary>Compares names ignoring case and the punctuation that differs between display and account names.</summary>
        internal static bool SameName(string left, string right)
        {
            var leftIndex = 0;
            var rightIndex = 0;
            while (true)
            {
                leftIndex = NextNameCharacter(left, leftIndex);
                rightIndex = NextNameCharacter(right, rightIndex);
                if (leftIndex >= left.Length || rightIndex >= right.Length)
                {
                    return leftIndex >= left.Length && rightIndex >= right.Length;
                }

                if (char.ToLowerInvariant(left[leftIndex]) != char.ToLowerInvariant(right[rightIndex]))
                {
                    return false;
                }

                leftIndex++;
                rightIndex++;
            }
        }

        private static int NextNameCharacter(string text, int index)
        {
            while (index < text.Length && (char.IsLetterOrDigit(text[index]) == false))
            {
                index++;
            }

            return index;
        }
    }

    /// <summary>One resident's raw name, presence and title fields, as gathered from the roster cache.</summary>
    public readonly record struct WorldAvatarNameTagEntry(
        Guid AvatarId,
        string? DisplayName,
        string? Username,
        string? LegacyName,
        bool Away = false,
        bool Busy = false,
        string? Title = null,
        bool Loading = false,
        PersonLabel? Label = null,
        bool ShowUsername = true,
        bool IsFriend = false,
        uint? Rgb = null,
        bool Typing = false);

    /// <summary>
    /// Immutable id-to-name snapshot the viewport queries while drawing floating name tags. The
    /// view model swaps the whole instance when a name changes and keeps the previous instance when
    /// nothing changed, so per-avatar tag textures only rebuild on a real edit.
    /// </summary>
    public sealed class WorldAvatarNameTagDirectory
    {
        public static WorldAvatarNameTagDirectory Empty { get; } = new(0, new Dictionary<Guid, WorldAvatarNameTag>());

        private readonly Dictionary<Guid, WorldAvatarNameTag> _tags;

        private WorldAvatarNameTagDirectory(long revision, Dictionary<Guid, WorldAvatarNameTag> tags)
        {
            Revision = revision;
            _tags = tags;
        }

        /// <summary>Advances only when the tag text for at least one resident changes.</summary>
        public long Revision { get; }

        public int Count => _tags.Count;

        /// <summary>The residents this snapshot has tags for.</summary>
        public IEnumerable<Guid> AvatarIds => _tags.Keys;

        public bool TryGet(Guid avatarId, out WorldAvatarNameTag tag)
        {
            return _tags.TryGetValue(avatarId, out tag!);
        }

        /// <summary>
        /// Builds the next snapshot, reusing <paramref name="previous"/> when every tag is unchanged
        /// so the renderer does not invalidate its cached textures on every roster refresh.
        /// </summary>
        public static WorldAvatarNameTagDirectory Create(
            WorldAvatarNameTagDirectory? previous,
            IEnumerable<WorldAvatarNameTagEntry> entries)
        {
            ArgumentNullException.ThrowIfNull(entries);
            var tags = new Dictionary<Guid, WorldAvatarNameTag>();
            foreach (var entry in entries)
            {
                if (entry.AvatarId == Guid.Empty)
                {
                    continue;
                }

                if (WorldAvatarNameTag.Create(entry.DisplayName, entry.Username, entry.LegacyName, entry.Away, entry.Busy, entry.Title, entry.Loading, entry.Label, entry.ShowUsername, entry.IsFriend, entry.Rgb, entry.Typing) is { } tag)
                {
                    tags[entry.AvatarId] = tag;
                }
            }

            if (previous is not null && SameTags(previous._tags, tags))
            {
                return previous;
            }

            return new WorldAvatarNameTagDirectory((previous?.Revision ?? 0) + 1, tags);
        }

        private static bool SameTags(
            Dictionary<Guid, WorldAvatarNameTag> left,
            Dictionary<Guid, WorldAvatarNameTag> right)
        {
            if (left.Count != right.Count)
            {
                return false;
            }

            foreach (var pair in left)
            {
                if (right.TryGetValue(pair.Key, out var other) == false || pair.Value != other)
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>
    /// Screen projection, fade and overlap layout for floating name tags. Tags keep a fixed pixel
    /// size like LLHUDNameTag; only their alpha changes with distance.
    /// </summary>
    public static class WorldAvatarNameTagLayout
    {
        /// <summary>The default vertical field of view (60 degrees); callers pass the current FOV when zoomed.</summary>
        public const float VerticalFieldOfViewRadians = MathF.PI / 3f;

        /// <summary>
        /// LLVOAvatar::idleUpdateNameTagText sets the name tag fade distance to CHAT_NORMAL_RADIUS
        /// (20 m) with a 5 m range, and to twice that (40 m) while chat is visible
        /// (llvoavatar.cpp:3658,3822,3893; indra_constants.h:266).
        /// </summary>
        public const float FadeDistanceMeters = 20f;
        public const float FadeRangeMeters = 5f;
        public const float BubbleFadeDistanceMeters = FadeDistanceMeters * 2f;

        /// <summary>
        /// The official alpha additionally ramps by the avatar's apparent angle: full at 5 degrees,
        /// zero at 2 degrees (llvoavatar.cpp:3618-3636).
        /// </summary>
        public const float ApparentAngleFullDegrees = 5f;
        public const float ApparentAngleZeroDegrees = 2f;

        /// <summary>Head-top height above the avatar root for full character geometry, in metres.</summary>
        public const float FullGeometryHeadHeightMeters = 1.95f;

        /// <summary>Head-top height of the low-poly fallback proxy in avatar-local units (WorldAvatarMeshBuilder).</summary>
        public const float ProxyHeadHeightMeters = 0.78f;

        /// <summary>Extra clearance so the tag floats above the head.</summary>
        public const float HeadClearanceMeters = 0.06f;

        /// <summary>
        /// Fraction of the measured head height added above the head anchor, like the official
        /// viewer's name-tag ellipsoid (0.17 of the body height). It replaces the fixed clearance
        /// when the actual head attachment is known, so compact/mesh avatars get tags just above
        /// their real head instead of at a classic human's fixed height.
        /// </summary>
        public const float MeasuredHeadClearanceFraction = 0.2f;

        /// <summary>Gap between the projected anchor and the tag's bottom edge, in physical pixels.</summary>
        public const float VerticalScreenOffsetPixels = 25f;

        /// <summary>
        /// Height of the head above the avatar's region position. Full skinned characters use their
        /// metre-scale bind pose; the low-poly proxy is scaled by the avatar root scale. Callers use
        /// this only when no head attachment anchor could be measured.
        /// </summary>
        public static float EstimateHeadHeight(WorldSceneObject avatar)
        {
            ArgumentNullException.ThrowIfNull(avatar);
            var height = avatar.AvatarGeometry is not null
                ? FullGeometryHeadHeightMeters
                : ProxyHeadHeightMeters * MathF.Abs(avatar.Scale.Z);
            return MathF.Max(height, 0.5f) + HeadClearanceMeters;
        }

        /// <summary>
        /// Turns a measured head-attachment height above the avatar root into the tag anchor height,
        /// adding a clearance proportional to the avatar's size so big heads clear the ears.
        /// </summary>
        public static float WithHeadClearance(float headAnchorHeight)
        {
            if (float.IsFinite(headAnchorHeight) == false || headAnchorHeight <= 0)
            {
                return HeadClearanceMeters;
            }

            return headAnchorHeight
                + MathF.Max(HeadClearanceMeters, headAnchorHeight * MeasuredHeadClearanceFraction);
        }

        /// <summary>
        /// Projects a render-space point through the frame's view-projection matrix into physical
        /// viewport pixels with the top-left origin used by the screen-space passes. Points behind
        /// the camera are rejected rather than wrapped to the other side of the screen.
        /// </summary>
        public static bool TryProjectToScreen(
            Vector3 renderPosition,
            Matrix4x4 viewProjection,
            float viewportWidth,
            float viewportHeight,
            out Vector2 screen)
        {
            return TryProjectToScreen(
                renderPosition,
                viewProjection,
                viewportWidth,
                viewportHeight,
                out screen,
                out _);
        }

        /// <summary>
        /// Projects a render-space point and also returns its window-space depth in [0, 1]. The
        /// official HUD passes depth-test name tags and hover text against the scene
        /// (llhudnametag.cpp:294-308, llhudtext.cpp:100-107); the depth is the same value the
        /// perspective divide writes for a scene fragment at that point, so the HUD quads can be
        /// compared against the scene depth buffer. A camera-facing billboard sits on a plane of
        /// constant view depth, so one anchor depth represents the whole tag.
        /// </summary>
        public static bool TryProjectToScreen(
            Vector3 renderPosition,
            Matrix4x4 viewProjection,
            float viewportWidth,
            float viewportHeight,
            out Vector2 screen,
            out float windowDepth)
        {
            screen = default;
            windowDepth = 1f;
            if (float.IsFinite(renderPosition.X) == false
                || float.IsFinite(renderPosition.Y) == false
                || float.IsFinite(renderPosition.Z) == false
                || viewportWidth <= 0
                || viewportHeight <= 0)
            {
                return false;
            }

            var clip = Vector4.Transform(new Vector4(renderPosition, 1f), viewProjection);
            if (clip.W <= 0.0001f)
            {
                return false;
            }

            var inverseW = 1f / clip.W;
            var ndcX = clip.X * inverseW;
            var ndcY = clip.Y * inverseW;
            var ndcZ = clip.Z * inverseW;
            if (float.IsFinite(ndcX) == false
                || float.IsFinite(ndcY) == false
                || float.IsFinite(ndcZ) == false)
            {
                return false;
            }

            screen = new Vector2(
                (ndcX * 0.5f + 0.5f) * viewportWidth,
                (0.5f - ndcY * 0.5f) * viewportHeight);
            windowDepth = Math.Clamp(ndcZ * 0.5f + 0.5f, 0f, 1f);
            return true;
        }

        /// <summary>
        /// From here on no tag can show without a chat bubble, whatever the size of the avatar and however far its drawn body
        /// is ahead of its last known position.
        /// </summary>
        public const float ReachMeters = FadeDistanceMeters + FadeRangeMeters + 15f;

        /// <summary>
        /// LLHUDText's fade alpha: full until the fade distance (20 m, or 40 m while chat is shown),
        /// then linearly to zero over the 5 m range (llhudtext.cpp:124-135).
        /// </summary>
        public static float FadeAlpha(float distanceMeters, bool chatBubble = false)
        {
            if (float.IsFinite(distanceMeters) == false)
            {
                return 0;
            }

            var fadeStart = chatBubble ? BubbleFadeDistanceMeters : FadeDistanceMeters;
            if (distanceMeters <= fadeStart)
            {
                return 1;
            }

            var fadeEnd = fadeStart + FadeRangeMeters;
            if (distanceMeters >= fadeEnd)
            {
                return 0;
            }

            return Math.Clamp((fadeEnd - distanceMeters) / FadeRangeMeters, 0, 1);
        }

        /// <summary>RenderNameShowTime (official default 10 s): how long a "Show briefly" tag stays up.</summary>
        public const float BriefShowSeconds = 10f;

        /// <summary>RenderNameFadeDuration (official default 1 s): the fade at the end of <see cref="BriefShowSeconds"/>.</summary>
        public const float BriefFadeSeconds = 1f;

        /// <summary>
        /// AvatarNameTagMode "Show briefly" (RENDER_NAME_FADE, llvoavatar.cpp:3570-3628): full alpha until
        /// RenderNameShowTime - RenderNameFadeDuration seconds after the avatar became visible, then a linear fade to
        /// zero at RenderNameShowTime. Visible chat keeps the tag, so callers skip this while a bubble shows.
        /// </summary>
        public static float BriefAlpha(double secondsVisible, float showSeconds = BriefShowSeconds, float fadeSeconds = BriefFadeSeconds)
        {
            if (secondsVisible >= showSeconds)
            {
                return 0f;
            }

            var startFade = showSeconds - fadeSeconds;
            if (secondsVisible <= startFade || fadeSeconds <= 0f)
            {
                return 1f;
            }

            return Math.Clamp(1f - (float)((secondsVisible - startFade) / fadeSeconds), 0f, 1f);
        }

        /// <summary>
        /// The apparent-angle alpha from LLVOAvatar::idleUpdateNameTagText: the angle is
        /// atan2(avatar bounding radius, distance) in degrees, full above 5 degrees and zero below 2.
        /// </summary>
        public static float ApparentAngleAlpha(float avatarRadiusMeters, float distanceMeters)
        {
            if (float.IsFinite(avatarRadiusMeters) == false
                || float.IsFinite(distanceMeters) == false)
            {
                return 0;
            }
            if (distanceMeters <= 0.001f)
            {
                return 1;
            }

            var angle = MathF.Atan2(MathF.Max(avatarRadiusMeters, 0.01f), distanceMeters) * (180f / MathF.PI);
            if (angle >= ApparentAngleFullDegrees)
            {
                return 1;
            }
            if (angle <= ApparentAngleZeroDegrees)
            {
                return 0;
            }

            return (angle - ApparentAngleZeroDegrees) / (ApparentAngleFullDegrees - ApparentAngleZeroDegrees);
        }

        /// <summary>The scene camera's near plane, in metres.</summary>
        public const float CameraNearPlaneMeters = 0.1f;

        /// <summary>
        /// LLHUDText / LLHUDNameTag::updateVisibility (llhudtext.cpp:367-385, llhudnametag.cpp:583-600):
        /// the text is pushed toward the camera by the source object's radius, or to just past the
        /// near plane when that would cross it, and the fade distance and depth are measured from the
        /// pushed point. The push runs along the view ray, so the screen position is unchanged.
        /// Returns false when the anchor is behind the camera. The view direction is read from the
        /// view-projection's clip-w row (w is the distance along the view axis).
        /// </summary>
        public static bool TryPushTowardCamera(
            Vector3 anchor,
            Vector3 camera,
            Matrix4x4 viewProjection,
            float radius,
            out Vector3 pushed)
        {
            pushed = anchor;
            var forward = new Vector3(viewProjection.M14, viewProjection.M24, viewProjection.M34);
            var vector = anchor - camera;
            var length = vector.Length();
            if (forward.LengthSquared() < 1e-12f || length < 1e-6f || float.IsFinite(length) == false)
            {
                return length >= 1e-6f;
            }

            forward = Vector3.Normalize(forward);
            var along = Vector3.Dot(vector, forward);
            if (along <= 0f)
            {
                return false;
            }

            var pushRadius = float.IsFinite(radius) ? MathF.Max(radius, 0f) : 0f;
            const float NearOffset = CameraNearPlaneMeters + 0.1f;
            pushed = along <= NearOffset + pushRadius
                ? camera + vector * (NearOffset / along)
                : anchor - vector * (pushRadius / length);
            return true;
        }

        /// <summary>LLHUDNameTag's overlap constants (llhudnametag.cpp:54-61).</summary>
        public const float OverlapBufferPixels = 2f;
        public const float OverlapSpringStrength = 0.7f;
        public const int OverlapIterations = 10;
        public const float OverlapPositionDampingSeconds = 0.2f;
        public const float OverlapMaximumStableCameraVelocity = 0.1f;

        /// <summary>LLSmoothInterpolation::calcInterpolant: <c>1 - 2^(-dt / tc)</c>.</summary>
        public static float DampingInterpolant(float deltaSeconds, float timeConstantSeconds = OverlapPositionDampingSeconds)
        {
            if (timeConstantSeconds <= 0f)
            {
                return 1f;
            }

            return Math.Clamp(1f - MathF.Pow(2f, -MathF.Max(deltaSeconds, 0f) / timeConstantSeconds), 0f, 1f);
        }

        /// <summary>
        /// LLHUDNameTag::updateScreenPos: the offset that keeps a tag rectangle (left, top, width,
        /// height in pixels, drawn at <paramref name="offset"/>) inside the viewport.
        /// </summary>
        public static Vector2 ClampOffset(Vector4 rect, Vector2 offset, float viewportWidth, float viewportHeight)
        {
            var left = rect.X + offset.X;
            var top = rect.Y + offset.Y;
            var clampedLeft = Math.Clamp(left, 0f, MathF.Max(0f, viewportWidth - rect.Z));
            var clampedTop = Math.Clamp(top, 0f, MathF.Max(0f, viewportHeight - rect.W));
            return new Vector2(offset.X + (clampedLeft - left), offset.Y + (clampedTop - top));
        }

        /// <summary>
        /// LLHUDNameTag::updateAll's overlap pass (llhudnametag.cpp:788-841): ten rounds of pairwise
        /// spring pushes between overlapping tag rectangles (each grown by a 2 px buffer), aspect-
        /// weighted and limited by the overlap size, re-clamping each tag to the screen after every
        /// push. <paramref name="rects"/> are the tags at zero offset, ordered far to near;
        /// <paramref name="targets"/> receives the target offsets and should start at the clamp offset.
        /// All tags share the official mass of 10, so each side takes half of the push.
        /// </summary>
        public static void ResolveOverlapTargets(
            ReadOnlySpan<Vector4> rects,
            Span<Vector2> targets,
            float viewportWidth,
            float viewportHeight)
        {
            if (targets.Length < rects.Length)
            {
                throw new ArgumentException("One target offset per rectangle is required.", nameof(targets));
            }

            const float Half = 0.5f;
            for (var iteration = 0; iteration < OverlapIterations; iteration++)
            {
                for (var source = 0; source < rects.Length; source++)
                {
                    for (var destination = source + 1; destination < rects.Length; destination++)
                    {
                        var sourceRect = SoftRect(rects[source], targets[source]);
                        var destinationRect = SoftRect(rects[destination], targets[destination]);
                        var intersectLeft = MathF.Max(sourceRect.X, destinationRect.X);
                        var intersectTop = MathF.Max(sourceRect.Y, destinationRect.Y);
                        var intersectRight = MathF.Min(sourceRect.X + sourceRect.Z, destinationRect.X + destinationRect.Z);
                        var intersectBottom = MathF.Min(sourceRect.Y + sourceRect.W, destinationRect.Y + destinationRect.W);
                        if (intersectRight < intersectLeft || intersectBottom < intersectTop)
                        {
                            continue;
                        }

                        // intersect_rect.stretch(-BUFFER_SIZE * 0.5f)
                        var intersectWidth = MathF.Max(0f, intersectRight - intersectLeft - OverlapBufferPixels);
                        var intersectHeight = MathF.Max(0f, intersectBottom - intersectTop - OverlapBufferPixels);
                        var sourceCenter = new Vector2(sourceRect.X + (sourceRect.Z * 0.5f), sourceRect.Y + (sourceRect.W * 0.5f));
                        var destinationCenter = new Vector2(destinationRect.X + (destinationRect.Z * 0.5f), destinationRect.Y + (destinationRect.W * 0.5f));
                        var force = NormalizeOrZero(destinationCenter - sourceCenter);
                        var sourceForce = -force;
                        var destinationForce = force;
                        sourceForce.Y *= sourceRect.Z / MathF.Max(sourceRect.W, 0.001f);
                        sourceForce = NormalizeOrZero(sourceForce);
                        destinationForce.Y *= destinationRect.Z / MathF.Max(destinationRect.W, 0.001f);
                        destinationForce = NormalizeOrZero(destinationForce);
                        sourceForce.X *= MathF.Min(intersectWidth * Half, intersectHeight * OverlapSpringStrength);
                        sourceForce.Y *= MathF.Min(intersectHeight * Half, intersectWidth * OverlapSpringStrength);
                        destinationForce.X *= MathF.Min(intersectWidth * Half, intersectHeight * OverlapSpringStrength);
                        destinationForce.Y *= MathF.Min(intersectHeight * Half, intersectWidth * OverlapSpringStrength);
                        targets[source] = ClampOffset(rects[source], targets[source] + sourceForce, viewportWidth, viewportHeight);
                        targets[destination] = ClampOffset(rects[destination], targets[destination] + destinationForce, viewportWidth, viewportHeight);
                    }
                }
            }
        }

        private static Vector4 SoftRect(Vector4 rect, Vector2 offset)
        {
            var half = OverlapBufferPixels * 0.5f;
            return new Vector4(rect.X + offset.X - half, rect.Y + offset.Y - half, rect.Z + OverlapBufferPixels, rect.W + OverlapBufferPixels);
        }

        private static Vector2 NormalizeOrZero(Vector2 value)
        {
            var length = value.Length();
            return length > 1e-6f ? value / length : Vector2.Zero;
        }
    }

    /// <summary>
    /// Finds where each resident's head actually is instead of assuming a classic human's height.
    /// Every rigid attachment sitting on a head attachment point (skull, mouth, chin, ears, eyes,
    /// nose) carries the posed head joint placement in its palette slot; the highest of those above
    /// the avatar's presented root tracks small/chibi and mesh-body avatars, whose rendered head can
    /// sit far below the classic body's bind-pose head. Avatars without a rigid head attachment (for
    /// example a rigged mesh head) fall back to <see cref="WorldAvatarNameTagLayout.EstimateHeadHeight"/>.
    /// </summary>
    public static class WorldAvatarNameTagAnchorResolver
    {
        private static readonly HashSet<byte> s_headAttachmentPoints = [2, 11, 12, 13, 14, 15, 16, 17];

        /// <summary>Attachment points carried by head geometry (official viewer attachment point table).</summary>
        public static bool IsHeadAttachmentPoint(byte point)
        {
            return s_headAttachmentPoints.Contains(point);
        }

        /// <summary>
        /// Indexes the palette slots of rigid attachment roots by object id. Rebuild only when the
        /// overlay layout changes; the rigid slots do not depend on the animation frame.
        /// </summary>
        public static void BuildRigidSlotIndex(WorldSkinLayout layout, Dictionary<Guid, int> destination)
        {
            ArgumentNullException.ThrowIfNull(layout);
            ArgumentNullException.ThrowIfNull(destination);
            destination.Clear();
            for (var index = 0; index < layout.Slots.Count; index++)
            {
                var slot = layout.Slots[index];
                if (slot.Kind == WorldSkinSlotKind.Rigid)
                {
                    destination[slot.ObjectId] = index;
                }
            }
        }

        /// <summary>
        /// Lists the palette slots of rigid head attachments with the avatar that wears them, one avatar after the other. The
        /// forest is ordered avatar-first with its worn linksets following. Rebuild with the forest or the slot index.
        /// </summary>
        public static void BuildHeadSlots(
            IReadOnlyList<WorldSceneObject> forest,
            IReadOnlyDictionary<Guid, int> rigidSlotByObject,
            List<(Guid AvatarId, int Slot)> destination)
        {
            ArgumentNullException.ThrowIfNull(forest);
            ArgumentNullException.ThrowIfNull(rigidSlotByObject);
            ArgumentNullException.ThrowIfNull(destination);
            destination.Clear();
            if (rigidSlotByObject.Count == 0)
            {
                return;
            }

            var avatarId = Guid.Empty;
            var avatarLocalId = 0u;
            for (var index = 0; index < forest.Count; index++)
            {
                var worldObject = forest[index];
                if (worldObject.Shape == WorldPrimitiveShape.Avatar)
                {
                    avatarId = worldObject.Id;
                    avatarLocalId = worldObject.LocalId;
                }
                else if (avatarId != Guid.Empty
                    && worldObject.ParentLocalId == avatarLocalId
                    && IsHeadAttachmentPoint(worldObject.AttachmentPoint)
                    && rigidSlotByObject.TryGetValue(worldObject.Id, out var slot))
                {
                    destination.Add((avatarId, slot));
                }
            }
        }

        /// <summary>
        /// Records the highest head attachment above the presented root of each of the <paramref name="wanted"/> avatars, in
        /// Second Life metres. The palette holds the posed, dead-reckoned placement.
        /// </summary>
        public static void ResolveHeadHeights(
            IReadOnlyList<(Guid AvatarId, int Slot)> headSlots,
            WorldSkinPaletteState paletteState,
            IReadOnlySet<Guid> wanted,
            Dictionary<Guid, float> destination)
        {
            ArgumentNullException.ThrowIfNull(headSlots);
            ArgumentNullException.ThrowIfNull(paletteState);
            ArgumentNullException.ThrowIfNull(wanted);
            ArgumentNullException.ThrowIfNull(destination);
            destination.Clear();
            if (paletteState.Layout is not { } layout || headSlots.Count == 0)
            {
                return;
            }

            var palette = paletteState.Data;
            var currentAvatar = Guid.Empty;
            var currentRoot = Matrix4x4.Identity;
            var hasRoot = false;
            var currentHeight = float.NegativeInfinity;
            for (var index = 0; index < headSlots.Count; index++)
            {
                var (avatarId, slot) = headSlots[index];
                if (avatarId != currentAvatar)
                {
                    FlushHeadHeight(destination, currentAvatar, hasRoot, currentHeight);
                    currentAvatar = avatarId;
                    currentRoot = Matrix4x4.Identity;
                    hasRoot = wanted.Contains(avatarId) && paletteState.TryGetRootMatrix(avatarId, out currentRoot);
                    currentHeight = float.NegativeInfinity;
                }

                if (hasRoot == false)
                {
                    continue;
                }

                var matrix = WorldSkinPalette.Read(palette, layout.FirstSlot + slot);
                var world = Vector3.Transform(matrix.Translation, currentRoot);
                currentHeight = MathF.Max(currentHeight, world.Z - currentRoot.Translation.Z);
            }

            FlushHeadHeight(destination, currentAvatar, hasRoot, currentHeight);
        }

        private static void FlushHeadHeight(
            Dictionary<Guid, float> destination,
            Guid avatarId,
            bool hasRoot,
            float height)
        {
            if (avatarId != Guid.Empty
                && hasRoot
                && float.IsFinite(height)
                && height > float.NegativeInfinity)
            {
                destination[avatarId] = height;
            }
        }
    }
}
