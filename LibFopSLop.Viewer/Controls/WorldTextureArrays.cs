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
        /// <summary>
        /// A layer written this often is "seasoned": ANGLE/D3D11 keeps the CPU-side staging copy of each of its mip
        /// levels from then on, and a write is a copy into that plus a GPU copy. Before that every write creates the
        /// staging copies anew, and the second and third also read the old contents back from GPU storage and wait
        /// for the GPU to deliver them. `textureWriteBench`, a 1024 BC1 chain per write on the fixture: first 0.69 ms,
        /// second 3.7 ms, third 2.9 ms, fourth and later 0.07 ms (256: 0.35 / 2.3 / 2.0 / 0.03; 64: 0.26 / 1.5 /
        /// 1.4 / 0.02).
        /// </summary>
        internal const int SeasonedWrites = 3;

        // Freed layers written once or twice, and freed seasoned layers; each oldest first.
        private readonly Queue<int> _free = new();
        private readonly Queue<int> _freeSeasoned = new();
        private readonly byte[] _writes;
        private readonly bool[] _inUse;
        private readonly ushort[] _occupant;
        private int _inUseSeasoned;
        private int _inUseScan;
        private byte[]? _firstBlocks;
        private int _next;

        /// <summary>Bytes kept per mip level of a layer: room for one 4x4 block of any page format.</summary>
        internal const int FirstBlockBytes = 16;

        public WorldTextureArrayPage(WorldTextureArrayClass shape, int capacity, long layerBytes)
        {
            Shape = shape;
            Capacity = capacity;
            LayerBytes = layerBytes;
            _writes = new byte[Math.Max(0, capacity)];
            _inUse = new bool[Math.Max(0, capacity)];
            _occupant = new ushort[Math.Max(0, capacity)];
        }

        /// <summary>The GL texture name; assigned by the renderer once the storage exists.</summary>
        public uint Handle { get; set; }

        /// <summary>The Direct3D texture behind it (<see cref="DirectTextureWriter"/>); zero where OpenGL has to write.</summary>
        public IntPtr DirectTexture;

        public WorldTextureArrayClass Shape { get; }

        public int Capacity { get; }

        public long LayerBytes { get; }

        /// <summary>GPU bytes of the whole page (every layer, used or not).</summary>
        public long Bytes => LayerBytes * Capacity;

        public int Used { get; private set; }

        public int Free => Capacity - Used;

        public bool HasFree => _free.Count > 0 || _freeSeasoned.Count > 0 || _next < Capacity;

        /// <summary>Has freed layers that were written <see cref="SeasonedWrites"/> times or more: the cheapest to write.</summary>
        public bool HasSeasoned => _freeSeasoned.Count > 0;

        /// <summary>Layers written <see cref="SeasonedWrites"/> times or more, free or in use.</summary>
        public int SeasonedLayers { get; private set; }

        /// <summary>Freed seasoned layers: ready for a cheap write.</summary>
        public int ReadySeasoned => _freeSeasoned.Count;

        /// <summary>Has free layers that are not seasoned yet (never written, or freed after one or two writes).</summary>
        public bool HasUnseasonedFree => _free.Count > 0 || _next < Capacity;

        /// <summary>
        /// Takes a free unseasoned layer out of circulation for one seasoning pass (a small write to every mip
        /// level, see WorldViewport.SeasonTextureArrayLayers): a freed layer first, which needs fewer passes, else a
        /// never-written one. The layer counts as neither used nor free until <see cref="EndSeasoning"/>.
        /// </summary>
        public bool TryBeginSeasoning(out int layer, out int earlierWrites)
        {
            if (_free.TryDequeue(out layer) == true)
            {
                earlierWrites = _writes[layer];
                return true;
            }

            if (_next < Capacity)
            {
                layer = _next++;
                earlierWrites = 0;
                return true;
            }

            layer = -1;
            earlierWrites = 0;
            return false;
        }

        /// <summary>Puts a layer back after a seasoning pass; a completed pass counts as one write.</summary>
        public void EndSeasoning(int layer, bool completed)
        {
            if ((uint)layer >= (uint)Capacity)
            {
                throw new ArgumentOutOfRangeException(nameof(layer));
            }

            if (completed == true && _writes[layer] < SeasonedWrites)
            {
                _writes[layer]++;
                if (_writes[layer] == SeasonedWrites)
                {
                    SeasonedLayers++;
                }
            }

            (_writes[layer] >= SeasonedWrites ? _freeSeasoned : _free).Enqueue(layer);
        }

        /// <summary>
        /// Has layers no texture was ever written to. The second and third write of a layer cost ~4x a first write on
        /// ANGLE/D3D11 (each <c>CompressedTexSubImage3D</c> level first copies the old contents back from GPU storage),
        /// so fresh layers are handed out before layers freed after one or two writes.
        /// </summary>
        public bool HasFresh => _next < Capacity;

        /// <summary>Being compacted: takes no new layers while its textures move to other pages of the shape.</summary>
        public bool Draining { get; set; }

        /// <summary>Stopwatch timestamp the drain started.</summary>
        public long DrainStarted { get; set; }

        public bool TryTake(out int layer) => TryTakeForWrite(out layer, out _);

        /// <summary>As <see cref="TryTakeForWrite"/>; <paramref name="fresh"/> is whether the layer was never written.</summary>
        public bool TryTake(out int layer, out bool fresh)
        {
            var taken = TryTakeForWrite(out layer, out var earlierWrites);
            fresh = taken && earlierWrites == 0;
            return taken;
        }

        /// <summary>
        /// Takes a layer for one write, cheapest first: the oldest freed seasoned layer, else a never-written one,
        /// else the oldest freed layer written once or twice. <paramref name="earlierWrites"/> is how often the
        /// layer was written before (counted up to <see cref="SeasonedWrites"/>).
        /// </summary>
        public bool TryTakeForWrite(out int layer, out int earlierWrites)
        {
            if (_freeSeasoned.TryDequeue(out layer) == true)
            {
                earlierWrites = SeasonedWrites;
            }
            else if (_next < Capacity)
            {
                layer = _next++;
                earlierWrites = 0;
            }
            else if (_free.TryDequeue(out layer) == true)
            {
                earlierWrites = _writes[layer];
            }
            else
            {
                layer = -1;
                earlierWrites = 0;
                return false;
            }

            if (earlierWrites < SeasonedWrites)
            {
                _writes[layer] = (byte)(earlierWrites + 1);
                if (earlierWrites + 1 == SeasonedWrites)
                {
                    SeasonedLayers++;
                }
            }

            _inUse[layer] = true;
            _occupant[layer]++;
            if (_writes[layer] >= SeasonedWrites)
            {
                _inUseSeasoned++;
            }

            Used++;
            return true;
        }

        /// <summary>A number that changes each time a layer is taken for a texture.</summary>
        public int Occupant(int layer) => (uint)layer < (uint)Capacity ? _occupant[layer] : -1;

        /// <summary>Whether the layer still holds the texture it held when <see cref="Occupant"/> returned this number.</summary>
        public bool IsOccupant(int layer, int occupant)
        {
            return (uint)layer < (uint)Capacity && _inUse[layer] == true && _occupant[layer] == occupant;
        }

        /// <summary>Layers in use that are not seasoned yet.</summary>
        public int UnseasonedInUse => Used - _inUseSeasoned;

        /// <summary>
        /// Remembers the first block of one mip level of the texture just written into <paramref name="layer"/>.
        /// Writing that block again later changes nothing in the layer but counts as a write, which is how a layer
        /// is seasoned while it is in use (<see cref="TryFindInUseUnseasoned"/>).
        /// </summary>
        public void StoreFirstBlock(int layer, int level, ReadOnlySpan<byte> block)
        {
            if ((uint)layer >= (uint)Capacity || (uint)level >= (uint)Shape.Levels)
            {
                return;
            }

            _firstBlocks ??= new byte[Capacity * Shape.Levels * FirstBlockBytes];
            var target = _firstBlocks.AsSpan(((layer * Shape.Levels) + level) * FirstBlockBytes, FirstBlockBytes);
            target.Clear();
            block.Slice(0, Math.Min(block.Length, FirstBlockBytes)).CopyTo(target);
        }

        /// <summary>The stored first blocks (null before any) and where one level of a layer starts in them.</summary>
        public byte[]? FirstBlocks => _firstBlocks;

        public int FirstBlockOffset(int layer, int level) => ((layer * Shape.Levels) + level) * FirstBlockBytes;

        /// <summary>A layer in use that is not seasoned yet, taking turns through the page.</summary>
        public bool TryFindInUseUnseasoned(out int layer)
        {
            if (UnseasonedInUse > 0 && _firstBlocks is not null)
            {
                for (var step = 0; step < _next; step++)
                {
                    var candidate = (_inUseScan + step) % _next;
                    if (_inUse[candidate] == true && _writes[candidate] < SeasonedWrites)
                    {
                        _inUseScan = candidate + 1;
                        layer = candidate;
                        return true;
                    }
                }
            }

            layer = -1;
            return false;
        }

        /// <summary>Counts one write of every mip level of a layer in use (its own first blocks written again).</summary>
        public void CountInUseWrite(int layer)
        {
            if ((uint)layer >= (uint)Capacity || _inUse[layer] == false || _writes[layer] >= SeasonedWrites)
            {
                return;
            }

            _writes[layer]++;
            if (_writes[layer] == SeasonedWrites)
            {
                SeasonedLayers++;
                _inUseSeasoned++;
            }
        }

        public void Return(int layer)
        {
            if ((uint)layer >= (uint)Capacity || Used == 0)
            {
                throw new ArgumentOutOfRangeException(nameof(layer));
            }

            if (_inUse[layer] == true)
            {
                _inUse[layer] = false;
                if (_writes[layer] >= SeasonedWrites)
                {
                    _inUseSeasoned--;
                }
            }

            (_writes[layer] >= SeasonedWrites ? _freeSeasoned : _free).Enqueue(layer);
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

        /// <summary>
        /// Bytes one page may hold. Pages double, so half of a shape's last page is empty on average; the lite modes stop at
        /// <see cref="LitePageBytes"/>. A 64 MB page also has to fit the texture budget whole: opening one threw out some 4,000
        /// textures nobody was looking at (renderer-todo archive, "Smaller texture pages in the lite modes").
        /// </summary>
        public long PageByteLimit { get; set; } = MaximumPageBytes;

        internal const long LitePageBytes = 16L * 1024 * 1024;

        /// <summary>
        /// Every shape starts at a quarter of the usual size, and a further page is half as large as those there are together
        /// instead of doubling, so that no more than about a third of what was opened for it is empty. A phone shows some 140 textures in 16 shapes, which filled less than
        /// half of their pages (19 of 34 MB empty). It costs a few more bindings, which are only dear on ANGLE.
        /// </summary>
        public bool SmallPages { get; init; }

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

        /// <summary>The fullest non-draining page of the shape that has freed seasoned layers.</summary>
        public WorldTextureArrayPage? FindSeasoned(WorldTextureArrayClass shape)
        {
            if (_pages.TryGetValue(shape, out var pages) == false)
            {
                return null;
            }

            WorldTextureArrayPage? best = null;
            foreach (var page in pages)
            {
                if (page.HasSeasoned == true && page.Draining == false && (best is null || page.Used > best.Used))
                {
                    best = page;
                }
            }

            return best;
        }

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

        private const int SmallPageMinimumLayers = 2;

        /// <summary>Layers of the next page for this shape (doubling page size up to the maximum, or <see cref="SmallPages"/>).</summary>
        public int NextPageCapacity(WorldTextureArrayClass shape, long layerBytes)
        {
            var existing = _pages.TryGetValue(shape, out var pages) ? pages.Count : 0;
            var common = IsCommonShape(shape.Width, shape.Height);
            if (SmallPages == true)
            {
                var together = 0;
                for (var index = 0; index < existing; index++)
                {
                    together += pages![index].Capacity;
                }

                var first = layerBytes <= 0 ? MaximumLayers : (common ? FirstPageBytes : RareFirstPageBytes) / 4 / layerBytes;
                first = Math.Clamp(first, SmallPageMinimumLayers, common ? MaximumLayers : RareFirstPageLayers / 4);
                var most = layerBytes <= 0 ? MaximumLayers : Math.Clamp(PageByteLimit / layerBytes, SmallPageMinimumLayers, MaximumLayers);
                return (int)Math.Min(Math.Max(first, together / 2), most);
            }

            var targetBytes = (common ? FirstPageBytes : RareFirstPageBytes) << Math.Min(existing, 6);
            targetBytes = Math.Min(targetBytes, PageByteLimit);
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
            var seasoned = 0L;
            var seasonedBytes = 0L;
            var ready = 0L;
            var shapes = new List<object>();
            foreach (var (shape, pages) in _pages)
            {
                var shapeUsed = 0;
                var shapeCapacity = 0;
                var shapeSeasoned = 0;
                var shapeReady = 0;
                var shapeDraining = 0;
                foreach (var page in pages)
                {
                    shapeUsed += page.Used;
                    shapeCapacity += page.Capacity;
                    shapeSeasoned += page.SeasonedLayers;
                    shapeReady += page.Draining == true ? 0 : page.ReadySeasoned;
                    shapeDraining += page.Draining == true ? 1 : 0;
                    usedBytes += page.Used * page.LayerBytes;
                    seasoned += page.SeasonedLayers;
                    ready += page.ReadySeasoned;
                    seasonedBytes += page.SeasonedLayers * page.LayerBytes;
                }

                used += shapeUsed;
                capacity += shapeCapacity;
                shapes.Add(new
                {
                    shape = $"0x{shape.InternalFormat:X}:{shape.Width}x{shape.Height}:{shape.Levels}",
                    pages = pages.Count,
                    layers = shapeUsed,
                    capacity = shapeCapacity,
                    // Seasoned layers, and those of them an upload of this shape could take now.
                    seasoned = shapeSeasoned,
                    readySeasoned = shapeReady,
                    drainingPages = shapeDraining,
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
                // Layers written three times or more, for which the driver layer keeps a second copy in system memory.
                seasonedLayers = seasoned,
                seasonedBytes,
                // Of those, free: the next uploads of their shapes take them.
                readySeasonedLayers = ready,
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
