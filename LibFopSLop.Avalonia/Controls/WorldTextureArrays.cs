namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>The shape every layer of one texture array page shares: GL internal format, size and mip count.</summary>
    internal readonly record struct WorldTextureArrayClass(int InternalFormat, int Width, int Height, int Levels);

    /// <summary>
    /// One GL_TEXTURE_2D_ARRAY of base-colour textures of a single shape. Layers are handed out in order, and freed
    /// layers are reused oldest first, so a layer an in-flight frame may still sample is rewritten as late as possible.
    /// </summary>
    internal sealed class WorldTextureArrayPage
    {
        private readonly Queue<int> _free = new();
        private int _next;

        public WorldTextureArrayPage(WorldTextureArrayClass shape, int capacity, long layerBytes)
        {
            Shape = shape;
            Capacity = capacity;
            LayerBytes = layerBytes;
        }

        /// <summary>The GL texture name; assigned by the renderer once the storage exists.</summary>
        public uint Handle { get; set; }

        public WorldTextureArrayClass Shape { get; }

        public int Capacity { get; }

        public long LayerBytes { get; }

        /// <summary>GPU bytes of the whole page (every layer, used or not).</summary>
        public long Bytes => LayerBytes * Capacity;

        public int Used { get; private set; }

        public int Free => Capacity - Used;

        public bool HasFree => _free.Count > 0 || _next < Capacity;

        /// <summary>
        /// Has layers no texture was ever written to. Rewriting a written layer costs ~4x a first write on ANGLE/D3D11
        /// (each <c>CompressedTexSubImage3D</c> level first copies the old contents back from GPU storage), so fresh
        /// layers are handed out before freed ones.
        /// </summary>
        public bool HasFresh => _next < Capacity;

        /// <summary>Being compacted: takes no new layers while its textures move to other pages of the shape.</summary>
        public bool Draining { get; set; }

        /// <summary>Stopwatch timestamp the drain started.</summary>
        public long DrainStarted { get; set; }

        public bool TryTake(out int layer) => TryTake(out layer, out _);

        /// <summary>Takes a never-written layer when one is left, else the oldest freed one.</summary>
        public bool TryTake(out int layer, out bool fresh)
        {
            fresh = _next < Capacity;
            if ((fresh == true && (layer = _next++) >= 0) || _free.TryDequeue(out layer) == true)
            {
                Used++;
                return true;
            }

            layer = -1;
            return false;
        }

        public void Return(int layer)
        {
            if ((uint)layer >= (uint)Capacity || Used == 0)
            {
                throw new ArgumentOutOfRangeException(nameof(layer));
            }

            _free.Enqueue(layer);
            Used--;
        }
    }

    /// <summary>
    /// Pages of base-colour texture arrays (renderer-todo "fewer texture-change events"). At London City four square BC
    /// shapes held 84% of the ~1,200 distinct base textures a main pass draws, and collapsing the base-colour binds
    /// cut scene submission 17 → 8.8 ms: ANGLE charges ~10 µs to a draw after a texture-binding change and ~2–4 µs
    /// after uniform changes only. A page groups one shape so consecutive draws bind it once and select their layer
    /// through <c>uMaterialFlags.x</c>. Pure bookkeeping: the renderer owns the GL objects.
    /// </summary>
    internal sealed class WorldTextureArrayAllocator
    {
        /// <summary>The first page of a shape stays small; later pages double up to the maximum.</summary>
        internal const long FirstPageBytes = 4L * 1024 * 1024;
        internal const long MaximumPageBytes = 64L * 1024 * 1024;
        internal const int MinimumLayers = 4;

        /// <summary>GL_MAX_ARRAY_TEXTURE_LAYERS is at least 256 on every ES 3.0 implementation (2048 on D3D11).</summary>
        internal const int GuaranteedLayers = 256;
        internal const int LayerCeiling = 2048;

        /// <summary>Layers one page may hold; the renderer raises it to the context's limit.</summary>
        public int MaximumLayers { get; set; } = GuaranteedLayers;

        private readonly Dictionary<WorldTextureArrayClass, List<WorldTextureArrayPage>> _pages = [];

        public int PageCount { get; private set; }

        public long PageBytes { get; private set; }

        public long PagesCreated { get; private set; }

        public long PagesDeleted { get; private set; }

        /// <summary>
        /// Power-of-two shapes from 4 to 1024 texels a side. The square 128–1024 shapes hold most base textures and
        /// get full-size pages; the rest (non-square, small) start with small pages (<see cref="IsCommonShape"/>).
        /// They were the ~330 unit-0 binds left per London City pass after the square shapes moved to arrays.
        /// </summary>
        public static bool IsEligibleShape(int width, int height, int levels)
        {
            return levels >= 1
                && width is >= 4 and <= 1024
                && height is >= 4 and <= 1024
                && System.Numerics.BitOperations.IsPow2(width)
                && System.Numerics.BitOperations.IsPow2(height);
        }

        /// <summary>The square 128–1024 shapes, which fill pages quickly.</summary>
        public static bool IsCommonShape(int width, int height)
        {
            return width == height && width is 128 or 256 or 512 or 1024;
        }

        /// <summary>Rare shapes start this small (bytes and layers) and double per page.</summary>
        internal const long RareFirstPageBytes = 1L * 1024 * 1024;
        internal const int RareFirstPageLayers = 32;

        /// <summary>The fullest non-draining page of the shape that still has never-written layers.</summary>
        public WorldTextureArrayPage? FindFresh(WorldTextureArrayClass shape)
        {
            if (_pages.TryGetValue(shape, out var pages) == false)
            {
                return null;
            }

            WorldTextureArrayPage? best = null;
            foreach (var page in pages)
            {
                if (page.HasFresh == true && page.Draining == false && (best is null || page.Used > best.Used))
                {
                    best = page;
                }
            }

            return best;
        }

        public WorldTextureArrayPage? FindFree(WorldTextureArrayClass shape)
        {
            if (_pages.TryGetValue(shape, out var pages) == false)
            {
                return null;
            }

            WorldTextureArrayPage? best = null;
            foreach (var page in pages)
            {
                if (page.HasFree == true && page.Draining == false && (best is null || page.Used > best.Used))
                {
                    best = page;
                }
            }

            return best;
        }

        /// <summary>Layers of the next page for this shape (doubling page size up to the maximum).</summary>
        public int NextPageCapacity(WorldTextureArrayClass shape, long layerBytes)
        {
            var existing = _pages.TryGetValue(shape, out var pages) ? pages.Count : 0;
            var common = IsCommonShape(shape.Width, shape.Height);
            var targetBytes = (common ? FirstPageBytes : RareFirstPageBytes) << Math.Min(existing, 6);
            targetBytes = Math.Min(targetBytes, MaximumPageBytes);
            var layers = layerBytes <= 0 ? MaximumLayers : targetBytes / layerBytes;
            var layerCap = common ? MaximumLayers : Math.Min(MaximumLayers, RareFirstPageLayers << Math.Min(existing, 6));
            return (int)Math.Clamp(layers, Math.Min(MinimumLayers, layerCap), layerCap);
        }

        public WorldTextureArrayPage AddPage(WorldTextureArrayClass shape, long layerBytes)
        {
            var page = new WorldTextureArrayPage(shape, NextPageCapacity(shape, layerBytes), layerBytes);
            if (_pages.TryGetValue(shape, out var pages) == false)
            {
                pages = [];
                _pages[shape] = pages;
            }

            pages.Add(page);
            PageCount++;
            PageBytes += page.Bytes;
            PagesCreated++;
            return page;
        }

        /// <summary>
        /// The page whose removal frees the most bytes among pages that are at most half used, at least
        /// <paramref name="minimumPageBytes"/>, and whose used layers fit in the free layers of the other pages of their
        /// shape (shapes with a drain in progress are skipped). Downscales and evictions leave holes across pages, and a
        /// page only frees memory once it is empty (London City after two bias steps: ~400 of 840 MB of page bytes
        /// unused, which kept the texture budget full and pushed the bias up again).
        /// </summary>
        public WorldTextureArrayPage? SelectDrainCandidate(long minimumPageBytes)
        {
            WorldTextureArrayPage? best = null;
            foreach (var pages in _pages.Values)
            {
                if (pages.Count < 2)
                {
                    continue;
                }

                var free = 0;
                var draining = false;
                foreach (var page in pages)
                {
                    draining |= page.Draining;
                    free += page.Free;
                }

                if (draining == true)
                {
                    continue;
                }

                foreach (var page in pages)
                {
                    if (page.Bytes < minimumPageBytes
                        || page.Used * 2 > page.Capacity
                        || page.Used > free - page.Free)
                    {
                        continue;
                    }

                    if (best is null || page.Bytes > best.Bytes || (page.Bytes == best.Bytes && page.Used < best.Used))
                    {
                        best = page;
                    }
                }
            }

            return best;
        }

        public bool Contains(WorldTextureArrayPage page)
        {
            return _pages.TryGetValue(page.Shape, out var pages) == true && pages.Contains(page);
        }

        public long DrainsStarted { get; set; }

        public long DrainsCompleted { get; set; }

        public long DrainsAbandoned { get; set; }

        public long DrainReclaimedBytes { get; set; }

        /// <summary>Frees one layer; true when the page is now empty (the caller deletes it with <see cref="RemovePage"/>).</summary>
        public static bool Release(WorldTextureArrayPage page, int layer)
        {
            page.Return(layer);
            return page.Used == 0;
        }

        public void RemovePage(WorldTextureArrayPage page)
        {
            if (_pages.TryGetValue(page.Shape, out var pages) == true && pages.Remove(page) == true)
            {
                if (pages.Count == 0)
                {
                    _pages.Remove(page.Shape);
                }

                PageCount--;
                PageBytes -= page.Bytes;
                PagesDeleted++;
            }
        }

        public IEnumerable<WorldTextureArrayPage> Pages()
        {
            foreach (var pages in _pages.Values)
            {
                foreach (var page in pages)
                {
                    yield return page;
                }
            }
        }

        /// <summary>Forgets every page (context loss: the GL names are already gone).</summary>
        public void Clear()
        {
            _pages.Clear();
            PageCount = 0;
            PageBytes = 0;
        }

        public object Snapshot()
        {
            var used = 0L;
            var capacity = 0L;
            var usedBytes = 0L;
            var shapes = new List<object>();
            foreach (var (shape, pages) in _pages)
            {
                var shapeUsed = 0;
                var shapeCapacity = 0;
                foreach (var page in pages)
                {
                    shapeUsed += page.Used;
                    shapeCapacity += page.Capacity;
                    usedBytes += page.Used * page.LayerBytes;
                }

                used += shapeUsed;
                capacity += shapeCapacity;
                shapes.Add(new
                {
                    shape = $"0x{shape.InternalFormat:X}:{shape.Width}x{shape.Height}:{shape.Levels}",
                    pages = pages.Count,
                    layers = shapeUsed,
                    capacity = shapeCapacity,
                    unusedBytes = (shapeCapacity - shapeUsed) * (pages.Count > 0 ? pages[0].LayerBytes : 0),
                    pageUse = string.Join(",", pages.Select(page => $"{page.Used}/{page.Capacity}")),
                });
            }

            return new
            {
                pages = PageCount,
                pageBytes = PageBytes,
                unusedBytes = PageBytes - usedBytes,
                layers = used,
                capacity,
                pagesCreated = PagesCreated,
                pagesDeleted = PagesDeleted,
                drainsStarted = DrainsStarted,
                drainsCompleted = DrainsCompleted,
                drainsAbandoned = DrainsAbandoned,
                drainReclaimedBytes = DrainReclaimedBytes,
                shapes,
            };
        }
    }
}
