using System.Text;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Persists mesh-asset headers and the LOD/skin blocks fetched through HTTP Range, so a warm visit does not re-download
    /// them; LODs and skins are kept as <see cref="PreparedMesh"/>. A <see cref="PackStore"/> with a record for the header and
    /// one for each block, so that nothing is read again to add a block.
    /// <para>
    /// Up to 2026-12 each asset was a file of its own (<c>*.meshblocks</c>). Those are still read, and a file that is read goes
    /// into the store and is deleted.
    /// </para>
    /// </summary>
    public sealed class MeshBlockDiskCache : IDisposable
    {
        private const long DefaultMaximumBytes = 768L * 1024 * 1024;
        private const int MaximumHeaderBytes = 64 * 1024;
        private const int MaximumBlockBytes = 32 * 1024 * 1024;
        private const int MaximumBlocks = 32;
        private const int MaximumFileBytes = MaximumHeaderBytes + (MaximumBlocks * MaximumBlockBytes);
        private const int HeaderKind = 0;
        /// <summary>Added to a block's kind when it is a <see cref="PreparedMesh"/>, which goes before the asset's own form.</summary>
        private const int PreparedKind = 16;
        private static readonly byte[] s_magic = "LFMB1\0\0\0"u8.ToArray();
        /// <summary>The place in this list, from 1, is a block's kind in the store: only ever add at the end.</summary>
        private static readonly string[] s_blockNames = ["lowest_lod", "low_lod", "medium_lod", "high_lod", "skin", "physics_convex", "physics_mesh"];

        private readonly string _directory;
        private readonly PackStore _store;
        private readonly OldCacheFiles _oldFiles;

        public MeshBlockDiskCache(string? directory = null, long maximumBytes = DefaultMaximumBytes)
        {
            _directory = directory
                ?? Environment.GetEnvironmentVariable("LIBFOPSLOP_MESH_BLOCK_CACHE_DIR")
                ?? Path.Combine(ViewerPaths.RootDirectory, "mesh-blocks", "v1");
            MaximumBytes = maximumBytes;
            _store = new PackStore(_directory, maximumBytes);
            _oldFiles = new OldCacheFiles(_store, _directory, "*.meshblocks", CacheFileKind.MeshBlocks, ReadOldName, MoveOldFile);
        }

        public long MaximumBytes { get; }

        public long Measure() => _store.Bytes + _oldFiles.Bytes;

        public long Clear() => _store.Clear() + _oldFiles.Clear();

        public void Dispose() => _store.Dispose();

        /// <summary>Only the asset's header, or null.</summary>
        public byte[]? TryReadHeader(Guid assetId)
        {
            _oldFiles.TakeOver(new PackKey(assetId, HeaderKind));
            return _store.Read(new PackKey(assetId, HeaderKind));
        }

        /// <summary>
        /// Reads an asset's cached blocks, or null; with <paramref name="meshLod"/> given only those a decode at that LOD uses
        /// (the LOD's block and the skin). The files are open already, so this is one read for each.
        /// </summary>
        public SecondLifeMeshBlockSet? TryRead(Guid assetId, int? meshLod = null) =>
            TryRead(assetId, meshLod is { } lod ? _ => lod : null);

        /// <summary>As the other, with the LOD chosen once the header is read, so that no blocks are read for one not wanted after all.</summary>
        public SecondLifeMeshBlockSet? TryRead(Guid assetId, Func<SecondLifeMeshLayout, int>? chooseLod)
        {
            if (TryReadHeader(assetId) is not { } header)
            {
                return null;
            }

            // With a LOD given: the first of its candidate blocks the asset has, as the decoder chooses it.
            string? wantedLod = null;
            if (chooseLod is not null
                && SecondLifeAssetMeshDecoder.TryReadLayout(header, out var layout)
                && layout is not null)
            {
                foreach (var candidate in SecondLifeAssetMeshDecoder.GetLodBlockNames(chooseLod(layout)))
                {
                    if (layout.Blocks.ContainsKey(candidate))
                    {
                        wantedLod = candidate;
                        break;
                    }
                }
            }

            var blocks = new Dictionary<string, byte[]>(2, StringComparer.Ordinal);
            for (var index = 0; index < s_blockNames.Length; index++)
            {
                var name = s_blockNames[index];
                if (wantedLod is not null && name != wantedLod && name != "skin")
                {
                    continue;
                }

                if ((_store.Read(new PackKey(assetId, index + 1 + PreparedKind)) ?? _store.Read(new PackKey(assetId, index + 1))) is { } block)
                {
                    blocks[name] = block;
                }
            }

            return new SecondLifeMeshBlockSet(header, blocks);
        }

        /// <summary>
        /// Adds the given blocks to what is kept of the asset. An asset never changes, so a block is news only when there is none
        /// or not its prepared form.
        /// </summary>
        public void Write(Guid assetId, SecondLifeMeshBlockSet blockSet)
        {
            ArgumentNullException.ThrowIfNull(blockSet);
            if (assetId == Guid.Empty || blockSet.Header.Length == 0 || blockSet.Header.Length > MaximumHeaderBytes)
            {
                return;
            }

            _oldFiles.TakeOver(new PackKey(assetId, HeaderKind));
            if (Store(assetId, blockSet) == false)
            {
                DiagnosticsHub.Record("mesh-blocks", "Mesh block cache write failed.", new { assetId, message = _store.LastFailure });
            }

            _oldFiles.Trim();
        }

        private bool Store(Guid assetId, SecondLifeMeshBlockSet blockSet)
        {
            var isStored = true;
            foreach (var (name, block) in blockSet.Blocks)
            {
                var kind = Array.IndexOf(s_blockNames, name) + 1;
                if (kind == 0 || block.Length > MaximumBlockBytes)
                {
                    continue;
                }

                var prepared = new PackKey(assetId, kind + PreparedKind);
                var plain = new PackKey(assetId, kind);
                if (_store.Contains(prepared))
                {
                    continue;
                }

                if (PreparedMesh.IsPrepared(block))
                {
                    isStored &= _store.TryWrite(prepared, block);
                }
                else if (_store.Contains(plain) == false)
                {
                    isStored &= _store.TryWrite(plain, block);
                }
            }

            // Last: without a header nothing is looked for
            var header = new PackKey(assetId, HeaderKind);
            return (_store.Contains(header) || _store.TryWrite(header, blockSet.Header)) && isStored;
        }

        private static bool ReadOldName(string name, out PackKey key)
        {
            var isAsset = Guid.TryParseExact(Path.GetFileNameWithoutExtension(name.AsSpan()), "N", out var assetId);
            key = new PackKey(assetId, HeaderKind);
            return isAsset;
        }

        /// <summary>One that does not parse never will, and goes.</summary>
        private bool MoveOldFile(PackKey key, byte[] contents) => ReadOldFile(contents) is not { } blockSet || Store(key.Id, blockSet);

        private static SecondLifeMeshBlockSet? ReadOldFile(byte[] contents)
        {
            try
            {
                using var stream = new MemoryStream(contents, writable: false);
                if (stream.Length <= s_magic.Length || stream.Length > MaximumFileBytes)
                {
                    return null;
                }

                using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
                if (reader.ReadBytes(s_magic.Length).AsSpan().SequenceEqual(s_magic) == false)
                {
                    return null;
                }

                var headerLength = reader.ReadInt32();
                if (headerLength <= 0 || headerLength > MaximumHeaderBytes)
                {
                    return null;
                }

                var header = reader.ReadBytes(headerLength);
                var count = reader.ReadInt32();
                if (count < 0 || count > MaximumBlocks)
                {
                    return null;
                }

                var blocks = new Dictionary<string, byte[]>(count, StringComparer.Ordinal);
                for (var index = 0; index < count; index++)
                {
                    var name = reader.ReadString();
                    var length = reader.ReadInt32();
                    if (length < 0 || length > stream.Length - stream.Position)
                    {
                        return null;
                    }

                    blocks[name] = reader.ReadBytes(length);
                }

                return new SecondLifeMeshBlockSet(header, blocks);
            }
            catch (Exception exception) when (exception is EndOfStreamException or FormatException or ArgumentException or InvalidDataException)
            {
                // A damaged name prefix (BinaryReader.ReadString) or a file that ends early
                return null;
            }
        }
    }
}
