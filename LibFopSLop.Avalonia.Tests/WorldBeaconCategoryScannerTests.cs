using System.Numerics;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldBeaconCategoryScannerTests
{
    [Fact]
    public void PhysicalBeaconsIncludeRootsAndComposeChildPositions()
    {
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI * 0.5f);
        var root = Object(1, 0, new Vector3(1, 2, 3), ObjectFlags.Physics, rotation: rotation);
        var child = Object(2, 1, new Vector3(2, 0, 0), ObjectFlags.Physics);

        var beacons = WorldBeaconCategoryScanner.Scan(
            [root, child],
            Options(physical: true));

        Assert.Equal(2, beacons.Count);
        Assert.Contains(beacons, beacon => beacon.Position == new Vector3(1, 2, 3));
        Assert.Contains(beacons, beacon => beacon.ObjectId == root.Id);
        Assert.Contains(beacons, beacon => beacon.ObjectId == child.Id);
        // A 90-degree root rotation maps the child's +X local offset to +Y in region space.
        Assert.Contains(beacons, beacon => Vector3.Distance(beacon.Position, new Vector3(1, 4, 3)) < 0.0001f);
        Assert.All(beacons, beacon => Assert.Equal(new Vector4(0f, 1f, 0f, 0.5f), beacon.Color));
    }

    [Fact]
    public void ScriptedAndTouchBeaconsOnlyMarkRoots()
    {
        var root = Object(10, 0, new Vector3(5, 5, 5), ObjectFlags.Scripted | ObjectFlags.HandlesTouch);
        var child = Object(11, 10, new Vector3(1, 0, 0), ObjectFlags.Scripted | ObjectFlags.HandlesTouch);
        var scriptedOnly = Object(12, 0, new Vector3(6, 6, 6), ObjectFlags.Scripted);

        var scripted = WorldBeaconCategoryScanner.Scan([root, child, scriptedOnly], Options(scripted: true));
        Assert.Equal(2, scripted.Count);
        Assert.All(scripted, beacon => Assert.Equal(new Vector4(1f, 0f, 0f, 0.5f), beacon.Color));

        var touch = WorldBeaconCategoryScanner.Scan([root, child, scriptedOnly], Options(scriptedTouch: true));
        Assert.Single(touch);
        Assert.Equal(new Vector3(5, 5, 5), touch[0].Position);
    }

    [Fact]
    public void AvatarsAndWornAttachmentsAreSkipped()
    {
        var avatar = Object(20, 0, new Vector3(1, 1, 1), ObjectFlags.Physics, pcode: 47);
        var attachment = Object(21, 20, new Vector3(0, 0, 0), ObjectFlags.Physics, attachmentState: 96);
        var normal = Object(22, 0, new Vector3(2, 2, 2), ObjectFlags.Physics);

        var beacons = WorldBeaconCategoryScanner.Scan(
            [avatar, attachment, normal],
            Options(physical: true));

        Assert.Single(beacons);
        Assert.Equal(new Vector3(2, 2, 2), beacons[0].Position);
    }

    [Fact]
    public void MediaParticleAndSoundCategoriesUseSnapshotFlags()
    {
        var source = Object(30, 0, new Vector3(9, 8, 7)) with
        {
            MediaUrl = "https://example.invalid/media",
            ParticleSystem = new SimParticleSystem(),
            AttachedSoundId = Guid.NewGuid(),
        };

        var beacons = WorldBeaconCategoryScanner.Scan(
            [source],
            Options(sound: true, particles: true, media: true));

        Assert.Equal(3, beacons.Count);
        Assert.Contains(beacons, beacon => beacon.Color == new Vector4(1f, 1f, 1f, 0.5f));
        Assert.Contains(beacons, beacon => beacon.Color == new Vector4(0.5f, 0.5f, 1f, 0.5f));
        Assert.Contains(beacons, beacon => beacon.Color == new Vector4(1f, 1f, 0f, 0.5f));
        Assert.All(beacons, beacon => Assert.Equal(new Vector3(9, 8, 7), beacon.Position));
    }

    [Fact]
    public void AvatarParentsAndMissingParentsAreSkipped()
    {
        var avatar = Object(40, 0, new Vector3(1, 1, 1), pcode: 47);
        var wornChild = Object(41, 40, new Vector3(0, 0, 0), ObjectFlags.Physics);
        var orphan = Object(42, 99, new Vector3(2, 2, 2), ObjectFlags.Physics);

        var beacons = WorldBeaconCategoryScanner.Scan(
            [avatar, wornChild, orphan],
            Options(physical: true));

        Assert.Empty(beacons);
    }

    [Fact]
    public void DisabledOrEmptyCategorySetsProduceNoBeacons()
    {
        var physical = Object(50, 0, new Vector3(1, 2, 3), ObjectFlags.Physics);

        Assert.Empty(WorldBeaconCategoryScanner.Scan(
            [physical],
            Options(physical: true) with { Enabled = false }));
        Assert.Empty(WorldBeaconCategoryScanner.Scan(
            [physical],
            new WorldBeaconOptions(true, false, false, false, false, false, false, 1f)));
    }

    private static WorldBeaconOptions Options(
        bool physical = false,
        bool scripted = false,
        bool scriptedTouch = false,
        bool sound = false,
        bool particles = false,
        bool media = false)
    {
        return new WorldBeaconOptions(
            Enabled: true,
            physical,
            scripted,
            scriptedTouch,
            sound,
            particles,
            media,
            WidthPixels: 6f);
    }

    private static WorldObjectSnapshot Object(
        uint localId,
        uint parentLocalId,
        Vector3 position,
        ObjectFlags flags = ObjectFlags.None,
        byte? pcode = 9,
        byte? attachmentState = null,
        Quaternion? rotation = null)
    {
        return new WorldObjectSnapshot(
            Guid.NewGuid(),
            0,
            localId,
            parentLocalId,
            position,
            rotation ?? Quaternion.Identity,
            Vector3.One,
            flags,
            null)
        {
            Pcode = pcode,
            AttachmentState = attachmentState,
        };
    }
}
