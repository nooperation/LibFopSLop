using System.Numerics;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldParcelPropertyLinesTests
{
    private const int Edge = WorldParcelPropertyLines.CellsPerEdge;

    private static byte[] EmptyCells()
    {
        return new byte[Edge * Edge];
    }

    [Fact]
    public void EmptyOrPublicCellsProduceNoGeometry()
    {
        Assert.True(WorldParcelPropertyLines.Build(EmptyCells(), (_, _) => 20f, 0f).IsEmpty);

        // A boundary flag on public land does not make the cell draw: the official loop switches on
        // the ownership color and skips PARCEL_PUBLIC.
        var cells = EmptyCells();
        cells[(10 * Edge) + 10] = 0x40 | 0x80;
        Assert.True(WorldParcelPropertyLines.Build(cells, (_, _) => 20f, 0f).IsEmpty);
    }

    [Fact]
    public void WestAndSouthFlagsBuildOneRibbonPerEdgeInTheOwnershipColor()
    {
        var cells = EmptyCells();
        cells[(10 * Edge) + 10] = (byte)((byte)ParcelOwnershipCell.Self | 0x40 | 0x80);

        var geometry = WorldParcelPropertyLines.Build(cells, (_, _) => 20f, 0f);

        Assert.False(geometry.IsEmpty);
        var group = Assert.Single(geometry.Groups);
        Assert.Equal(WorldParcelPropertyLines.SelfColor, group.Color);
        // Five samples per 4 m edge -> 10 vertices and 8 triangles (24 indices); two edges.
        Assert.Equal(48, group.IndexCount);
        Assert.Equal(20, geometry.VertexCount);

        // The ribbon hugs the terrain height and stays inside the cell's west/south border.
        var first = SecondLifeCoordinates.ToSecondLifePosition(
            new Vector3(geometry.Positions[0], geometry.Positions[1], geometry.Positions[2]));
        Assert.InRange(first.X, 40f, 44f);
        Assert.InRange(first.Y, 40f, 44f);
        Assert.Equal(20f, first.Z, 3);
    }

    [Fact]
    public void EastAndNorthEdgesComeFromTheNeighbourFlags()
    {
        var cells = EmptyCells();
        cells[(10 * Edge) + 10] = (byte)ParcelOwnershipCell.Self;
        // LLViewerParcelOverlay::updatePropertyLines draws this cell's east edge when the cell to the
        // right has PARCEL_WEST_LINE and its north edge when the cell above has PARCEL_SOUTH_LINE.
        cells[(10 * Edge) + 11] = 0x40;
        cells[(11 * Edge) + 10] = 0x80;

        var geometry = WorldParcelPropertyLines.Build(cells, (_, _) => 20f, 0f);

        var group = Assert.Single(geometry.Groups);
        Assert.Equal(WorldParcelPropertyLines.SelfColor, group.Color);
        Assert.Equal(48, group.IndexCount);
    }

    [Fact]
    public void OwnershipBlocksProduceSeparateColorGroups()
    {
        var cells = EmptyCells();
        cells[(10 * Edge) + 10] = (byte)((byte)ParcelOwnershipCell.Self | 0x40 | 0x80);
        cells[(20 * Edge) + 20] = (byte)((byte)ParcelOwnershipCell.Group | 0x40 | 0x80);
        cells[(30 * Edge) + 30] = (byte)((byte)ParcelOwnershipCell.ForSale | 0x40 | 0x80);
        cells[(40 * Edge) + 40] = (byte)((byte)ParcelOwnershipCell.Auction | 0x40 | 0x80);
        cells[(50 * Edge) + 50] = (byte)((byte)ParcelOwnershipCell.Owned | 0x40 | 0x80);

        var geometry = WorldParcelPropertyLines.Build(cells, (_, _) => 20f, 0f);

        Assert.Equal(5, geometry.Groups.Count);
        Assert.Contains(geometry.Groups, group => group.Color == WorldParcelPropertyLines.SelfColor);
        Assert.Contains(geometry.Groups, group => group.Color == WorldParcelPropertyLines.GroupColor);
        Assert.Contains(geometry.Groups, group => group.Color == WorldParcelPropertyLines.ForSaleColor);
        Assert.Contains(geometry.Groups, group => group.Color == WorldParcelPropertyLines.AuctionColor);
        Assert.Contains(geometry.Groups, group => group.Color == WorldParcelPropertyLines.OtherColor);
        Assert.All(geometry.Groups, group => Assert.Equal(48, group.IndexCount));
    }

    [Fact]
    public void BelowWaterPointsAreLiftedToTheSurface()
    {
        var cells = EmptyCells();
        cells[(10 * Edge) + 10] = (byte)((byte)ParcelOwnershipCell.Self | 0x40 | 0x80);

        var geometry = WorldParcelPropertyLines.Build(cells, (_, _) => 2f, waterHeight: 20f);

        Assert.False(geometry.IsEmpty);
        for (var index = 0; index < geometry.VertexCount; index++)
        {
            var position = SecondLifeCoordinates.ToSecondLifePosition(
                new Vector3(
                    geometry.Positions[index * 3],
                    geometry.Positions[index * 3 + 1],
                    geometry.Positions[index * 3 + 2]));
            Assert.Equal(20.01f, position.Z, 3);
        }
    }

    [Fact]
    public void MissingTerrainFallsBackToTheWaterSurface()
    {
        var cells = EmptyCells();
        cells[(10 * Edge) + 10] = (byte)((byte)ParcelOwnershipCell.Self | 0x40 | 0x80);

        var geometry = WorldParcelPropertyLines.Build(cells, (_, _) => null, waterHeight: 5f);

        Assert.False(geometry.IsEmpty);
        var first = SecondLifeCoordinates.ToSecondLifePosition(
            new Vector3(geometry.Positions[0], geometry.Positions[1], geometry.Positions[2]));
        Assert.Equal(5.01f, first.Z, 3);
    }

    [Fact]
    public void RibbonsFollowTheSampledTerrainHeight()
    {
        var cells = EmptyCells();
        cells[(10 * Edge) + 10] = (byte)((byte)ParcelOwnershipCell.Self | 0x40 | 0x80);

        // A slope that rises 1 m per metre along both axes.
        var geometry = WorldParcelPropertyLines.Build(cells, (x, y) => 10f + x + y, waterHeight: 0f);

        Assert.False(geometry.IsEmpty);
        var minimum = float.PositiveInfinity;
        var maximum = float.NegativeInfinity;
        for (var index = 0; index < geometry.VertexCount; index++)
        {
            var position = SecondLifeCoordinates.ToSecondLifePosition(
                new Vector3(
                    geometry.Positions[index * 3],
                    geometry.Positions[index * 3 + 1],
                    geometry.Positions[index * 3 + 2]));
            minimum = MathF.Min(minimum, position.Z);
            maximum = MathF.Max(maximum, position.Z);
        }

        // The west/south edges span 40..44 m; each edge's height samples rise by 4 m.
        Assert.InRange(maximum - minimum, 3.9f, 4.1f);
    }

    [Fact]
    public void OwnershipTextureUsesTheParcelPaletteAndTransparentPublicLand()
    {
        var cells = EmptyCells();
        cells[0] = (byte)ParcelOwnershipCell.Self;
        cells[1] = (byte)ParcelOwnershipCell.Group;
        cells[2] = (byte)ParcelOwnershipCell.ForSale;
        cells[3] = (byte)ParcelOwnershipCell.Owned;
        cells[4] = (byte)ParcelOwnershipCell.Auction;
        cells[5] = (byte)ParcelOwnershipCell.Available;

        var rgba = WorldParcelOwnershipTexture.Build(cells);

        Assert.Equal(WorldParcelOwnershipTexture.Size * WorldParcelOwnershipTexture.Size * 4, rgba.Length);
        Assert.Equal(new byte[] { 0, 255, 0, 102 }, rgba[..4]);
        Assert.Equal(new byte[] { 0, 184, 184, 102 }, rgba[4..8]);
        Assert.Equal(new byte[] { 255, 128, 0, 102 }, rgba[8..12]);
        Assert.Equal(new byte[] { 255, 0, 0, 102 }, rgba[12..16]);
        Assert.Equal(new byte[] { 128, 0, 255, 102 }, rgba[16..20]);
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, rgba[20..24]);
    }

    [Fact]
    public void SnapshotFactoryExposesCellsAndRevision()
    {
        var cells = EmptyCells();
        cells[(1 * Edge) + 1] = (byte)ParcelOwnershipCell.Self;
        var snapshot = ParcelOverlaySnapshot.FromCells(1234, cells, revision: 7, chunksReceived: 3);

        Assert.Equal(1234UL, snapshot.RegionHandle);
        Assert.Equal(7, snapshot.Revision);
        Assert.Equal(3, snapshot.ChunksReceived);
        Assert.False(snapshot.IsComplete);
        Assert.Equal((byte)ParcelOwnershipCell.Self, snapshot.Cells[(1 * Edge) + 1]);
        Assert.Equal(Edge, ParcelOverlaySnapshot.CellsPerEdge);
        Assert.Throws<ArgumentException>(() => ParcelOverlaySnapshot.FromCells(1, new byte[1]));
    }
}
