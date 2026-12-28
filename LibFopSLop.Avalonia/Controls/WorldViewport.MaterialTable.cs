using System.Numerics;
using System.Runtime.InteropServices;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Lite mode: the opaque surfaces of the static cells in a few large draws. What differs from surface to surface (texture
    /// layer, placement of the texture, tint) comes from a table the vertex stage reads (<see cref="WorldMaterialTable"/>);
    /// the triangles of all surfaces with one texture array page and the same way of shading are copied into one index list.
    /// docs/viewer.md, "Lite mode", "Joined draws".
    /// </summary>
    public sealed partial class WorldViewport
    {
        private const int MostTableSurfaces = 1024;

        /// <summary>What the lite shading reads of a material beside the table; one draw has one of these.</summary>
        private readonly record struct TableSurface(
            bool IsMask,
            float AlphaCutoff,
            bool DoubleSided,
            bool IsUnlit,
            bool Fullbright,
            bool EmissiveMask,
            bool IsPbr,
            bool IsLegacyMaterial,
            bool IsLinear,
            Vector3 Emissive);

        private struct TableGroup
        {
            public uint Page;
            public int Surface;
            public Guid TextureId;
            public int IndexCount;
            public int IndexStart;
        }

        private sealed class CellMaterials(WorldMaterialTable table, int start, int count)
        {
            public const int Unknown = -1;
            public const int NotJoined = -2;

            public WorldMaterialTable Table { get; } = table;

            public int Start { get; } = start;

            public int Count => Materials.Length;

            /// <summary>What the table says at the moment, by the number of the material in the cell.</summary>
            public WorldSurfaceMaterial?[] Materials { get; } = new WorldSurfaceMaterial?[count];

            public WorldTextureAffine[] Coordinates { get; } = new WorldTextureAffine[count];

            public int[] Surfaces { get; } = new int[count];

            public int[] Layers { get; } = new int[count];
        }

        private readonly List<DeferredStaticDraw> _materialTableRest = [];
        private readonly List<TableGroup> _tableGroups = [];
        private readonly Dictionary<(uint Page, int Surface), int> _tableGroupLookup = [];
        private readonly Dictionary<TableSurface, int> _tableSurfaces = [];
        private readonly List<WorldDrawBatch> _tableSurfaceBatches = [];
        private WorldMaterialTable? _materialTable;
        private uint _materialTableTexture;
        private int _materialTableTextureRows;
        private uint _materialTableVertexArray;
        private uint _materialTableIndexBuffer;
        private long _materialTableIndexBytes;
        private bool _materialTableVertexArrayStale = true;
        private uint[] _materialTableIndices = [];
        private int[] _materialTableMembers = [];
        private bool _materialTableDraw;
        private Guid _materialTableTextureId;
        private long _joinedDraws;
        private long _joinedBatches;
        private long _notJoinedBatches;
        private double _joinedMilliseconds;
        private long _materialTableRowsSent;

        /// <summary>Diagnostics A/B (<c>liteMode joined=</c>, <c>LIBFOPSLOP_JOINED_DRAWS=0</c>): false draws every surface by itself.</summary>
        public bool JoinedDrawsEnabled { get; set; } = Environment.GetEnvironmentVariable("LIBFOPSLOP_JOINED_DRAWS") != "0";

        private bool UsesMaterialTable => JoinedDrawsEnabled
            && EffectiveLiteShading != 0
            && _worldProgramSupportsArrays
            && _staticArenaVertexBuffer != 0
            && _wireframeFrame == false
            && DebugUvChecker == false
            && _worldOverrideHandle == 0
            && _debugView == 0
            && _debugShadowEnabled == false
            && _debugTintPbr == false;

        private object DescribeMaterialTable() => new
        {
            enabled = JoinedDrawsEnabled,
            draws = _joinedDraws,
            batches = _joinedBatches,
            notJoined = _notJoinedBatches,
            staticOpaqueMilliseconds = Math.Round(_joinedMilliseconds, 1),
            materials = _materialTable?.Used ?? 0,
            rows = _materialTable?.Rows ?? 0,
            surfaces = _tableSurfaces.Count,
            rowsSent = _materialTableRowsSent,
        };

        /// <summary>Draws what can be joined and leaves the rest in <see cref="_materialTableRest"/>. Returns the number of draws.</summary>
        private int DrawWithMaterialTable(OpenGlApi api, ReadOnlySpan<DeferredStaticDraw> draws, bool mainView)
        {
            _materialTableRest.Clear();
            _tableGroups.Clear();
            _tableGroupLookup.Clear();
            if (_materialTableMembers.Length < draws.Length)
            {
                _materialTableMembers = new int[Math.Max(draws.Length, 1024)];
            }

            var groups = _materialTableMembers.AsSpan(0, draws.Length);
            var total = 0;
            for (var index = 0; index < draws.Length; index++)
            {
                ref readonly var draw = ref draws[index];
                groups[index] = FindTableGroup(draw);
                if (groups[index] < 0)
                {
                    _materialTableRest.Add(draw);
                    continue;
                }

                total += draw.Batch.IndexCount;
            }

            _joinedDraws += _tableGroups.Count;
            _joinedBatches += draws.Length - _materialTableRest.Count;
            _notJoinedBatches += _materialTableRest.Count;
            if (total == 0)
            {
                return 0;
            }

            GatherTableIndices(draws, groups, total);
            UploadTableIndices(api, total);
            UploadMaterialTable(api);
            if (mainView)
            {
                for (var index = 0; index < draws.Length; index++)
                {
                    if (groups[index] >= 0)
                    {
                        RecordDrawStat(0, draws[index].Batch, transparent: false);
                    }
                }
            }

            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            _materialTableDraw = true;
            foreach (var group in _tableGroups)
            {
                _materialTableTextureId = group.TextureId;
                DrawBatch(api, _tableSurfaceBatches[group.Surface], null, indexStartOverride: group.IndexStart, indexCountOverride: group.IndexCount);
            }

            _materialTableDraw = false;
            if (mainView)
            {
                _sceneDrawTicks += System.Diagnostics.Stopwatch.GetTimestamp() - started;
            }

            return _tableGroups.Count;
        }

        private int FindTableGroup(in DeferredStaticDraw draw)
        {
            var batch = draw.Batch;
            if (draw.Cell is not { InArena: true, ArenaReleased: false } cell
                || batch.TableCode == WorldMaterialTable.NoCode
                || batch.RenderShift != Vector3.Zero
                || TryGetBaseTexture(batch.Material.TextureId, out var texture) == false
                || texture.ArrayPage is not { } page
                || GetCellMaterials(cell) is not { } materials)
            {
                return -1;
            }

            var slot = WorldMaterialTable.Slot(batch.TableCode);
            if (ReferenceEquals(materials.Materials[slot], batch.Material) == false)
            {
                materials.Materials[slot] = batch.Material;
                materials.Coordinates[slot] = WorldTextureAffine.Of(batch.Material);
                materials.Surfaces[slot] = materials.Coordinates[slot].IsFinite ? FindTableSurface(batch) : CellMaterials.NotJoined;
                materials.Layers[slot] = CellMaterials.Unknown;
            }

            var surface = materials.Surfaces[slot];
            if (surface < 0)
            {
                return -1;
            }

            if (materials.Layers[slot] != texture.ArrayLayer)
            {
                materials.Layers[slot] = texture.ArrayLayer;
                _materialTable!.Write(materials.Start + slot, materials.Coordinates[slot], texture.ArrayLayer, batch.Material.Color);
            }

            texture.LastAccess = ++_textureAccessSequence;
            ref var index = ref CollectionsMarshal.GetValueRefOrAddDefault(_tableGroupLookup, (page.Handle, surface), out var exists);
            if (exists == false)
            {
                index = _tableGroups.Count;
                _tableGroups.Add(new TableGroup { Page = page.Handle, Surface = surface, TextureId = batch.Material.TextureId });
            }

            CollectionsMarshal.AsSpan(_tableGroups)[index].IndexCount += batch.IndexCount;
            return index;
        }

        private CellMaterials? GetCellMaterials(GpuStaticCell cell)
        {
            var table = _materialTable ??= new WorldMaterialTable();
            if (cell.TableMaterials is { } known && ReferenceEquals(known.Table, table))
            {
                if (known.Count == 0)
                {
                    return null;
                }

                // After a region crossing another cell may have had the number in between
                table.PointAt(cell.Layout.CellIndex, known.Start);
                return known;
            }

            var count = 0;
            foreach (var batch in cell.Batches)
            {
                if (batch.TableCode == WorldMaterialTable.NoCode)
                {
                    continue;
                }

                if (WorldMaterialTable.Cell(batch.TableCode) != cell.Layout.CellIndex)
                {
                    count = 0;
                    break;
                }

                count = Math.Max(count, WorldMaterialTable.Slot(batch.TableCode) + 1);
            }

            var start = count == 0 ? -1 : table.AddCell(cell.Layout.CellIndex, count);
            cell.TableMaterials = new CellMaterials(table, start, start < 0 ? 0 : count);
            return start < 0 ? null : cell.TableMaterials;
        }

        private void ForgetCellMaterials(GpuStaticCell cell)
        {
            if (cell.TableMaterials is { Count: > 0 } materials && ReferenceEquals(materials.Table, _materialTable))
            {
                materials.Table.RemoveCell(materials.Start, materials.Count);
            }

            cell.TableMaterials = null;
        }

        /// <summary>The number of the material's way of shading, or <see cref="CellMaterials.NotJoined"/>.</summary>
        private int FindTableSurface(WorldDrawBatch batch)
        {
            var material = batch.Material;
            if (batch.IsTerrain
                || material.IsWater
                || material.WaterExclusion
                || material.AlphaMode == WorldAlphaMode.Blend
                || material.TextureAnimation is not null
                || material.TextureCoordinateSet != 0
                || material.PbrEmissiveTextureId != Guid.Empty)
            {
                return CellMaterials.NotJoined;
            }

            var isMask = material.AlphaMode == WorldAlphaMode.Mask;
            var key = new TableSurface(
                isMask,
                isMask ? material.AlphaCutoff : 0f,
                material.DoubleSided,
                material.IsUnlit,
                material.Fullbright,
                material.EmissiveMask,
                material.PbrMaterialId != Guid.Empty || material.PbrMetallicRoughnessTextureId != Guid.Empty,
                material.LegacyMaterialId != Guid.Empty,
                material.ColorFactorsAreLinear,
                material.EmissiveColor);
            if (_tableSurfaces.TryGetValue(key, out var surface))
            {
                return surface;
            }

            if (_tableSurfaces.Count >= MostTableSurfaces)
            {
                return CellMaterials.NotJoined;
            }

            surface = _tableSurfaceBatches.Count;
            _tableSurfaces.Add(key, surface);
            _tableSurfaceBatches.Add(new WorldDrawBatch(
                0,
                0,
                new WorldSurfaceMaterial
                {
                    // Texture, placement and tint are the table's
                    TextureId = material.TextureId,
                    Color = Vector4.One,
                    FlipTextureV = false,
                    AlphaMode = material.AlphaMode,
                    AlphaCutoff = material.AlphaCutoff,
                    DoubleSided = key.DoubleSided,
                    IsUnlit = key.IsUnlit,
                    Fullbright = key.Fullbright,
                    EmissiveMask = key.EmissiveMask,
                    PbrMaterialId = key.IsPbr ? WorldSurfaceMaterial.DefaultTextureId : Guid.Empty,
                    LegacyMaterialId = key.IsLegacyMaterial ? WorldSurfaceMaterial.DefaultTextureId : Guid.Empty,
                    ColorFactorsAreLinear = key.IsLinear,
                    EmissiveColor = key.Emissive,
                },
                Vector3.Zero,
                false,
                Array.Empty<Guid>()));
            return surface;
        }

        private void GatherTableIndices(ReadOnlySpan<DeferredStaticDraw> draws, ReadOnlySpan<int> members, int total)
        {
            if (_materialTableIndices.Length < total)
            {
                _materialTableIndices = GC.AllocateUninitializedArray<uint>(Math.Max(total, _materialTableIndices.Length * 2));
            }

            var groups = CollectionsMarshal.AsSpan(_tableGroups);
            var start = 0;
            for (var index = 0; index < groups.Length; index++)
            {
                groups[index].IndexStart = start;
                start += groups[index].IndexCount;
                groups[index].IndexCount = 0;
            }

            for (var index = 0; index < draws.Length; index++)
            {
                if (members[index] < 0)
                {
                    continue;
                }

                var batch = draws[index].Batch;
                var cell = draws[index].Cell!;
                ref var group = ref groups[members[index]];
                WorldVolumeMeshBuilder.OffsetIndices(
                    cell.Layout.LocalIndices.AsSpan(checked((int)(batch.StartIndex - cell.ArenaIndexStart)), batch.IndexCount),
                    _materialTableIndices.AsSpan(group.IndexStart + group.IndexCount, batch.IndexCount),
                    (uint)cell.ArenaVertexStart);
                group.IndexCount += batch.IndexCount;
            }
        }

        private void UploadTableIndices(OpenGlApi api, int count)
        {
            if (_materialTableVertexArray == 0)
            {
                api.GenVertexArrays(1, out _materialTableVertexArray);
                api.GenBuffers(1, out _materialTableIndexBuffer);
                _materialTableIndexBytes = 0;
                _materialTableVertexArrayStale = true;
            }

            api.BindVertexArray(_materialTableVertexArray);
            if (_materialTableVertexArrayStale)
            {
                api.BindBuffer(OpenGlApi.ArrayBuffer, _staticArenaVertexBuffer);
                ConfigureStaticVertexAttributes(api);
                api.EnableVertexAttribArray(SkinWeightAttribute);
                api.VertexAttribPointer(
                    SkinWeightAttribute, 4, OpenGlApi.UnsignedByte, true, VertexStride, new IntPtr(WorldVertexPacker.MaterialCodeByteOffset));
                _materialTableVertexArrayStale = false;
            }

            api.BindBuffer(OpenGlApi.ElementArrayBuffer, _materialTableIndexBuffer);
            var bytes = (long)count * sizeof(uint);
            if (_materialTableIndexBytes < bytes)
            {
                _materialTableIndexBytes = Math.Max(bytes, Math.Max(256 * 1024, _materialTableIndexBytes * 2));
                api.BufferData(OpenGlApi.ElementArrayBuffer, new IntPtr(_materialTableIndexBytes), IntPtr.Zero, MeshBufferUsage);
            }

            var handle = GCHandle.Alloc(_materialTableIndices, GCHandleType.Pinned);
            try
            {
                api.BufferSubData(OpenGlApi.ElementArrayBuffer, IntPtr.Zero, new IntPtr(bytes), handle.AddrOfPinnedObject());
            }
            finally
            {
                handle.Free();
            }
        }

        /// <summary>Sends what changed in the table and binds it to the unit of the skin palettes.</summary>
        private void UploadMaterialTable(OpenGlApi api)
        {
            var table = _materialTable!;
            if (_materialTableTexture == 0)
            {
                api.GenTextures(1, out _materialTableTexture);
                _materialTableTextureRows = 0;
            }

            if (_boundMaterialTextureHandles[SkinPaletteTextureUnit] != _materialTableTexture)
            {
                if (_activeMaterialTextureUnit != SkinPaletteTextureUnit)
                {
                    api.ActiveTexture(OpenGlApi.Texture0 + (uint)SkinPaletteTextureUnit);
                    _activeMaterialTextureUnit = SkinPaletteTextureUnit;
                }

                api.BindTexture(OpenGlApi.Texture2D, _materialTableTexture);
                _boundMaterialTextureHandles[SkinPaletteTextureUnit] = _materialTableTexture;
            }

            if (_materialTableTextureRows != table.Rows || table.IsDirty)
            {
                SendMaterialTable(api, table);
            }

            if (_skinLocations.PaletteSizeRows != table.Rows)
            {
                api.Uniform2f(_skinLocations.PaletteSize, WorldSkinPalette.TexelsPerRow, table.Rows);
                _skinLocations.PaletteSizeRows = table.Rows;
            }
        }

        private void SendMaterialTable(OpenGlApi api, WorldMaterialTable table)
        {
            if (_activeMaterialTextureUnit != SkinPaletteTextureUnit)
            {
                api.ActiveTexture(OpenGlApi.Texture0 + (uint)SkinPaletteTextureUnit);
                _activeMaterialTextureUnit = SkinPaletteTextureUnit;
            }

            var data = GCHandle.Alloc(table.Data, GCHandleType.Pinned);
            try
            {
                if (_materialTableTextureRows != table.Rows)
                {
                    api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Nearest);
                    api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Nearest);
                    api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
                    api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
                    api.TexImage2D(
                        OpenGlApi.Texture2D, 0, OpenGlApi.Rgba32F, WorldSkinPalette.TexelsPerRow, table.Rows, 0, OpenGlApi.Rgba, OpenGlApi.Float, data.AddrOfPinnedObject());
                    _materialTableTextureRows = table.Rows;
                    while (table.TryTakeDirtyRows(0, out _, out _))
                    {
                    }
                }

                for (var from = 0; table.TryTakeDirtyRows(from, out var start, out var count); from = start + count)
                {
                    api.TexSubImage2D(
                        OpenGlApi.Texture2D, 0, 0, start, WorldSkinPalette.TexelsPerRow, count, OpenGlApi.Rgba, OpenGlApi.Float,
                        data.AddrOfPinnedObject() + (start * WorldSkinPalette.TexelsPerRow * 4 * sizeof(float)));
                    _materialTableRowsSent += count;
                }
            }
            finally
            {
                data.Free();
            }
        }

        private void DeleteMaterialTable(OpenGlApi api)
        {
            if (_materialTableVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _materialTableVertexArray);
            }

            if (_materialTableIndexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _materialTableIndexBuffer);
            }

            if (_materialTableTexture != 0)
            {
                api.DeleteTextures(1, ref _materialTableTexture);
            }

            ResetMaterialTableHandles();
        }

        private void ResetMaterialTableHandles()
        {
            _materialTableVertexArray = 0;
            _materialTableIndexBuffer = 0;
            _materialTableIndexBytes = 0;
            _materialTableVertexArrayStale = true;
            _materialTableTexture = 0;
            _materialTableTextureRows = 0;
            _materialTable = null;
        }
    }
}
