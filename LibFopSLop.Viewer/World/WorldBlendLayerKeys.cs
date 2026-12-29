namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// The draw keys of blended faces that differ only in their base texture: one key for a material (without that
    /// texture) and an array page, with the page layer each vertex slot reads. A slot belongs to one texture within a
    /// key, so a texture whose slot is taken by another gets a second key. Kept between uses, without garbage.
    /// </summary>
    internal sealed class WorldBlendLayerKeys
    {
        /// <summary>Slots of a key: room for <see cref="WorldMeshBuilder.BlendLayerSlots"/> in whole vec4 uniforms.</summary>
        internal const int Slots = 8;

        private WorldSurfaceMaterial[] _materials = new WorldSurfaceMaterial[16];
        private uint[] _pages = new uint[16];
        private uint[] _taken = new uint[16];
        private float[] _layers = new float[16 * Slots];

        public int Count { get; private set; }

        public void Reset()
        {
            Array.Clear(_materials, 0, Count);
            Count = 0;
        }

        /// <summary>The key under which a texture (its page, its layer there and its vertex slot) is drawn with this material.</summary>
        public int Find(WorldSurfaceMaterial material, uint page, int slot, int layer)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)slot, (uint)Slots);
            var bit = 1u << slot;
            for (var key = 0; key < Count; key++)
            {
                if (_pages[key] != page
                    || ((_taken[key] & bit) != 0 && _layers[(key * Slots) + slot] != layer)
                    || (ReferenceEquals(_materials[key], material) == false && _materials[key].Equals(material) == false))
                {
                    continue;
                }

                _taken[key] |= bit;
                _layers[(key * Slots) + slot] = layer;
                return key;
            }

            if (Count == _pages.Length)
            {
                Array.Resize(ref _materials, Count * 2);
                Array.Resize(ref _pages, Count * 2);
                Array.Resize(ref _taken, Count * 2);
                Array.Resize(ref _layers, Count * 2 * Slots);
            }

            _materials[Count] = material;
            _pages[Count] = page;
            _taken[Count] = bit;
            Array.Clear(_layers, Count * Slots, Slots);
            _layers[(Count * Slots) + slot] = layer;
            return Count++;
        }

        /// <summary>The layer each slot of a key reads; 0 for a slot that is not used.</summary>
        public ReadOnlySpan<float> Layers(int key)
        {
            return _layers.AsSpan(key * Slots, Slots);
        }

        /// <summary>One bit for each four slots of which one is used.</summary>
        public uint UsedRows(int key)
        {
            var rows = 0u;
            for (var row = 0; row < Slots / 4; row++)
            {
                rows |= ((_taken[key] >> (row * 4)) & 0xF) != 0 ? 1u << row : 0u;
            }

            return rows;
        }
    }
}
