using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.OpenGL;
using Avalonia.Platform;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldNameTagTests
{
    [Fact]
    public void DisplayNameAndUsernameBecomeTheTwoTagLines()
    {
        var tag = WorldAvatarNameTag.Create("Nop", "kyomuno.tsuki", "Kyomuno Tsuki");

        Assert.NotNull(tag);
        Assert.Equal("Nop", tag.PrimaryLine);
        Assert.Equal("kyomuno.tsuki", tag.SecondaryLine);
    }

    [Fact]
    public void LegacyNameIsASingleLineUntilADisplayNameArrives()
    {
        var tag = WorldAvatarNameTag.Create(null, "kyomuno.tsuki", "Kyomuno Tsuki");

        Assert.NotNull(tag);
        Assert.Equal("Kyomuno Tsuki", tag.PrimaryLine);
        Assert.Equal(string.Empty, tag.SecondaryLine);
    }

    [Fact]
    public void DefaultDisplayNameDoesNotRepeatTheLegacyName()
    {
        var tag = WorldAvatarNameTag.Create("Kyomuno Tsuki", "kyomuno.tsuki", "Kyomuno Tsuki");

        Assert.NotNull(tag);
        Assert.Equal("Kyomuno Tsuki", tag.PrimaryLine);
        Assert.Equal(string.Empty, tag.SecondaryLine);
    }

    [Fact]
    public void UsernameIsDerivedFromTheLegacyNameWhenTheNameServiceOmitsIt()
    {
        var tag = WorldAvatarNameTag.Create("Nop", null, "Kyomuno Tsuki");

        Assert.NotNull(tag);
        Assert.Equal("Nop", tag.PrimaryLine);
        Assert.Equal("kyomuno.tsuki", tag.SecondaryLine);
    }

    [Fact]
    public void UnresolvedPlaceholdersProduceNoTag()
    {
        Assert.Null(WorldAvatarNameTag.Create("Resolving name…", null, null));
        Assert.Null(WorldAvatarNameTag.Create("??", null, string.Empty));
        var fromUsernameOnly = WorldAvatarNameTag.Create(null, "kyomuno.tsuki", null);
        Assert.NotNull(fromUsernameOnly);
        Assert.Equal("kyomuno.tsuki", fromUsernameOnly.PrimaryLine);
        Assert.Equal(string.Empty, fromUsernameOnly.SecondaryLine);
    }

    [Fact]
    public void DirectoryReusesThePreviousSnapshotWhenNothingChanged()
    {
        var entry = new WorldAvatarNameTagEntry(Guid.NewGuid(), "Nop", "kyomuno.tsuki", "Kyomuno Tsuki");
        var first = WorldAvatarNameTagDirectory.Create(null, [entry]);

        Assert.Equal(1, first.Revision);
        Assert.Equal(1, first.Count);
        Assert.True(first.TryGet(entry.AvatarId, out var tag));
        Assert.Equal("Nop", tag.PrimaryLine);

        var unchanged = WorldAvatarNameTagDirectory.Create(first, [entry]);
        Assert.Same(first, unchanged);

        var renamed = WorldAvatarNameTagDirectory.Create(first, [entry with { DisplayName = "Kyo" }]);
        Assert.NotSame(first, renamed);
        Assert.Equal(2, renamed.Revision);
        Assert.True(renamed.TryGet(entry.AvatarId, out var renamedTag));
        Assert.Equal("Kyo", renamedTag.PrimaryLine);
    }

    [Fact]
    public void SignaledAwayAndBusyAnimationsBecomeTheStatusLine()
    {
        Assert.Equal(string.Empty, WorldAvatarNameTag.Create("Nop", "kyomuno.tsuki", "Kyomuno Tsuki")!.StatusLine);
        var away = WorldAvatarNameTag.Create("Nop", "kyomuno.tsuki", "Kyomuno Tsuki", away: true);
        Assert.Equal("Away", away!.StatusLine);
        var busy = WorldAvatarNameTag.Create("Nop", "kyomuno.tsuki", "Kyomuno Tsuki", busy: true);
        Assert.Equal("Do Not Disturb", busy!.StatusLine);
        var both = WorldAvatarNameTag.Create("Nop", "kyomuno.tsuki", "Kyomuno Tsuki", away: true, busy: true);
        Assert.Equal("Away, Do Not Disturb", both!.StatusLine);
    }

    [Fact]
    public void LoadingCloudResidentsGetTheOfficialLoadingStatusLine()
    {
        // getHasMissingParts adds AvatarLoadingData ("Loading") after the other status words
        // (llvoavatar.cpp:3721-3753).
        var loading = WorldAvatarNameTag.Create("Nop", "kyomuno.tsuki", "Kyomuno Tsuki", loading: true);
        Assert.Equal("Loading", loading!.StatusLine);
        var awayAndLoading = WorldAvatarNameTag.Create(
            "Nop",
            "kyomuno.tsuki",
            "Kyomuno Tsuki",
            away: true,
            loading: true);
        Assert.Equal("Away, Loading", awayAndLoading!.StatusLine);

        var entry = new WorldAvatarNameTagEntry(Guid.NewGuid(), "Nop", "kyomuno.tsuki", "Kyomuno Tsuki") { Loading = true };
        var directory = WorldAvatarNameTagDirectory.Create(null, [entry]);
        Assert.True(directory.TryGet(entry.AvatarId, out var tag));
        Assert.Equal("Loading", tag.StatusLine);
    }

    [Fact]
    public void DirectorySnapshotChangesWhenPresenceChanges()
    {
        var entry = new WorldAvatarNameTagEntry(Guid.NewGuid(), "Nop", "kyomuno.tsuki", "Kyomuno Tsuki");
        var first = WorldAvatarNameTagDirectory.Create(null, [entry]);

        var away = WorldAvatarNameTagDirectory.Create(first, [entry with { Away = true }]);
        Assert.NotSame(first, away);
        Assert.Equal(2, away.Revision);
        Assert.True(away.TryGet(entry.AvatarId, out var awayTag));
        Assert.Equal("Away", awayTag.StatusLine);

        var back = WorldAvatarNameTagDirectory.Create(away, [entry]);
        Assert.NotSame(away, back);
        Assert.True(back.TryGet(entry.AvatarId, out var backTag));
        Assert.Equal(string.Empty, backTag.StatusLine);
    }

    [Fact]
    public void GroupTitleBecomesTheTitleLine()
    {
        var titled = WorldAvatarNameTag.Create("Nop", "kyomuno.tsuki", "Kyomuno Tsuki", title: "Bad Coders Member");
        Assert.Equal("Bad Coders Member", titled!.TitleLine);
        Assert.Equal(string.Empty, WorldAvatarNameTag.Create("Nop", null, "Kyomuno Tsuki")!.TitleLine);
        // Control characters would break the single-line texture; the official replaces them too.
        var control = WorldAvatarNameTag.Create("Nop", null, "Kyomuno Tsuki", title: "Line\ntitle");
        Assert.Equal("Line?title", control!.TitleLine);
    }

    [Fact]
    public void DirectorySnapshotChangesWhenTheTitleChanges()
    {
        var entry = new WorldAvatarNameTagEntry(Guid.NewGuid(), "Nop", "kyomuno.tsuki", "Kyomuno Tsuki");
        var first = WorldAvatarNameTagDirectory.Create(null, [entry]);

        var titled = WorldAvatarNameTagDirectory.Create(first, [entry with { Title = "Bad Coders Member" }]);
        Assert.NotSame(first, titled);
        Assert.True(titled.TryGet(entry.AvatarId, out var titledTag));
        Assert.Equal("Bad Coders Member", titledTag.TitleLine);
    }

    [Fact]
    public void HeadHeightUsesGeometryOrTheScaledProxy()
    {
        var fullBody = Avatar(new Vector3(1, 1, 1)) with { AvatarGeometry = WorldAvatarGeometry.Empty };
        Assert.Equal(
            WorldAvatarNameTagLayout.FullGeometryHeadHeightMeters + WorldAvatarNameTagLayout.HeadClearanceMeters,
            WorldAvatarNameTagLayout.EstimateHeadHeight(fullBody),
            3);

        var proxy = Avatar(new Vector3(1, 1, 1.5f));
        Assert.Equal(
            WorldAvatarNameTagLayout.ProxyHeadHeightMeters * 1.5f + WorldAvatarNameTagLayout.HeadClearanceMeters,
            WorldAvatarNameTagLayout.EstimateHeadHeight(proxy),
            3);
    }

    [Fact]
    public void MeasuredHeadClearanceScalesWithTheAvatarAndKeepsAMinimumGap()
    {
        // A compact mesh-body avatar with a 0.73 m head anchor gets a proportionally small clearance.
        Assert.Equal(0.876f, WorldAvatarNameTagLayout.WithHeadClearance(0.73f), 3);
        // A human-sized head anchor gets close to the old fixed full-body estimate.
        Assert.Equal(1.92f, WorldAvatarNameTagLayout.WithHeadClearance(1.6f), 3);
        // Small measurements keep the minimum clearance gap above the anchor.
        Assert.Equal(
            0.01f + WorldAvatarNameTagLayout.HeadClearanceMeters,
            WorldAvatarNameTagLayout.WithHeadClearance(0.01f),
            3);
        Assert.Equal(WorldAvatarNameTagLayout.HeadClearanceMeters, WorldAvatarNameTagLayout.WithHeadClearance(float.NaN));
    }

    [Fact]
    public void HeadAnchorResolverMeasuresTheHighestRigidHeadAttachment()
    {
        var avatarId = Guid.NewGuid();
        var noseId = Guid.NewGuid();
        var earId = Guid.NewGuid();
        var riggedId = Guid.NewGuid();
        const uint avatarLocalId = 7;
        var root = new WorldAvatarRoot(
            new Vector3(100, 200, 30),
            Quaternion.Identity,
            Vector3.One,
            Vector3.Zero,
            Vector3.Zero,
            0,
            false);
        var layout = new WorldSkinLayout(
            [avatarId],
            [root],
            [
                new WorldSkinSlot(WorldSkinSlotKind.Rigid, avatarId, noseId, 0, Matrix4x4.CreateTranslation(0, 0, 0.62f)),
                new WorldSkinSlot(WorldSkinSlotKind.Rigid, avatarId, earId, 0, Matrix4x4.CreateTranslation(0, 0, 0.73f)),
                // Rigged slots are per joint and carry no attachment placement; they must be ignored.
                new WorldSkinSlot(WorldSkinSlotKind.Rigged, avatarId, riggedId, 4, Matrix4x4.CreateTranslation(0, 0, 5f)),
            ]);
        var state = new WorldSkinPaletteState();
        state.Attach(layout);

        var forest = new List<WorldSceneObject>
        {
            new(avatarId, avatarLocalId, 0, root.Position, Quaternion.Identity, Vector3.One, WorldPrimitiveShape.Avatar, Vector4.One),
            new(noseId, 8, avatarLocalId, root.Position, Quaternion.Identity, Vector3.One, WorldPrimitiveShape.Box, Vector4.One) { AttachmentPoint = 17 },
            new(earId, 9, avatarLocalId, root.Position, Quaternion.Identity, Vector3.One, WorldPrimitiveShape.Box, Vector4.One) { AttachmentPoint = 13 },
            // A linkset child that repeats the head point but is not the attachment root.
            new(Guid.NewGuid(), 10, 9, root.Position, Quaternion.Identity, Vector3.One, WorldPrimitiveShape.Box, Vector4.One) { AttachmentPoint = 13 },
            // A rigid attachment on a non-head point must not move the anchor.
            new(riggedId, 11, avatarLocalId, root.Position, Quaternion.Identity, Vector3.One, WorldPrimitiveShape.Box, Vector4.One) { AttachmentPoint = 6 },
        };

        var rigidSlots = new Dictionary<Guid, int>();
        WorldAvatarNameTagAnchorResolver.BuildRigidSlotIndex(layout, rigidSlots);
        Assert.Equal(2, rigidSlots.Count);

        var heights = new Dictionary<Guid, float>();
        WorldAvatarNameTagAnchorResolver.ResolveHeadHeights(forest, state, rigidSlots, heights);

        Assert.True(heights.TryGetValue(avatarId, out var height));
        Assert.Equal(0.73f, height, 3);
        Assert.Single(heights);
    }

    [Fact]
    public void ProjectionMapsInFrontPointsAndRejectsPointsBehindTheCamera()
    {
        var view = Matrix4x4.CreateLookAt(new Vector3(0, 0, 0), new Vector3(0, 0, -1), Vector3.UnitY);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3f, 1f, 0.1f, 100f);
        var viewProjection = view * projection;

        Assert.True(WorldAvatarNameTagLayout.TryProjectToScreen(new Vector3(0, 0, -5), viewProjection, 800, 600, out var center));
        Assert.Equal(400, center.X, 2);
        Assert.Equal(300, center.Y, 2);

        Assert.True(WorldAvatarNameTagLayout.TryProjectToScreen(new Vector3(1, 0, -5), viewProjection, 800, 600, out var right));
        Assert.True(right.X > center.X);
        Assert.True(WorldAvatarNameTagLayout.TryProjectToScreen(new Vector3(0, 1, -5), viewProjection, 800, 600, out var up));
        Assert.True(up.Y < center.Y);

        Assert.False(WorldAvatarNameTagLayout.TryProjectToScreen(new Vector3(0, 0, 5), viewProjection, 800, 600, out _));
    }

    [Fact]
    public void ProjectionReportsTheSceneDepthUsedForHudDepthTesting()
    {
        // The official HUD passes depth-test name tags and hover text against the scene
        // (llhudnametag.cpp:294-308, llhudtext.cpp:100-107), so the projection also returns the
        // window depth the perspective divide writes for a scene fragment at the anchor.
        var view = Matrix4x4.CreateLookAt(Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3f, 1f, 0.1f, 100f);
        var viewProjection = view * projection;

        Assert.True(WorldAvatarNameTagLayout.TryProjectToScreen(
            new Vector3(0, 0, -5), viewProjection, 800, 600, out _, out var nearDepth));
        Assert.True(WorldAvatarNameTagLayout.TryProjectToScreen(
            new Vector3(0, 0, -50), viewProjection, 800, 600, out _, out var farDepth));
        Assert.InRange(nearDepth, 0f, 1f);
        Assert.InRange(farDepth, 0f, 1f);
        Assert.True(farDepth > nearDepth);

        // A camera-facing billboard sits on a plane of constant view depth, so points across the
        // quad share the anchor depth.
        Assert.True(WorldAvatarNameTagLayout.TryProjectToScreen(
            new Vector3(0.5f, -0.25f, -5), viewProjection, 800, 600, out _, out var offCenterDepth));
        Assert.Equal(nearDepth, offCenterDepth, 5);

        Assert.False(WorldAvatarNameTagLayout.TryProjectToScreen(
            new Vector3(0, 0, 5), viewProjection, 800, 600, out _, out _));
    }

    [Fact]
    public void TagHeightScalesWithDistanceAndClampsToTheDipRange()
    {
        Assert.Equal(78f, WorldAvatarNameTagLayout.HeightPixelsForDistance(3f, 966f, 1.5f), 2);
        Assert.Equal(30f, WorldAvatarNameTagLayout.HeightPixelsForDistance(500f, 966f, 1.5f), 2);
        Assert.Equal(78f, WorldAvatarNameTagLayout.MaximumHeightDip * 1.5f, 2);

        var near = WorldAvatarNameTagLayout.HeightPixelsForDistance(2f, 900f, 1.0f);
        var middle = WorldAvatarNameTagLayout.HeightPixelsForDistance(8f, 900f, 1.0f);
        var far = WorldAvatarNameTagLayout.HeightPixelsForDistance(80f, 900f, 1.0f);
        Assert.True(near >= middle);
        Assert.True(middle >= far);
        Assert.InRange(near, WorldAvatarNameTagLayout.MinimumHeightDip, WorldAvatarNameTagLayout.MaximumHeightDip);
        Assert.InRange(middle, WorldAvatarNameTagLayout.MinimumHeightDip, WorldAvatarNameTagLayout.MaximumHeightDip);
        Assert.Equal(WorldAvatarNameTagLayout.MinimumHeightDip, far);
    }

    [Fact]
    public void NameTagFadeMatchesTheOfficialDistanceAndAngleRamps()
    {
        // LLHUDText setFadeDistance(CHAT_NORMAL_RADIUS 20, 5): full to 20 m, gone at 25 m.
        Assert.Equal(1f, WorldAvatarNameTagLayout.FadeAlpha(10f));
        Assert.Equal(1f, WorldAvatarNameTagLayout.FadeAlpha(20f));
        Assert.Equal(0.5f, WorldAvatarNameTagLayout.FadeAlpha(22.5f), 3);
        Assert.Equal(0f, WorldAvatarNameTagLayout.FadeAlpha(25f));
        Assert.Equal(0f, WorldAvatarNameTagLayout.FadeAlpha(30f));

        // Chat doubles the distance (LLVOAvatar uses CHAT_NORMAL_RADIUS * 2).
        Assert.Equal(1f, WorldAvatarNameTagLayout.FadeAlpha(30f, chatBubble: true));
        Assert.Equal(0.5f, WorldAvatarNameTagLayout.FadeAlpha(42.5f, chatBubble: true), 3);
        Assert.Equal(0f, WorldAvatarNameTagLayout.FadeAlpha(45f, chatBubble: true));

        // Apparent angle = atan2(radius, distance): full above 5 degrees, zero below 2.
        Assert.Equal(1f, WorldAvatarNameTagLayout.ApparentAngleAlpha(1.1f, 10f));
        Assert.InRange(WorldAvatarNameTagLayout.ApparentAngleAlpha(1.1f, 20f), 0.36f, 0.40f);
        Assert.Equal(0f, WorldAvatarNameTagLayout.ApparentAngleAlpha(1.1f, 40f));
        Assert.Equal(1f, WorldAvatarNameTagLayout.ApparentAngleAlpha(1.1f, 0f));
    }

    [Fact]
    public void PremultipliedTagPixelsAreNotUnpremultipliedOnCopy()
    {
        // BGRA (128, 64, 32) with alpha 128 is a valid premultiplied color; RGBA output must keep
        // the channels premultiplied because the pass blends with GL_ONE/GL_ONE_MINUS_SRC_ALPHA.
        var source = new byte[] { 32, 64, 128, 128 };
        using var framebuffer = new FakeLockedFramebuffer(source, 1, 1, PixelFormat.Bgra8888, AlphaFormat.Premul);

        var rgba = WorldNameTagTextureFactory.CopyRgba(framebuffer, 1, 1);

        Assert.Equal(new byte[] { 128, 64, 32, 128 }, rgba);
        Assert.True(WorldNameTagTextureFactory.OutputIsPremultipliedAlpha);
    }

    [Fact]
    public void NameTagShaderSourcesProvideCompatibilityVariants()
    {
        var shaders = WorldViewport.GetNameTagShaderSources(GlProfileType.OpenGL);

        Assert.Equal(4, shaders.Count);
        Assert.StartsWith("#version 300 es", shaders[0].VertexShader, StringComparison.Ordinal);
        Assert.Contains("uViewportSize", shaders[0].VertexShader, StringComparison.Ordinal);
        Assert.Contains("uTagTexture", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("uAlpha", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("attribute vec2 aPosition", shaders[3].VertexShader, StringComparison.Ordinal);
        Assert.Contains("texture2D", shaders[3].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("gl_FragColor", shaders[3].FragmentShader, StringComparison.Ordinal);
    }

    [Fact]
    public void ShowNameTagsDefaultsToOnAndRoundTripsThroughSettingsJson()
    {
        var settings = new ViewerSettings();
        Assert.True(settings.WorldShowNameTags);

        settings.WorldShowNameTags = false;
        var json = JsonSerializer.Serialize(settings);
        Assert.Contains("\"WorldShowNameTags\":false", json, StringComparison.Ordinal);
        Assert.False(JsonSerializer.Deserialize<ViewerSettings>(json)!.WorldShowNameTags);
    }

    private static WorldSceneObject Avatar(Vector3 scale)
    {
        return new WorldSceneObject(
            Guid.NewGuid(),
            1,
            0,
            Vector3.Zero,
            Quaternion.Identity,
            scale,
            WorldPrimitiveShape.Avatar,
            Vector4.One);
    }

    private sealed class FakeLockedFramebuffer : ILockedFramebuffer
    {
        private readonly GCHandle _pixels;

        public FakeLockedFramebuffer(byte[] pixels, int width, int height, PixelFormat format, AlphaFormat alphaFormat)
        {
            _pixels = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            Size = new PixelSize(width, height);
            RowBytes = width * 4;
            Format = format;
            AlphaFormat = alphaFormat;
        }

        public IntPtr Address => _pixels.AddrOfPinnedObject();

        public PixelSize Size { get; }

        public int RowBytes { get; }

        public global::Avalonia.Vector Dpi { get; } = new(96, 96);

        public PixelFormat Format { get; }

        public AlphaFormat AlphaFormat { get; }

        public void Dispose()
        {
            if (_pixels.IsAllocated)
            {
                _pixels.Free();
            }
        }
    }
}
