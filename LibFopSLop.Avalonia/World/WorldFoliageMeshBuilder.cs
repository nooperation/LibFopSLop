using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    internal static class WorldFoliageMeshBuilder
    {
        private static readonly int[] s_treeLodSlices = [10, 5, 4, 3];

        public static void Add(
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldSceneObject worldObject,
            Matrix4x4 objectTransform,
            int treeLod = 0,
            IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch>? terrain = null,
            int grassBlades = 32)
        {
            if (worldObject.Shape == WorldPrimitiveShape.Grass)
            {
                AddGrass(vertices, indices, worldObject, objectTransform, terrain, grassBlades);
                return;
            }

            AddTree(vertices, indices, worldObject, objectTransform, treeLod);
        }

        private static void AddTree(
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldSceneObject worldObject,
            Matrix4x4 transform,
            int treeLod)
        {
            // LLVOTree::updateMesh/genBranchPipeline (llvotree.cpp:880-1115): the tree mesh is built in
            // region space from the species table. The object's non-uniform scale only sets the global
            // branch radius (getScale().magVec() * 0.05); the object rotation and position come from the
            // drawable transform, with the geometry rotated 90 degrees about local Z.
            var species = WorldFoliageSpecies.GetTree(worldObject.Variant);
            var slices = s_treeLodSlices[Math.Clamp(treeLod, 0, s_treeLodSlices.Length - 1)];
            var scaleLength = worldObject.Scale.Length();
            if (scaleLength <= 1e-4f)
            {
                return;
            }

            if (Matrix4x4.Decompose(transform, out _, out var rotation, out var translation) == false)
            {
                rotation = worldObject.Rotation;
                translation = worldObject.Position;
            }

            var matrix = Matrix4x4.CreateScale(scaleLength * 0.05f)
                * Matrix4x4.CreateRotationZ(MathF.PI / 2f)
                * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation))
                * Matrix4x4.CreateTranslation(translation + new Vector3(0f, 0f, -0.1f));
            AddBranch(
                vertices,
                indices,
                species,
                matrix,
                slices,
                depth: species.Depth,
                trunkDepth: species.TrunkDepth,
                scale: 1f,
                droop: species.Droop + 25f);
        }

        /// <summary>
        /// One recursion of the official branch generator: a tapered branch cylinder, then either child
        /// branches plus the next trunk segment or crossed leaf quads at the tip.
        /// </summary>
        private static void AddBranch(
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldTreeSpecies species,
            Matrix4x4 matrix,
            int slices,
            int depth,
            int trunkDepth,
            float scale,
            float droop)
        {
            var length = trunkDepth != 0 || scale == 1f ? species.TrunkLength : species.BranchLength;
            var aspect = trunkDepth != 0 || scale == 1f ? species.TrunkAspect : species.BranchAspect;
            if (depth <= 0)
            {
                AddLeaves(vertices, indices, Matrix4x4.CreateScale(scale * species.LeafScale) * matrix);
                return;
            }

            var width = scale * length * aspect;
            AddBranchCylinder(vertices, indices, species, Matrix4x4.CreateScale(width, width, scale * length) * matrix, slices);
            // The official loop count is (S32)branches (truncating), while the twist step still uses the
            // unrounded XML value (Eucalyptus 3.6 branches -> 3 child branches, 100 degree steps).
            var branches = Math.Max(1, (int)species.Branches);
            var constantTwist = 360f / species.Branches;
            const float DegreesToRadians = MathF.PI / 180f;
            for (var branch = 0; branch < branches; branch++)
            {
                var translation = Matrix4x4.CreateTranslation(0f, 0f, scale * length) * matrix;
                var angle = (constantTwist + ((branch % 2 == 0) ? species.Twist : -species.Twist)) * branch;
                var rotation = Matrix4x4.CreateRotationZ(20f * DegreesToRadians)
                    * Matrix4x4.CreateRotationY(droop * DegreesToRadians)
                    * Matrix4x4.CreateRotationZ(angle * DegreesToRadians);
                AddBranch(
                    vertices,
                    indices,
                    species,
                    rotation * translation,
                    slices,
                    depth - 1,
                    trunkDepth: 0,
                    scale * species.ScaleStep,
                    droop);
            }

            if (trunkDepth > 0)
            {
                var translation = Matrix4x4.CreateTranslation(0f, 0f, scale * length) * matrix;
                AddBranch(
                    vertices,
                    indices,
                    species,
                    Matrix4x4.CreateRotationZ(70.5f * DegreesToRadians) * translation,
                    slices,
                    depth,
                    trunkDepth - 1,
                    scale * species.ScaleStep,
                    droop);
            }
        }

        /// <summary>
        /// The official branch cylinder (llvotree.cpp:700-860): a tapered tube of the chosen tree LOD
        /// (10, 5, 4 or 3 slices) with peaking caps, a radius perturbed by the species Perlin noise,
        /// trunk texture in the left half of the species map, V repeating by repeat_z, and the
        /// two-triangle quad grid.
        /// </summary>
        private static void AddBranchCylinder(
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldTreeSpecies species,
            Matrix4x4 matrix,
            int slices)
        {
            const float baseRadius = 0.65f;
            const float capNudge = 0.1f;
            var topRadius = baseRadius * species.Taper;
            var noiseScale = species.NoiseScale;
            // LLVOTree: z_inc stays 1 for the 3-slice LOD (its two middle rows are z=0 and z=1).
            var zIncrement = slices > 3 ? 1f / (slices - 3) : 1f;
            var first = checked((uint)vertices.Count);
            for (var row = 0; row < slices; row++)
            {
                float z;
                float radius;
                if (row == 0)
                {
                    z = -capNudge;
                    radius = 0f;
                }
                else if (row == slices - 1)
                {
                    z = 1f + capNudge;
                    radius = 0f;
                }
                else
                {
                    z = (row - 1) * zIncrement;
                    radius = baseRadius + (topRadius - baseRadius) * z;
                }

                for (var column = 0; column < slices; column++)
                {
                    var angle = column == slices - 1 ? 0f : column * 360f / (slices - 1);
                    var radians = angle * MathF.PI / 180f;
                    var x = MathF.Cos(radians);
                    var y = MathF.Sin(radians);
                    // The official profile widens around z=0.66, then adds turbulence from the species
                    // noise_mag/noise_scale (llvotree.cpp:772-800).
                    var startRadius = radius * (1f + 1.2f * MathF.Abs(z - 0.66f));
                    var turbulentRadius = startRadius + (WorldFoliageNoise.Turbulence3(
                        x * startRadius * noiseScale,
                        y * startRadius * noiseScale,
                        z * 4f * noiseScale,
                        5f) * species.NoiseMag);
                    var position = new Vector3(x * turbulentRadius, y * turbulentRadius, z);
                    var uv = new Vector2(
                        column == slices - 1 ? 0.49f : (angle / 360f) * 0.5f,
                        (1f - z / 2f) * species.RepeatTrunkZ);
                    AddVertex(
                        vertices,
                        Vector3.Transform(position, matrix),
                        TransformNormal(new Vector3(x, y, 0f), matrix),
                        uv,
                        Vector4.One);
                }
            }

            for (var row = 0; row < slices - 1; row++)
            {
                for (var column = 0; column < slices - 1; column++)
                {
                    var nextColumn = column + 1 == slices ? 0 : column + 1;
                    var a = first + (uint)(column + row * slices);
                    var b = first + (uint)(nextColumn + (row + 1) * slices);
                    var c = first + (uint)(column + (row + 1) * slices);
                    var d = first + (uint)(nextColumn + row * slices);
                    indices.Add(a);
                    indices.Add(b);
                    indices.Add(c);
                    indices.Add(a);
                    indices.Add(d);
                    indices.Add(b);
                }
            }
        }

        /// <summary>
        /// The official 16-vertex leaf mesh (llvotree.cpp:548-620): two perpendicular unit quads,
        /// each drawn from both sides, sampling the leaf region (0.52..0.98, 0.52..1.0) of the species
        /// texture. The slanted per-vertex normals are the official ones, which soften the leaf lighting
        /// instead of showing every quad edge-on as a flat facet.
        /// </summary>
        private static void AddLeaves(List<WorldVertex> vertices, List<uint> indices, Matrix4x4 matrix)
        {
            const float LeafLeft = 0.52f;
            const float LeafRight = 0.98f;
            const float LeafTop = 1f;
            const float LeafBottom = 0.52f;
            const float HalfWidth = 0.5f;
            const float S2 = 0.707106781f;
            const float S3 = 0.577350269f;

            // The X-spanning quad: bottom-left, top-right, top-left, bottom-right, then the same four
            // corners with the normals mirrored across X for the back face.
            var first = checked((uint)vertices.Count);
            AddLeafVertex(vertices, matrix, new Vector3(-HalfWidth, 0f, 0f), new Vector3(-S2, -S2, 0f), new Vector2(LeafLeft, LeafBottom));
            AddLeafVertex(vertices, matrix, new Vector3(HalfWidth, 0f, 1f), new Vector3(S3, -S3, S3), new Vector2(LeafRight, LeafTop));
            AddLeafVertex(vertices, matrix, new Vector3(-HalfWidth, 0f, 1f), new Vector3(-S3, -S3, S3), new Vector2(LeafLeft, LeafTop));
            AddLeafVertex(vertices, matrix, new Vector3(HalfWidth, 0f, 0f), new Vector3(S2, -S2, 0f), new Vector2(LeafRight, LeafBottom));
            AddLeafVertex(vertices, matrix, new Vector3(-HalfWidth, 0f, 0f), new Vector3(-S2, S2, 0f), new Vector2(LeafLeft, LeafBottom));
            AddLeafVertex(vertices, matrix, new Vector3(HalfWidth, 0f, 1f), new Vector3(S3, S3, S3), new Vector2(LeafRight, LeafTop));
            AddLeafVertex(vertices, matrix, new Vector3(-HalfWidth, 0f, 1f), new Vector3(-S3, S3, S3), new Vector2(LeafLeft, LeafTop));
            AddLeafVertex(vertices, matrix, new Vector3(HalfWidth, 0f, 0f), new Vector3(S2, S2, 0f), new Vector2(LeafRight, LeafBottom));
            AddLeafIndices(indices, first);

            // The perpendicular Y-spanning quad.
            first = checked((uint)vertices.Count);
            AddLeafVertex(vertices, matrix, new Vector3(0f, -HalfWidth, 0f), new Vector3(S2, -S2, 0f), new Vector2(LeafLeft, LeafBottom));
            AddLeafVertex(vertices, matrix, new Vector3(0f, HalfWidth, 1f), new Vector3(S3, S3, S3), new Vector2(LeafRight, LeafTop));
            AddLeafVertex(vertices, matrix, new Vector3(0f, -HalfWidth, 1f), new Vector3(S3, -S3, S3), new Vector2(LeafLeft, LeafTop));
            AddLeafVertex(vertices, matrix, new Vector3(0f, HalfWidth, 0f), new Vector3(S2, S2, 0f), new Vector2(LeafRight, LeafBottom));
            AddLeafVertex(vertices, matrix, new Vector3(0f, -HalfWidth, 0f), new Vector3(-S2, -S2, 0f), new Vector2(LeafLeft, LeafBottom));
            AddLeafVertex(vertices, matrix, new Vector3(0f, HalfWidth, 1f), new Vector3(-S3, S3, S3), new Vector2(LeafRight, LeafTop));
            AddLeafVertex(vertices, matrix, new Vector3(0f, -HalfWidth, 1f), new Vector3(-S3, -S3, S3), new Vector2(LeafLeft, LeafTop));
            AddLeafVertex(vertices, matrix, new Vector3(0f, HalfWidth, 0f), new Vector3(-S2, S2, 0f), new Vector2(LeafRight, LeafBottom));
            AddLeafIndices(indices, first);
        }

        private static void AddLeafVertex(
            List<WorldVertex> vertices,
            Matrix4x4 matrix,
            Vector3 position,
            Vector3 normal,
            Vector2 uv)
        {
            AddVertex(vertices, Vector3.Transform(position, matrix), TransformNormal(normal, matrix), uv, Vector4.One);
        }

        private static void AddLeafIndices(List<uint> indices, uint first)
        {
            indices.Add(first);
            indices.Add(first + 1);
            indices.Add(first + 2);
            indices.Add(first);
            indices.Add(first + 3);
            indices.Add(first + 1);
            indices.Add(first + 4);
            indices.Add(first + 6);
            indices.Add(first + 5);
            indices.Add(first + 4);
            indices.Add(first + 5);
            indices.Add(first + 7);
        }

        private static Vector3 TransformNormal(Vector3 normal, Matrix4x4 matrix)
        {
            if (Matrix4x4.Invert(matrix, out var inverse) == false)
            {
                return Vector3.Normalize(normal);
            }

            var transformed = Vector3.TransformNormal(normal, Matrix4x4.Transpose(inverse));
            return transformed.LengthSquared() > 1e-12f ? Vector3.Normalize(transformed) : Vector3.UnitZ;
        }

        /// <summary>
        /// The official grass object plants GRASS_MAX_BLADES (32) alpha-textured blades around its region
        /// position (llvograss.cpp:206-235, 470-586). The spread is Box-Muller gaussian with
        /// GRASS_DISTRIBUTION_SD (0.15) times the object's X/Y scale; each blade's half-width comes from
        /// GRASS_BLADE_BASE (0.25) × the species width × w_mod (0.5..1.5), its height from
        /// GRASS_BLADE_HEIGHT (0.5) × the species height × w_mod, and its lean is a positive
        /// 0..GRASS_BLADE_BASE*0.25 offset. Each base corner samples the terrain height
        /// (resolveHeightRegion) rather than the prim box; the object rotation and Z are ignored, as in
        /// the official generator. Without a terrain snapshot the blades fall back to the object's Z.
        /// </summary>
        private static void AddGrass(
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldSceneObject worldObject,
            Matrix4x4 transform,
            IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch>? terrain,
            int grassBlades)
        {
            var species = WorldFoliageSpecies.GetGrass(worldObject.Variant);
            if (Matrix4x4.Decompose(transform, out var scale, out _, out var translation) == false)
            {
                scale = worldObject.Scale;
                translation = worldObject.Position;
            }

            var patchSize = ResolvePatchSize(terrain);
            var random = new FoliageRandom(worldObject.Id, worldObject.LocalId);
            var bladeCount = Math.Clamp(grassBlades, 1, 32);
            for (var blade = 0; blade < bladeCount; blade++)
            {
                var gaussian = MathF.Sqrt(-2f * MathF.Log(MathF.Max(random.NextFloat(), 1e-6f)));
                var spreadAngle = 2f * MathF.PI * random.NextFloat();
                var x = translation.X + (gaussian * MathF.Sin(spreadAngle) * 0.15f * scale.X);
                var y = translation.Y + (gaussian * MathF.Cos(spreadAngle) * 0.15f * scale.Y);
                var rotation = random.NextFloat() * MathF.PI;
                var leanX = random.NextFloat() * 0.25f * 0.25f;
                var leanY = random.NextFloat() * 0.25f * 0.25f;
                var widthMod = 0.5f + random.NextFloat();
                var halfX = MathF.Sin(rotation) * 0.25f * species.BladeSizeX * widthMod;
                var halfY = MathF.Cos(rotation) * 0.25f * species.BladeSizeX * widthMod;
                // llvograss.cpp:522-523 uses xf for the second corner's Y offset too; keep the shipped
                // viewer's silhouette rather than "fixing" it.
                var firstX = x + halfX;
                var firstY = y + halfY;
                var secondX = x - halfX;
                var secondY = y - halfX;
                var firstGround = SampleGroundHeight(terrain, patchSize, firstX, firstY) ?? translation.Z;
                var secondGround = SampleGroundHeight(terrain, patchSize, secondX, secondY) ?? translation.Z;
                var height = 0.5f * species.BladeSizeY * widthMod;
                var bottom = new Vector3(firstX, firstY, firstGround);
                var top = new Vector3(firstX + leanX, firstY + leanY, firstGround + height);
                var otherBottom = new Vector3(secondX, secondY, secondGround);
                var otherTop = new Vector3(secondX + leanX, secondY + leanY, secondGround + height);
                var normal = Vector3.Cross(bottom - top, top - otherBottom);
                if (normal.LengthSquared() < 1e-8f)
                {
                    normal = Vector3.UnitZ;
                }

                normal = Vector3.Normalize(normal);
                // The official normal forces Z to 0.75 so blades light like the ground; the back face
                // flips X/Y and keeps +0.75 (llvograss.cpp:534-537).
                normal = Vector3.Normalize(new Vector3(normal.X, normal.Y, 0.75f));
                var backNormal = new Vector3(-normal.X, -normal.Y, normal.Z);
                var first = checked((uint)vertices.Count);
                AddVertex(vertices, bottom, normal, new Vector2(0f, 0f), Vector4.One);
                AddVertex(vertices, bottom, backNormal, new Vector2(0f, 0f), Vector4.One);
                AddVertex(vertices, top, normal, new Vector2(0f, 0.98f), Vector4.One);
                AddVertex(vertices, top, backNormal, new Vector2(0f, 0.98f), Vector4.One);
                AddVertex(vertices, otherBottom, normal, new Vector2(1f, 0f), Vector4.One);
                AddVertex(vertices, otherBottom, backNormal, new Vector2(1f, 0f), Vector4.One);
                AddVertex(vertices, otherTop, normal, new Vector2(1f, 0.98f), Vector4.One);
                AddVertex(vertices, otherTop, backNormal, new Vector2(1f, 0.98f), Vector4.One);
                indices.Add(first);
                indices.Add(first + 2);
                indices.Add(first + 4);
                indices.Add(first + 2);
                indices.Add(first + 6);
                indices.Add(first + 4);
                indices.Add(first + 1);
                indices.Add(first + 5);
                indices.Add(first + 3);
                indices.Add(first + 3);
                indices.Add(first + 5);
                indices.Add(first + 7);
            }
        }

        private static int ResolvePatchSize(IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch>? terrain)
        {
            if (terrain is null)
            {
                return 0;
            }

            foreach (var patch in terrain.Values)
            {
                return patch.Size;
            }

            return 0;
        }

        /// <summary>Bilinear terrain height at a region coordinate, like LLSurface::resolveHeightRegion.</summary>
        private static float? SampleGroundHeight(
            IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch>? terrain,
            int patchSize,
            float x,
            float y)
        {
            if (terrain is null || patchSize <= 0)
            {
                return null;
            }

            var x0 = (int)MathF.Floor(x);
            var y0 = (int)MathF.Floor(y);
            if (TrySampleHeight(terrain, patchSize, x0, y0, out var h00) == false)
            {
                return null;
            }

            if (TrySampleHeight(terrain, patchSize, x0 + 1, y0, out var h10) == false)
            {
                h10 = h00;
            }

            if (TrySampleHeight(terrain, patchSize, x0, y0 + 1, out var h01) == false)
            {
                h01 = h00;
            }

            if (TrySampleHeight(terrain, patchSize, x0 + 1, y0 + 1, out var h11) == false)
            {
                h11 = h00;
            }

            var fx = x - x0;
            var fy = y - y0;
            var near = h00 + ((h10 - h00) * fx);
            var far = h01 + ((h11 - h01) * fx);
            return near + ((far - near) * fy);
        }

        private static bool TrySampleHeight(
            IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch> terrain,
            int patchSize,
            int globalX,
            int globalY,
            out float height)
        {
            var patchX = globalX / patchSize;
            var localX = globalX - (patchX * patchSize);
            if (localX < 0)
            {
                patchX--;
                localX += patchSize;
            }

            var patchY = globalY / patchSize;
            var localY = globalY - (patchY * patchSize);
            if (localY < 0)
            {
                patchY--;
                localY += patchSize;
            }

            if (terrain.TryGetValue((patchX, patchY), out var patch) == true && patch.Size == patchSize)
            {
                height = patch.HeightAt(localX, localY);
                return true;
            }

            height = 0f;
            return false;
        }

        /// <summary>Small deterministic xorshift so every rebuild and capture plants the same blades.</summary>
        private struct FoliageRandom
        {
            private uint _state;

            public FoliageRandom(Guid id, uint localId)
            {
                _state = unchecked((uint)id.GetHashCode() ^ (localId * 2654435761u));
                if (_state == 0)
                {
                    _state = 0x9E3779B9u;
                }
            }

            public float NextFloat()
            {
                _state ^= _state << 13;
                _state ^= _state >> 17;
                _state ^= _state << 5;
                return (_state & 0xFFFFFF) / (float)0x1000000;
            }
        }

        private static void AddVertex(
            List<WorldVertex> vertices,
            Vector3 position,
            Vector3 normal,
            Vector2 textureCoordinate,
            Vector4 color)
        {
            vertices.Add(new WorldVertex(
                SecondLifeCoordinates.ToRenderPosition(position),
                Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(normal)),
                textureCoordinate,
                color));
        }
    }
}
