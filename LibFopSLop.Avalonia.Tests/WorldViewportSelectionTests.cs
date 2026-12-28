using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Input;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldViewportSelectionTests
{
    [Fact]
    public void CaptureCameraStateReportsTheLiveCamera()
    {
        var viewport = new WorldViewport { Camera = new WorldCamera() };
        viewport.Camera.Update(new System.Numerics.Vector3(100, 100, 30), System.Numerics.Vector3.UnitY);

        var state = viewport.CaptureCameraState();
        Assert.True(state.FollowingAvatar);
        Assert.False(state.Mouselook);
        Assert.False(state.ViewportMouselook);
        Assert.Equal(Guid.Empty, state.FocusObjectId);
        Assert.Equal(WorldCameraInput.None, state.HeldInput);
        Assert.Null(state.ConstraintPlane);
        Assert.Equal(viewport.Camera.CapturePose().Eye, state.Pose.Eye);
    }

    [Fact]
    public void RightPressOnEmptySkyRaisesNoContextRequest()
    {
        var viewport = new WorldViewport();
        var requests = new List<WorldViewport.WorldObjectContextRequest>();
        viewport.ObjectContextRequested += (_, request) => requests.Add(request);

        // LLToolPie::handleRightMouseDown shows no pie for an empty sky/pick.
        viewport.InjectPointerPressed(10, 10, "right");
        Assert.Empty(requests);

        viewport.InjectPointerReleased();
        Assert.Empty(requests);
    }

    [Fact]
    public void SelectObjectExtendBuildsAUnionSelectionAndTogglesFamilies()
    {
        var scene = new WorldScene();
        var rootA = CreateObject(1, 0);
        var childA = CreateObject(2, 1);
        var rootB = CreateObject(3, 0);
        scene.AddOrUpdate(rootA);
        scene.AddOrUpdate(childA);
        scene.AddOrUpdate(rootB);
        var viewport = new WorldViewport { Scene = scene };

        // Selecting a child expands to its linkset root.
        Assert.True(viewport.SelectObject(childA.Id));
        Assert.Equal([rootA.Id], viewport.SelectedRootIds);
        Assert.Equal(childA.Id, viewport.SelectedObjectId);

        // Extend adds the other family and keeps the focus on the newly clicked root.
        Assert.True(viewport.SelectObject(rootB.Id, extend: true));
        // The last selected comes first: it becomes the root when they are linked.
        Assert.Equal([rootB.Id, rootA.Id], viewport.SelectedRootIds);
        Assert.Equal(2, viewport.SelectedRootCount);
        Assert.Equal(rootB.Id, viewport.SelectedObjectId);

        // Extending over a selected family removes it; the focus moves to the survivor.
        Assert.True(viewport.SelectObject(childA.Id, extend: true));
        Assert.Equal([rootB.Id], viewport.SelectedRootIds);
        Assert.Equal(rootB.Id, viewport.SelectedObjectId);
        Assert.True(viewport.HasSelectedObject);

        viewport.ClearSelection();
        Assert.Empty(viewport.SelectedRootIds);
        Assert.Null(viewport.SelectedObjectId);
        Assert.False(viewport.HasSelectedObject);

        Assert.False(viewport.SelectObject(Guid.NewGuid(), extend: true));
    }

    [Fact]
    public void SelectingAnAttachmentStopsAtTheAttachedRoot()
    {
        var scene = new WorldScene();
        var avatar = CreateObject(100, 0) with { Shape = WorldPrimitiveShape.Avatar };
        var attachmentRoot = CreateObject(1, 100) with { AttachmentPoint = 34 };
        var attachmentChild = CreateObject(2, 1);
        scene.AddOrUpdate(avatar);
        scene.AddOrUpdate(attachmentRoot);
        scene.AddOrUpdate(attachmentChild);
        var viewport = new WorldViewport { Scene = scene };

        Assert.True(viewport.SelectObject(attachmentChild.Id));
        // The avatar is the parent, not part of the attachment linkset.
        Assert.Equal([attachmentRoot.Id], viewport.SelectedRootIds);
    }

    [Fact]
    public void EditLinkedPartsSelectsIndividualPrimsAndDoesNotExpandTheFamily()
    {
        var scene = new WorldScene();
        var root = CreateObject(1, 0);
        var child = CreateObject(2, 1);
        var sibling = CreateObject(3, 1);
        scene.AddOrUpdate(root);
        scene.AddOrUpdate(child);
        scene.AddOrUpdate(sibling);
        var viewport = new WorldViewport { Scene = scene, EditLinkedParts = true };

        // The clicked child is the selection; the root and sibling stay unselected.
        Assert.True(viewport.SelectObject(child.Id));
        Assert.Equal([child.Id], viewport.SelectedRootIds);
        Assert.Equal(child.Id, viewport.SelectedObjectId);
        // The silhouette family is the exact part, not its linkset.
        Assert.Equal([child.Id], viewport.SelectionFamilyIds);

        // Shift-click adds another individual part.
        Assert.True(viewport.SelectObject(sibling.Id, extend: true));
        Assert.Equal([sibling.Id, child.Id], viewport.SelectedRootIds);
        Assert.Equal(new[] { child.Id, sibling.Id }.Order().ToArray(), viewport.SelectionFamilyIds.Order().ToArray());

        // Taken out and added again, a part is the last selected one.
        Assert.True(viewport.SelectObject(child.Id, extend: true));
        Assert.True(viewport.SelectObject(child.Id, extend: true));
        Assert.Equal([child.Id, sibling.Id], viewport.SelectedRootIds);
        Assert.True(viewport.SelectObject(sibling.Id, extend: true));
        Assert.True(viewport.SelectObject(sibling.Id, extend: true));

        // Toggling the tool clears the selection so the root/part topology can never mix.
        viewport.EditLinkedParts = false;
        Assert.Empty(viewport.SelectedRootIds);
        Assert.Empty(viewport.SelectionFamilyIds);
    }

    [Fact]
    public void FaceSelectionTracksTextureEntriesAndTargetsTheExactPrim()
    {
        var scene = new WorldScene();
        var root = CreateObject(1, 0);
        var child = CreateObject(2, 1);
        var avatar = CreateObject(9, 0) with { Shape = WorldPrimitiveShape.Avatar };
        scene.AddOrUpdate(root);
        scene.AddOrUpdate(child);
        scene.AddOrUpdate(avatar);
        var viewport = new WorldViewport { Scene = scene, FaceSelectionEnabled = true };

        // LLToolFace selects the clicked prim, not its linkset root or family.
        Assert.True(viewport.SelectFace(child.Id, 3));
        Assert.Equal([child.Id], viewport.SelectedRootIds);
        Assert.Equal([child.Id], viewport.SelectionFamilyIds);
        Assert.Equal(new WorldFaceSelection(child.Id, 3), Assert.Single(viewport.SelectedFaces));

        // Shift adds another face on the same prim, then toggles it back off.
        Assert.True(viewport.SelectFace(child.Id, 4, extend: true));
        Assert.Equal(2, viewport.SelectedFaceCount);
        Assert.True(viewport.SelectFace(child.Id, 4, extend: true));
        Assert.Equal(1, viewport.SelectedFaceCount);
        Assert.Equal([child.Id], viewport.SelectedRootIds);

        // Plain selection replaces the face set.
        Assert.True(viewport.SelectFace(child.Id, 0));
        Assert.Equal(new WorldFaceSelection(child.Id, 0), Assert.Single(viewport.SelectedFaces));

        // Leaving the tool clears the TE-level selection but keeps the object selection.
        viewport.FaceSelectionEnabled = false;
        Assert.Empty(viewport.SelectedFaces);
        Assert.True(viewport.HasSelectedObject);

        // Avatars are never face-selectable.
        Assert.False(viewport.SelectFace(avatar.Id, 0));
        Assert.False(viewport.SelectFace(Guid.NewGuid(), 0));
        Assert.False(viewport.SelectFace(child.Id, -1));
    }

    [Fact]
    public void ClearingTheObjectSelectionAlsoClearsTheSelectedFaces()
    {
        var scene = new WorldScene();
        var prim = CreateObject(1, 0);
        scene.AddOrUpdate(prim);
        var viewport = new WorldViewport { Scene = scene };

        Assert.True(viewport.SelectFace(prim.Id, 2));
        Assert.True(viewport.HasSelectedObject);

        viewport.ClearSelection();
        Assert.Empty(viewport.SelectedFaces);
        Assert.False(viewport.HasSelectedObject);
    }

    [Fact]
    public void SelectNextPartStepsThroughTheLinksetInRootFirstOrder()
    {
        var scene = new WorldScene();
        var root = CreateObject(1, 0);
        var child = CreateObject(2, 1);
        var sibling = CreateObject(3, 1);
        scene.AddOrUpdate(sibling);
        scene.AddOrUpdate(root);
        scene.AddOrUpdate(child);
        var viewport = new WorldViewport { Scene = scene };

        // Tools.EnableSelectNextPart: nothing to do outside linked-part or face editing.
        Assert.True(viewport.SelectObject(child.Id));
        Assert.False(viewport.CanSelectNextPart);
        Assert.False(viewport.SelectNextPart(WorldSelectNextPartMode.Next));

        viewport.EditLinkedParts = true;
        Assert.True(viewport.SelectObject(child.Id));
        Assert.True(viewport.CanSelectNextPart);
        Assert.True(viewport.SelectNextPart(WorldSelectNextPartMode.Next));
        Assert.Equal([sibling.Id], viewport.SelectedRootIds);
        // Past the last child the walk wraps to the root.
        Assert.True(viewport.SelectNextPart(WorldSelectNextPartMode.Next));
        Assert.Equal([root.Id], viewport.SelectedRootIds);
        Assert.True(viewport.SelectNextPart(WorldSelectNextPartMode.Previous));
        Assert.Equal([sibling.Id], viewport.SelectedRootIds);

        // Include adds the next unselected part instead of replacing the selection.
        Assert.True(viewport.SelectNextPart(WorldSelectNextPartMode.IncludeNext));
        Assert.Equal([root.Id, sibling.Id], viewport.SelectedRootIds);
        Assert.True(viewport.SelectNextPart(WorldSelectNextPartMode.IncludeNext));
        Assert.Equal(3, viewport.SelectedRootCount);

        // A plain step from a multiple selection collapses to its first selected part in link order.
        Assert.True(viewport.SelectNextPart(WorldSelectNextPartMode.Next));
        Assert.Equal([root.Id], viewport.SelectedRootIds);
    }

    [Fact]
    public void SelectionFiltersFollowCanSelectObject()
    {
        const ulong Here = 1;
        const ulong Neighbour = 2;
        var mineMovable = CreateObject(1, 0) with { Flags = ObjectFlags.OwnedByYou | ObjectFlags.CanMove, RegionHandle = Here };
        var theirsMovable = CreateObject(2, 0) with { Flags = ObjectFlags.CanMove, RegionHandle = Here };
        var mineLocked = CreateObject(3, 0) with { Flags = ObjectFlags.OwnedByYou, RegionHandle = Here };
        var navmeshNeighbour = CreateObject(4, 0) with { Flags = ObjectFlags.OwnedByYou | ObjectFlags.CanMove | ObjectFlags.AffectsNavigation, RegionHandle = Neighbour };
        var navmeshHere = navmeshNeighbour with { Id = Guid.NewGuid(), RegionHandle = Here };
        var viewport = new WorldViewport { ActiveRegionHandle = Here };

        // Defaults (both off) select everything.
        Assert.True(viewport.SelectInvisibleObjects);
        Assert.True(viewport.RectangleSelectInclusive);
        Assert.False(viewport.SelectReflectionProbes);
        Assert.All(new[] { mineMovable, theirsMovable, mineLocked, navmeshNeighbour }, o => Assert.True(viewport.PassesSelectionFilters(o)));

        viewport.SelectOwnedOnly = true;
        Assert.True(viewport.PassesSelectionFilters(mineMovable));
        Assert.False(viewport.PassesSelectionFilters(theirsMovable));

        viewport.SelectOwnedOnly = false;
        viewport.SelectMovableOnly = true;
        Assert.True(viewport.PassesSelectionFilters(theirsMovable));
        Assert.False(viewport.PassesSelectionFilters(mineLocked));
        // isPermanentEnforced: navmesh-permanent objects are immovable only outside the agent's region.
        Assert.False(viewport.PassesSelectionFilters(navmeshNeighbour));
        Assert.True(viewport.PassesSelectionFilters(navmeshHere));

        viewport.SelectMovableOnly = false;
        viewport.SelectLockedOnly = true;
        Assert.True(viewport.PassesSelectionFilters(mineLocked));
        Assert.False(viewport.PassesSelectionFilters(mineMovable));

        viewport.SelectLockedOnly = false;
        viewport.SelectCopyableOnly = true;
        Assert.False(viewport.PassesSelectionFilters(mineMovable));
        Assert.True(viewport.PassesSelectionFilters(mineMovable with { Flags = mineMovable.Flags | ObjectFlags.CanCopy }));
    }

    [Fact]
    public void SelectNextPartWalksFacesBeforeMovingToTheNextPart()
    {
        // Boxes: six faces each (the volume's face count wins over the decoded material list).
        var scene = new WorldScene();
        var root = CreateObject(1, 0) with { FaceMaterials = Faces(45) };
        var child = CreateObject(2, 1);
        scene.AddOrUpdate(root);
        scene.AddOrUpdate(child);
        var viewport = new WorldViewport { Scene = scene, EditLinkedParts = true, FaceSelectionEnabled = true };

        Assert.True(viewport.SelectFace(child.Id, 4));
        Assert.True(viewport.SelectNextPart(WorldSelectNextPartMode.Next));
        Assert.Equal(new WorldFaceSelection(child.Id, 5), Assert.Single(viewport.SelectedFaces));
        // The last face moves to the next part's first face (wrapping to the root).
        Assert.True(viewport.SelectNextPart(WorldSelectNextPartMode.Next));
        Assert.Equal(new WorldFaceSelection(root.Id, 0), Assert.Single(viewport.SelectedFaces));
        // Backward from a first face lands on the previous part's last face.
        Assert.True(viewport.SelectNextPart(WorldSelectNextPartMode.Previous));
        Assert.Equal(new WorldFaceSelection(child.Id, 5), Assert.Single(viewport.SelectedFaces));
        // Include keeps the faces already selected.
        Assert.True(viewport.SelectNextPart(WorldSelectNextPartMode.IncludePrevious));
        Assert.Equal(
            new[] { new WorldFaceSelection(child.Id, 4), new WorldFaceSelection(child.Id, 5) },
            viewport.SelectedFaces);

        // Without linked parts the faces wrap on the same prim, at its real face count rather than the 45 decoded.
        viewport.EditLinkedParts = false;
        Assert.True(viewport.SelectFace(root.Id, 5));
        Assert.True(viewport.SelectNextPart(WorldSelectNextPartMode.Next));
        Assert.Equal(new WorldFaceSelection(root.Id, 0), Assert.Single(viewport.SelectedFaces));

        // A known simulator TE count (ObjectProperties) wins over the volume.
        viewport.FaceCountResolver = id => id == root.Id ? 2 : 0;
        Assert.True(viewport.SelectFace(root.Id, 1));
        Assert.True(viewport.SelectNextPart(WorldSelectNextPartMode.Next));
        Assert.Equal(new WorldFaceSelection(root.Id, 0), Assert.Single(viewport.SelectedFaces));
    }

    private static WorldSurfaceMaterial[] Faces(int count) =>
        Enumerable.Range(0, count).Select(_ => new WorldSurfaceMaterial()).ToArray();

    private static WorldSceneObject CreateObject(uint localId, uint parentLocalId)
    {
        return new WorldSceneObject(
            Guid.NewGuid(),
            localId,
            parentLocalId,
            new System.Numerics.Vector3(localId * 4, parentLocalId * 4, 20),
            System.Numerics.Quaternion.Identity,
            System.Numerics.Vector3.One,
            WorldPrimitiveShape.Box,
            System.Numerics.Vector4.One);
    }

    [Fact]
    public void LeftPressDoesNotRaiseTheContextRequest()
    {
        var viewport = new WorldViewport();
        var requests = new List<WorldViewport.WorldObjectContextRequest>();
        viewport.ObjectContextRequested += (_, request) => requests.Add(request);

        viewport.InjectPointerPressed(10, 10, "left");
        viewport.InjectPointerReleased();

        Assert.Empty(requests);
    }

    [Theory]
    // A typed action on the clicked part wins over the linkset root.
    [InlineData(ObjectClickAction.Sit, ObjectClickAction.Pay, ObjectClickAction.Sit)]
    // An untouched part inherits the root's action.
    [InlineData(ObjectClickAction.Touch, ObjectClickAction.Sit, ObjectClickAction.Sit)]
    [InlineData(ObjectClickAction.Touch, ObjectClickAction.Pay, ObjectClickAction.Pay)]
    // A disabled root disables the linkset unless the part defines its own action.
    [InlineData(ObjectClickAction.Touch, ObjectClickAction.Disabled, ObjectClickAction.Touch)]
    [InlineData(ObjectClickAction.Zoom, ObjectClickAction.Disabled, ObjectClickAction.Zoom)]
    // Nothing set on either: plain touch.
    [InlineData(ObjectClickAction.Touch, ObjectClickAction.Touch, ObjectClickAction.Touch)]
    public void ClickActionsResolveLikeFinalClickAction(
        ObjectClickAction objectAction,
        ObjectClickAction parentAction,
        ObjectClickAction expected)
    {
        Assert.Equal(expected, WorldViewport.ResolveClickAction(objectAction, parentAction));
    }

    // Lives here because every test that constructs a WorldViewport must be in this class: the first thread to
    // touch Avalonia's dispatcher becomes its UI thread, and a viewport built by another test class on another
    // thread made the EnsureUiThread checks above fail whenever that class ran first.
    [Fact]
    public void RebuildCadencesStretchOnlyInLiteMode()
    {
        var viewport = new WorldViewport();
        Assert.Equal(1.0, viewport.LiteCadence);

        viewport.LiteMode = true;
        Assert.Equal(2.5, viewport.LiteCadence);

        viewport.LiteCadenceScale = 100;
        Assert.Equal(8.0, viewport.LiteCadence);
        viewport.LiteCadenceScale = 0;
        Assert.Equal(1.0, viewport.LiteCadence);
        viewport.LiteCadenceScale = double.NaN;
        Assert.Equal(2.5, viewport.LiteCadence);

        viewport.LiteMode = false;
        Assert.Equal(1.0, viewport.LiteCadence);
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(0, 30, 30)]
    [InlineData(60, 30, 30)]
    [InlineData(20, 30, 20)]
    [InlineData(60, 0, 60)]
    public void TheLowerFrameLimitCounts(int maximum, int own, int expected)
    {
        Assert.Equal(expected, WorldViewport.SelectFrameRateCap(maximum, own));
    }

    [Theory]
    [InlineData(true, 30, false, 2.0, true)]
    [InlineData(true, 30, false, 0.5, false)]
    [InlineData(true, 30, true, 2.0, false)]
    [InlineData(true, 0, false, 2.0, false)]
    [InlineData(false, 30, false, 2.0, false)]
    public void FramesRestOnlyInUltraLiteWithAStandingCamera(bool ultraLite, int rate, bool recording, double seconds, bool rests)
    {
        Assert.Equal(rests, WorldViewport.SelectFramesRest(ultraLite, rate, recording, seconds));
    }

    [Fact]
    public void UltraLiteDrawsTheWorldInTurnsAndGoesBackToTheLiteBudgets()
    {
        var viewport = new WorldViewport { LiteMode = true };
        var lite = (viewport.LiteAvatarPixels, viewport.LitePixelCull);
        Assert.False(viewport.WorldLayerEnabled);

        viewport.UltraLite = true;
        Assert.True(viewport.WorldLayerEnabled);
        Assert.True(viewport.LiteAvatarPixels > lite.LiteAvatarPixels);

        viewport.UltraLite = false;
        Assert.False(viewport.WorldLayerEnabled);
        Assert.Equal(lite, (viewport.LiteAvatarPixels, viewport.LitePixelCull));

        // The bindings may set the two in either order; without lite mode nothing of it applies
        viewport.LiteMode = false;
        viewport.UltraLite = true;
        Assert.Equal(0f, viewport.LiteAvatarPixels);
        viewport.LiteMode = true;
        Assert.True(viewport.LiteAvatarPixels > lite.LiteAvatarPixels);
    }

    [Fact]
    public void LiteDetailShortensTheDrawDistanceAndRaisesTheSmallObjectCull()
    {
        Assert.Equal((64f, 3f), WorldViewport.ApplyLiteDetail(1f, 64f, 3f));
        Assert.Equal((64f, 3f), WorldViewport.ApplyLiteDetail(float.NaN, 64f, 3f));

        var (halfDistance, halfCull) = WorldViewport.ApplyLiteDetail(0.5f, 64f, 3f);
        Assert.Equal(48f, halfDistance, 3);
        Assert.Equal(8f, halfCull, 3);

        var (minimumDistance, minimumCull) = WorldViewport.ApplyLiteDetail(0f, 64f, 3f);
        Assert.Equal(64f * WorldViewport.LiteDetailMinimumDistanceScale, minimumDistance, 3);
        Assert.Equal(WorldViewport.LiteDetailMaximumPixelCull, minimumCull, 3);

        // Never below the cull the tier already had.
        Assert.Equal(20f, WorldViewport.ApplyLiteDetail(0.9f, 64f, 20f).MinimumPixelRadius);
        Assert.Equal(WorldViewport.ApplyLiteDetail(0f, 64f, 3f), WorldViewport.ApplyLiteDetail(-2f, 64f, 3f));
    }

    [Fact]
    public void LiteModeBuildsANarrowerRingAndRecentresItSooner()
    {
        Assert.Equal(48f, WorldViewport.SelectStaticBuildMargin(liteMode: false, liteMargin: 16f));
        Assert.Equal(16f, WorldViewport.SelectStaticBuildMargin(liteMode: true, liteMargin: 16f));
        Assert.Equal(48f, WorldViewport.SelectStaticRebuildTravel(liteMode: false, margin: 48f));
        // The camera must not reach unbuilt ground while the rebuild runs.
        Assert.True(WorldViewport.SelectStaticRebuildTravel(liteMode: true, margin: 16f) < 16f);
    }

    [Fact]
    public void LiteModeRefreshesFlexiblePrimsTwentyTimesASecond()
    {
        Assert.True(WorldViewport.IsFlexiblePatchDue(liteMode: false, secondsSinceLastPatch: 0.001));
        Assert.False(WorldViewport.IsFlexiblePatchDue(liteMode: true, secondsSinceLastPatch: 0.017));
        Assert.False(WorldViewport.IsFlexiblePatchDue(liteMode: true, secondsSinceLastPatch: 0.034));
        Assert.True(WorldViewport.IsFlexiblePatchDue(liteMode: true, secondsSinceLastPatch: 0.051));
    }

    [Theory]
    [InlineData(16.7f, 14.0, true)]   // on time at 60 Hz
    [InlineData(33.3f, 6.0, true)]    // a 30 frames a second cap: the interval is the cap's wait, the work is short
    [InlineData(33.3f, 28.0, false)]  // the same interval from a frame that really took that long
    [InlineData(40f, 0.0, false)]     // no render time known yet
    [InlineData(0f, 0.0, true)]       // first frame
    public void OptionalUploadWorkRunsWhenTheFramesOwnWorkLeftRoom(float interval, double render, bool expected)
    {
        Assert.Equal(expected, WorldViewport.HasRoomForOptionalUploads(interval, render));
    }

    [Fact]
    public void LiteModeHoldsAWorldTextureUntilItIsDrawnOrTheFrameHasRoom()
    {
        Assert.True(WorldViewport.IsHeldUploadDue(drawnLately: true, idleAndOnTime: false));
        Assert.True(WorldViewport.IsHeldUploadDue(drawnLately: false, idleAndOnTime: true));
        Assert.False(WorldViewport.IsHeldUploadDue(drawnLately: false, idleAndOnTime: false));
        // One refresh at 60 Hz with some slack is on time; a missed refresh is not.
        Assert.InRange(WorldViewport.LiteHeldUploadFrameMilliseconds, 16.7f, 33f);
    }

    [Fact]
    public void HeldTexturesKeepTheirPixelsUnlessMemoryIsShort()
    {
        Assert.Equal(double.PositiveInfinity, WorldViewport.HeldPayloadSeconds(LibFopSLop.Avalonia.Services.MemoryPressure.Normal));
        Assert.True(WorldViewport.HeldPayloadSeconds(LibFopSLop.Avalonia.Services.MemoryPressure.Critical)
            < WorldViewport.HeldPayloadSeconds(LibFopSLop.Avalonia.Services.MemoryPressure.Elevated));
    }

    [Fact]
    public void TheGapBetweenTwoRenderCallbacksSplitsIntoPresentBusyAndIdle()
    {
        var ms = System.Diagnostics.Stopwatch.Frequency / 1000;
        // Callback ended at 100 ms, the first job ran at 103, the queue emptied at 108, the next callback began at 120.
        var (present, busy, idle) = WorldViewport.SplitFrameGap(100 * ms, 103 * ms, 108 * ms, 120 * ms);
        Assert.Equal(3f, present, 2);
        Assert.Equal(5f, busy, 2);
        Assert.Equal(12f, idle, 2);

        // The queue never emptied: busy to the end. No job at all: the toolkit ran straight into the next frame.
        (present, busy, idle) = WorldViewport.SplitFrameGap(100 * ms, 103 * ms, 0, 120 * ms);
        Assert.Equal((3f, 17f, 0f), (MathF.Round(present), MathF.Round(busy), MathF.Round(idle)));
        (present, busy, idle) = WorldViewport.SplitFrameGap(100 * ms, 0, 0, 120 * ms);
        Assert.Equal((20f, 0f, 0f), (MathF.Round(present), MathF.Round(busy), MathF.Round(idle)));

        // A marker left over from an earlier gap, or no previous callback, is ignored.
        (present, busy, idle) = WorldViewport.SplitFrameGap(100 * ms, 90 * ms, 95 * ms, 120 * ms);
        Assert.Equal((20f, 0f, 0f), (MathF.Round(present), MathF.Round(busy), MathF.Round(idle)));
        Assert.Equal((0f, 0f, 0f), WorldViewport.SplitFrameGap(0, 0, 0, 120 * ms));
    }

    [Fact]
    public void LiteModeBuildsRemoteAvatarsOnlyJustPastTheDrawDistance()
    {
        // The avatar builds add their own 32 m: 64 m selects out to 96 m, lite out to 72 m.
        Assert.Equal(64f, WorldViewport.SelectAvatarDrawDistance(liteMode: false, 64f));
        Assert.Equal(
            64f + WorldViewport.LiteAvatarMargin,
            WorldViewport.SelectAvatarDrawDistance(liteMode: true, 64f) + WorldAvatarLodSelector.DrawDistanceMargin);
        Assert.Equal(0f, WorldViewport.SelectAvatarDrawDistance(liteMode: true, 10f));
    }

    [Fact]
    public void LiteModeBuildsWornDynamicAttachmentsOnlyForAvatarsDrawnWithTheirOwnGeometry()
    {
        var self = Guid.NewGuid();
        var full = Guid.NewGuid();
        var card = Guid.NewGuid();
        var drawn = new HashSet<Guid>();

        // The built overlay holds a full avatar and a card; avatars beyond it (proxies) are not listed at all.
        WorldViewport.SelectWornDynamicAvatars(self, [full, card], new HashSet<Guid> { card }, drawn);
        Assert.Equal(new HashSet<Guid> { self, full }, drawn);

        drawn.Clear();
        WorldViewport.SelectWornDynamicAvatars(Guid.Empty, null, new HashSet<Guid>(), drawn);
        Assert.Empty(drawn);
    }

    [Fact]
    public void TheDynamicMeshFloorStretchesWithTheLiteCadence()
    {
        // The usual floor: three build times, between 0.1 and 2 s.
        Assert.Equal(0.1, WorldViewport.SelectDynamicRebuildFloor(0.01, 1.0), 6);
        Assert.Equal(0.3, WorldViewport.SelectDynamicRebuildFloor(0.1, 1.0), 6);
        Assert.Equal(2.0, WorldViewport.SelectDynamicRebuildFloor(5.0, 1.0), 6);
        Assert.Equal(0.1, WorldViewport.SelectDynamicRebuildFloor(0.01, double.NaN), 6);

        // Lite: never more than twice a second at the default scale, however quick the build.
        Assert.Equal(0.5, WorldViewport.SelectDynamicRebuildFloor(0.01, 2.5), 6);
        Assert.Equal(0.75, WorldViewport.SelectDynamicRebuildFloor(0.1, 2.5), 6);
        Assert.Equal(5.0, WorldViewport.SelectDynamicRebuildFloor(5.0, 2.5), 6);
    }

    [Fact]
    public void OnlyAStreamOfStaticChangesCountsAsChurn()
    {
        // Seen while the previous build ran, or inside the usual wait after it.
        Assert.True(WorldViewport.IsStaticChurn(-0.2, structureChanged: true, stationaryInterval: 1.0));
        Assert.True(WorldViewport.IsStaticChurn(0.4, structureChanged: true, stationaryInterval: 1.0));
        // A change after a quiet spell builds at once.
        Assert.False(WorldViewport.IsStaticChurn(5.0, structureChanged: true, stationaryInterval: 1.0));
        Assert.False(WorldViewport.IsStaticChurn(0.4, structureChanged: false, stationaryInterval: 1.0));
    }

    [Fact]
    public void LiteDetailScalesAvatarBudgetsAndLeavesNoLimitAlone()
    {
        Assert.Equal(200_000, WorldViewport.ApplyLiteDetailToBudget(1f, 200_000));
        Assert.Equal(125_000, WorldViewport.ApplyLiteDetailToBudget(0.5f, 200_000));
        Assert.Equal(50_000, WorldViewport.ApplyLiteDetailToBudget(0f, 200_000));
        Assert.Equal(0, WorldViewport.ApplyLiteDetailToBudget(0f, 0));
        Assert.Equal(1, WorldViewport.ApplyLiteDetailToBudget(0f, 2));
    }

    [Fact]
    public void LiteDetailIsFullOutsideLiteModeAndFollowsAnOverrideInIt()
    {
        var viewport = new WorldViewport { LiteDetailOverride = 0.25f };
        Assert.Equal(1f, viewport.EffectiveLiteDetail);

        viewport.LiteMode = true;
        Assert.Equal(0.25f, viewport.EffectiveLiteDetail);

        viewport.LiteDetailOverride = -1f;
        Assert.Equal(1f, viewport.EffectiveLiteDetail);
        viewport.LiteDetailOverride = 7f;
        Assert.Equal(1f, viewport.EffectiveLiteDetail);
    }
}
