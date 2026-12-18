using System.Numerics;
using LibFopSLop.Avalonia.World;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    /// <summary>
    /// The pick-path CPU skin resolve: the column-blend kernel must match the matrix-blend reference
    /// (<see cref="WorldSkinPalette.SkinVertex"/>), and resolving into reused scratch must match a fresh resolve.
    /// </summary>
    public sealed class WorldSkinResolveTests
    {
        private const int MatrixCount = 8;

        [Fact]
        public void ColumnBlendKernelMatchesMatrixBlendReference()
        {
            var random = new Random(1234);
            var palette = CreatePalette(random);
            var root = WorldSkinPalette.Read(palette, 0);
            for (var sample = 0; sample < 500; sample++)
            {
                var skin = RandomSkin(random, allowOutOfRange: sample % 7 == 0, allowZeroTotal: sample % 11 == 0);
                var position = RandomVector(random, 3f);
                var normal = Vector3.Normalize(RandomVector(random, 1f) + new Vector3(0.01f));

                var expected = WorldSkinPalette.SkinVertex(palette, 1, root, position, normal, skin);
                var actual = WorldSkinPalette.SkinVertexFast(palette, 1, root, position, normal, skin);

                AssertClose(expected.Position, actual.Position, 0.0005f);
                AssertClose(expected.Normal, actual.Normal, 0.0005f);
            }
        }

        [Fact]
        public void ResolveIntoReusedScratchMatchesFreshResolve()
        {
            var random = new Random(99);
            var palette = CreatePalette(random);
            var mesh = CreateMesh(random, vertexCount: 24);

            var fresh = WorldSkinPalette.Resolve(mesh, palette);
            var vertexBuffer = new WorldVertex[mesh.Vertices.Length];
            var flags = new bool[mesh.Vertices.Length + 5];
            Array.Fill(flags, true);
            var reused = WorldSkinPalette.Resolve(mesh, palette, vertexBuffer, flags);
            var again = WorldSkinPalette.Resolve(mesh, palette, vertexBuffer, flags);

            Assert.Same(vertexBuffer, reused.Vertices);
            Assert.Same(vertexBuffer, again.Vertices);
            Assert.Null(reused.Skinning);
            Assert.NotSame(mesh.Vertices, fresh.Vertices);
            for (var index = 0; index < mesh.Vertices.Length; index++)
            {
                AssertClose(fresh.Vertices[index].Position, again.Vertices[index].Position, 0f);
                AssertClose(fresh.Vertices[index].Normal, again.Vertices[index].Normal, 0f);
                Assert.Equal(mesh.Vertices[index].TextureCoordinate, again.Vertices[index].TextureCoordinate);
                Assert.Equal(mesh.Vertices[index].ObjectId, again.Vertices[index].ObjectId);
            }

            // The source overlay is never modified.
            Assert.NotEqual(fresh.Vertices[0].Position, mesh.Vertices[0].Position);
        }

        [Fact]
        public void ResolveIgnoresWrongSizedScratchAndUnskinnedMeshes()
        {
            var random = new Random(5);
            var palette = CreatePalette(random);
            var mesh = CreateMesh(random, vertexCount: 6);

            var resolved = WorldSkinPalette.Resolve(mesh, palette, new WorldVertex[3], new bool[2]);
            Assert.Equal(mesh.Vertices.Length, resolved.Vertices.Length);
            Assert.NotSame(mesh.Vertices, resolved.Vertices);

            var unskinned = mesh with { Skinning = null };
            Assert.Same(unskinned, WorldSkinPalette.Resolve(unskinned, palette, new WorldVertex[6], new bool[6]));
        }

        [Fact]
        public void ResolveAlongRayKeepsOnlyBatchesTheRayReachesAndMatchesFullResolve()
        {
            var random = new Random(21);
            var palette = CreatePalette(random);
            var mesh = CreateTwoAvatarMesh(random, out var nearBatchVertices);
            var roots = new Dictionary<int, Vector3> { [1] = Vector3.Zero, [2] = new Vector3(100, 0, 0) };
            var scratch = new WorldSkinResolveScratch();
            var full = WorldSkinPalette.Resolve(mesh, palette);

            // Only the first avatar's sphere (root 1 at the origin, radius 5) is on this ray.
            var nearRay = new WorldRay(new Vector3(0, 0, -50), Vector3.UnitZ);
            var near = WorldSkinPalette.ResolveAlongRay(mesh, palette, nearRay, index => roots[index], scratch);
            Assert.Single(near.Batches);
            Assert.Equal(0, near.Batches[0].StartIndex);
            Assert.Equal(nearBatchVertices, near.Indices.Length);
            Assert.Null(near.Skinning);
            // The result is compact: compare each index position with the source mesh's vertex at the same position.
            var nearSource = mesh.Batches[0].StartIndex;
            for (var position = 0; position < near.Indices.Length; position++)
            {
                var source = mesh.Indices[nearSource + position];
                AssertClose(full.Vertices[source].Position, near.Vertices[near.Indices[position]].Position, 0f);
                AssertClose(full.Vertices[source].Normal, near.Vertices[near.Indices[position]].Normal, 0f);
            }

            Assert.True(near.Vertices.Length < mesh.Vertices.Length);

            // A ray through both spheres keeps both batches, rebased contiguously, every vertex as Resolve().
            var bothRay = new WorldRay(new Vector3(-50, 0, 0), Vector3.UnitX);
            var both = WorldSkinPalette.ResolveAlongRay(mesh, palette, bothRay, index => roots[index], scratch);
            Assert.Equal(2, both.Batches.Count);
            Assert.Equal(mesh.Indices.Length, both.Indices.Length);
            Assert.Equal(both.Batches[0].IndexCount, both.Batches[1].StartIndex);
            for (var position = 0; position < mesh.Indices.Length; position++)
            {
                AssertClose(full.Vertices[mesh.Indices[position]].Position, both.Vertices[both.Indices[position]].Position, 0f);
            }

            // Missing everything yields an empty, pickable-nothing mesh.
            var missRay = new WorldRay(new Vector3(0, 50, 0), Vector3.UnitX);
            var miss = WorldSkinPalette.ResolveAlongRay(mesh, palette, missRay, index => roots[index], scratch);
            Assert.Empty(miss.Batches);
            Assert.Empty(miss.Indices);
        }

        [Fact]
        public void ResolveAlongRaySkipsBatchesBeyondAConfirmedNearerHit()
        {
            var random = new Random(22);
            var palette = CreatePalette(random);
            var mesh = CreateTwoAvatarMesh(random, out var nearBatchVertices);
            var roots = new Dictionary<int, Vector3> { [1] = Vector3.Zero, [2] = new Vector3(100, 0, 0) };
            var scratch = new WorldSkinResolveScratch();
            var full = WorldSkinPalette.Resolve(mesh, palette);
            var ray = new WorldRay(new Vector3(-50, 0, 0), Vector3.UnitX);

            // A hit confirmed at 60 m: the first avatar's sphere (entry ~45 m) stays, the second (~145 m) is skipped.
            var limited = WorldSkinPalette.ResolveAlongRay(mesh, palette, ray, index => roots[index], scratch, maxDistance: 60f);
            Assert.Single(limited.Batches);
            Assert.Equal(nearBatchVertices, limited.Indices.Length);
            var limitedSource = mesh.Batches[0].StartIndex;
            for (var position = 0; position < limited.Indices.Length; position++)
            {
                AssertClose(full.Vertices[mesh.Indices[limitedSource + position]].Position, limited.Vertices[limited.Indices[position]].Position, 0f);
            }

            // A hit nearer than every sphere skins nothing.
            var none = WorldSkinPalette.ResolveAlongRay(mesh, palette, ray, index => roots[index], scratch, maxDistance: 10f);
            Assert.Empty(none.Batches);
        }

        [Fact]
        public void ParallelResolveAlongRayMatchesTheSerialResolve()
        {
            var random = new Random(24);
            var palette = CreatePalette(random);
            var single = CreateMesh(random, vertexCount: 40000);
            var mesh = single with { Batches = [single.Batches[0] with { BoundingRadius = 1000f }] };
            var full = WorldSkinPalette.Resolve(mesh, palette);
            var ray = new WorldRay(new Vector3(-50, 0, 0), Vector3.UnitX);

            var serial = WorldSkinPalette.ResolveAlongRay(mesh, palette, ray, _ => Vector3.Zero, new WorldSkinResolveScratch());
            var parallel = WorldSkinPalette.ResolveAlongRay(mesh, palette, ray, _ => Vector3.Zero, new WorldSkinResolveScratch(), paletteArray: palette);
            Assert.Equal(serial.Indices, parallel.Indices);
            foreach (var index in parallel.Indices)
            {
                AssertClose(full.Vertices[index].Position, parallel.Vertices[index].Position, 0f);
                AssertClose(serial.Vertices[index].Normal, parallel.Vertices[index].Normal, 0f);
            }
        }

        [Fact]
        public void ResolveAlongRayReusesALargerScratchAfterTheMeshShrinks()
        {
            var random = new Random(23);
            var palette = CreatePalette(random);
            var mesh = CreateTwoAvatarMesh(random, out _);
            var roots = new Dictionary<int, Vector3> { [1] = Vector3.Zero, [2] = new Vector3(100, 0, 0) };
            var scratch = new WorldSkinResolveScratch { Vertices = new WorldVertex[mesh.Vertices.Length + 7] };
            var buffer = scratch.Vertices;
            var full = WorldSkinPalette.Resolve(mesh, palette);
            var ray = new WorldRay(new Vector3(-50, 0, 0), Vector3.UnitX);

            var resolved = WorldSkinPalette.ResolveAlongRay(mesh, palette, ray, index => roots[index], scratch);
            Assert.Same(buffer, scratch.Vertices);
            foreach (var index in resolved.Indices)
            {
                AssertClose(full.Vertices[index].Position, resolved.Vertices[index].Position, 0f);
            }
        }

        [Fact]
        public void PartedMeshResolvesAndPacksLikeTheMergedMesh()
        {
            var random = new Random(25);
            var palette = CreatePalette(random);
            var mesh = CreateTwoAvatarMesh(random, out _);
            var parted = Split(mesh, 5, 13);
            var roots = new Dictionary<int, Vector3> { [1] = Vector3.Zero, [2] = new Vector3(100, 0, 0) };
            var ray = new WorldRay(new Vector3(-50, 0, 0), Vector3.UnitX);

            var merged = WorldSkinPalette.ResolveAlongRay(mesh, palette, ray, index => roots[index], new WorldSkinResolveScratch());
            var fromParts = WorldSkinPalette.ResolveAlongRay(parted, palette, ray, index => roots[index], new WorldSkinResolveScratch());
            Assert.Null(fromParts.VertexParts);
            Assert.Equal(merged.Indices, fromParts.Indices);
            foreach (var index in merged.Indices)
            {
                AssertClose(merged.Vertices[index].Position, fromParts.Vertices[index].Position, 0f);
                AssertClose(merged.Vertices[index].Normal, fromParts.Vertices[index].Normal, 0f);
            }

            // Copies and the GPU packing cross part boundaries exactly as a merged range does.
            var parts = parted.VertexParts!;
            var copied = new WorldVertex[mesh.Vertices.Length - 3];
            parts.CopyVertices(3, copied.Length, copied);
            Assert.Equal(mesh.Vertices.AsSpan(3).ToArray(), copied);
            var copiedSkins = new WorldVertexSkin[copied.Length];
            parts.CopySkins(3, copiedSkins.Length, copiedSkins);
            Assert.Equal(mesh.Skinning!.AsSpan(3).ToArray(), copiedSkins);
            var expected = new byte[(mesh.Vertices.Length - 3) * WorldSkinnedVertexPacking.Stride];
            WorldSkinnedVertexPacking.Pack(mesh.Vertices.AsSpan(3), mesh.Skinning.AsSpan(3), expected);
            var packed = new byte[expected.Length];
            parts.PackSkinned(3, mesh.Vertices.Length - 3, packed);
            Assert.Equal(expected, packed);
        }

        [Fact]
        public void ParallelResolveAlongRayReadsVertexParts()
        {
            var random = new Random(26);
            var palette = CreatePalette(random);
            var single = CreateMesh(random, vertexCount: 40000);
            var mesh = single with { Batches = [single.Batches[0] with { BoundingRadius = 1000f }] };
            var parted = Split(mesh, 7000, 23000, 31000);
            var ray = new WorldRay(new Vector3(-50, 0, 0), Vector3.UnitX);

            var merged = WorldSkinPalette.ResolveAlongRay(mesh, palette, ray, _ => Vector3.Zero, new WorldSkinResolveScratch(), paletteArray: palette);
            var fromParts = WorldSkinPalette.ResolveAlongRay(parted, palette, ray, _ => Vector3.Zero, new WorldSkinResolveScratch(), paletteArray: palette);
            Assert.Equal(merged.Indices, fromParts.Indices);
            foreach (var index in merged.Indices)
            {
                AssertClose(merged.Vertices[index].Position, fromParts.Vertices[index].Position, 0f);
            }
        }

        [Fact]
        public void PackedPartsResolveLikeTheirUnpackedVertices()
        {
            var random = new Random(27);
            var palette = CreatePalette(random);
            var mesh = CreateTwoAvatarMesh(random, out _);
            var packed = new byte[mesh.Vertices.Length * WorldSkinnedVertexPacking.Stride];
            WorldSkinnedVertexPacking.Pack(mesh.Vertices, mesh.Skinning, packed);
            var tags = mesh.Vertices.Select(vertex => WorldVertexTag.From(in vertex)).ToArray();

            // What a compacted fragment reads back: quantized normals/colours, clamped weights, exact positions.
            var unpacked = new WorldVertex[mesh.Vertices.Length];
            var unpackedSkins = new WorldVertexSkin[mesh.Vertices.Length];
            for (var index = 0; index < unpacked.Length; index++)
            {
                unpacked[index] = WorldSkinnedVertexPacking.UnpackVertex(packed, index, in tags[index]);
                unpackedSkins[index] = WorldSkinnedVertexPacking.UnpackSkin(packed, index);
                Assert.Equal(mesh.Vertices[index].Position, unpacked[index].Position);
                Assert.Equal(mesh.Vertices[index].ObjectId, unpacked[index].ObjectId);
                Assert.Equal(mesh.Vertices[index].MaterialSlot, unpacked[index].MaterialSlot);
            }

            var flat = mesh with { Vertices = unpacked, Skinning = unpackedSkins };
            var parted = mesh with
            {
                Vertices = [],
                Skinning = null,
                VertexParts = new WorldMeshVertexParts(
                [
                    WorldMeshVertexPart.FromPacked(0, 9, packed, tags, 0),
                    WorldMeshVertexPart.FromPacked(9, mesh.Vertices.Length - 9, packed, tags, 9),
                ]),
            };
            var roots = new Dictionary<int, Vector3> { [1] = Vector3.Zero, [2] = new Vector3(100, 0, 0) };
            var ray = new WorldRay(new Vector3(-50, 0, 0), Vector3.UnitX);
            var expected = WorldSkinPalette.ResolveAlongRay(flat, palette, ray, index => roots[index], new WorldSkinResolveScratch());
            var actual = WorldSkinPalette.ResolveAlongRay(parted, palette, ray, index => roots[index], new WorldSkinResolveScratch());
            Assert.Equal(expected.Indices, actual.Indices);
            foreach (var index in expected.Indices)
            {
                AssertClose(expected.Vertices[index].Position, actual.Vertices[index].Position, 0f);
                AssertClose(expected.Vertices[index].Normal, actual.Vertices[index].Normal, 0f);
            }

            // Packed parts block-copy their bytes.
            var copied = new byte[packed.Length - (4 * WorldSkinnedVertexPacking.Stride)];
            parted.VertexParts!.PackSkinned(4, mesh.Vertices.Length - 4, copied);
            Assert.Equal(packed.AsSpan(4 * WorldSkinnedVertexPacking.Stride).ToArray(), copied);
        }

        /// <summary>The same mesh with its vertices held in separate part arrays (each padded at the front).</summary>
        private static WorldMesh Split(WorldMesh mesh, params int[] cuts)
        {
            var bounds = cuts.Prepend(0).Append(mesh.Vertices.Length).ToArray();
            var parts = new WorldMeshVertexPart[bounds.Length - 1];
            for (var index = 0; index < parts.Length; index++)
            {
                var start = bounds[index];
                var count = bounds[index + 1] - start;
                const int pad = 2;
                var vertices = new WorldVertex[count + pad];
                var skins = new WorldVertexSkin[count + pad];
                mesh.Vertices.AsSpan(start, count).CopyTo(vertices.AsSpan(pad));
                mesh.Skinning.AsSpan(start, count).CopyTo(skins.AsSpan(pad));
                parts[index] = new WorldMeshVertexPart(start, count, vertices, skins, pad);
            }

            return mesh with { Vertices = [], Skinning = null, VertexParts = new WorldMeshVertexParts(parts) };
        }

        private static WorldMesh CreateTwoAvatarMesh(Random random, out int firstBatchIndexCount)
        {
            const int perAvatar = 12;
            var single = CreateMesh(random, vertexCount: perAvatar * 2);
            WorldDrawBatch Batch(int start, int root) => new(
                start,
                perAvatar,
                new WorldSurfaceMaterial(),
                Vector3.Zero,
                false,
                Array.Empty<Guid>())
            {
                SkinRoot = root,
                SkinBase = 3,
                BoundingRadius = 5f,
            };

            firstBatchIndexCount = perAvatar;
            return single with { Batches = [Batch(0, 1), Batch(perAvatar, 2)] };
        }

        private static float[] CreatePalette(Random random)
        {
            var palette = new float[WorldSkinPalette.FloatCountFor(MatrixCount)];
            for (var index = 0; index < MatrixCount; index++)
            {
                var rotation = Quaternion.Normalize(new Quaternion(RandomVector(random, 1f), 1f));
                var matrix = Matrix4x4.CreateScale(0.5f + (float)random.NextDouble())
                    * Matrix4x4.CreateFromQuaternion(rotation)
                    * Matrix4x4.CreateTranslation(RandomVector(random, 10f));
                WorldSkinPalette.Write(palette, index, matrix);
            }

            return palette;
        }

        private static WorldMesh CreateMesh(Random random, int vertexCount)
        {
            var vertices = new WorldVertex[vertexCount];
            var skins = new WorldVertexSkin[vertexCount];
            var indices = new uint[vertexCount];
            for (var index = 0; index < vertexCount; index++)
            {
                vertices[index] = new WorldVertex(
                    RandomVector(random, 2f),
                    Vector3.Normalize(RandomVector(random, 1f) + new Vector3(0.01f)),
                    new Vector2(index, -index),
                    Vector4.One)
                {
                    ObjectId = Guid.NewGuid(),
                };
                skins[index] = RandomSkin(random, allowOutOfRange: false, allowZeroTotal: false);
                indices[index] = (uint)index;
            }

            var batch = new WorldDrawBatch(
                0,
                indices.Length,
                new WorldSurfaceMaterial(),
                Vector3.Zero,
                false,
                Array.Empty<Guid>())
            {
                SkinRoot = 0,
                SkinBase = 1,
            };
            return new WorldMesh(vertices, indices, [batch], new Dictionary<Guid, WorldTextureAsset>(), 1)
            {
                Skinning = skins,
            };
        }

        private static WorldVertexSkin RandomSkin(Random random, bool allowOutOfRange, bool allowZeroTotal)
        {
            if (allowZeroTotal)
            {
                return new WorldVertexSkin(new Vector4(1, 2, 3, 4), Vector4.Zero);
            }

            var limit = MatrixCount - 1;
            var joints = new Vector4(random.Next(limit), random.Next(limit), random.Next(limit), allowOutOfRange ? 40 : random.Next(limit));
            var weights = new Vector4(
                (float)random.NextDouble(),
                (float)random.NextDouble() * 0.5f,
                random.Next(3) == 0 ? 0f : (float)random.NextDouble() * 0.25f,
                (float)random.NextDouble() * 0.1f);
            return new WorldVertexSkin(joints, weights);
        }

        private static Vector3 RandomVector(Random random, float scale)
        {
            return new Vector3(
                ((float)random.NextDouble() * 2f - 1f) * scale,
                ((float)random.NextDouble() * 2f - 1f) * scale,
                ((float)random.NextDouble() * 2f - 1f) * scale);
        }

        private static void AssertClose(Vector3 expected, Vector3 actual, float tolerance)
        {
            Assert.True(
                Vector3.Distance(expected, actual) <= tolerance,
                $"expected {expected} but got {actual} (tolerance {tolerance})");
        }
    }
}
