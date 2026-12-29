namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Unit sphere for the RenderLightRadius debug pass (LLViewerWindow::renderSelections scales a
    /// sphere by the selected light's radius and draws both faces). Vertices are interleaved
    /// position/normal, six floats each, ready for the selection shader's attribute layout.
    /// </summary>
    public static class WorldLightRadiusSphere
    {
        public const int DefaultStacks = 12;
        public const int DefaultSlices = 24;

        public static Geometry Build(int stacks = DefaultStacks, int slices = DefaultSlices)
        {
            if (stacks < 2 || slices < 3)
            {
                throw new ArgumentOutOfRangeException(nameof(stacks), "A sphere needs at least 2 stacks and 3 slices.");
            }

            var positions = new List<float>((stacks + 1) * slices * 3);
            for (var stack = 0; stack <= stacks; stack++)
            {
                var phi = MathF.PI * stack / stacks;
                var y = MathF.Cos(phi);
                var ring = MathF.Sin(phi);
                for (var slice = 0; slice < slices; slice++)
                {
                    var theta = 2f * MathF.PI * slice / slices;
                    positions.Add(ring * MathF.Cos(theta));
                    positions.Add(y);
                    positions.Add(ring * MathF.Sin(theta));
                }
            }

            var indices = new List<uint>(stacks * slices * 6);
            for (var stack = 0; stack < stacks; stack++)
            {
                for (var slice = 0; slice < slices; slice++)
                {
                    var next = (slice + 1) % slices;
                    var a = (uint)(stack * slices + slice);
                    var b = (uint)(stack * slices + next);
                    var c = (uint)((stack + 1) * slices + slice);
                    var d = (uint)((stack + 1) * slices + next);
                    indices.Add(a);
                    indices.Add(c);
                    indices.Add(b);
                    indices.Add(b);
                    indices.Add(c);
                    indices.Add(d);
                }
            }

            var vertexCount = positions.Count / 3;
            var vertices = new float[vertexCount * 6];
            for (var index = 0; index < vertexCount; index++)
            {
                vertices[index * 6] = positions[index * 3];
                vertices[index * 6 + 1] = positions[index * 3 + 1];
                vertices[index * 6 + 2] = positions[index * 3 + 2];
                // Unit sphere: the normal equals the position.
                vertices[index * 6 + 3] = positions[index * 3];
                vertices[index * 6 + 4] = positions[index * 3 + 1];
                vertices[index * 6 + 5] = positions[index * 3 + 2];
            }

            return new Geometry(vertices, indices.ToArray());
        }

        public readonly record struct Geometry(float[] Vertices, uint[] Indices)
        {
            public int VertexCount => Vertices.Length / 6;
        }
    }
}
