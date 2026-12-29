using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Numerics;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// The average colour of every texture seen, kept from visit to visit. Lite mode paints a surface with it while its texture
    /// is on the way (<see cref="TextureColorPalette"/>), where the official viewer shows grey.
    /// </summary>
    public sealed class TextureColors
    {
        private const int EntryBytes = 20;

        /// <summary>One record on disk holds so many colours, 5 KB.</summary>
        internal const int BatchSize = 256;

        /// <summary>Some 60 bytes each in memory. The newest are kept.</summary>
        internal const int MaximumLoaded = 100_000;

        private const long MaximumStoreBytes = 8L * 1024 * 1024;

        private readonly ConcurrentDictionary<Guid, uint> _colors = new();
        private readonly Lock _gate = new();
        private readonly List<(Guid Id, uint Color)> _unsaved = [];
        private PackStore? _store;
        private int _serial;

        public static TextureColors Shared { get; } = new();

        public int Count => _colors.Count;

        /// <summary>Changes when a colour becomes known.</summary>
        public int Serial => Volatile.Read(ref _serial);

        /// <summary>Red in the lowest byte, alpha in the highest.</summary>
        public bool TryGet(Guid textureId, out uint color) => _colors.TryGetValue(textureId, out color);

        public bool Knows(Guid textureId) => _colors.ContainsKey(textureId);

        public void Learn(Guid textureId, uint color)
        {
            if (_colors.TryAdd(textureId, color) == false)
            {
                return;
            }

            Interlocked.Increment(ref _serial);
            (Guid, uint)[]? batch = null;
            lock (_gate)
            {
                _unsaved.Add((textureId, color));
                if (_store is not null && _unsaved.Count >= BatchSize)
                {
                    batch = [.. _unsaved];
                    _unsaved.Clear();
                }
            }

            if (batch is not null)
            {
                Save(batch);
            }
        }

        /// <summary>Reads the colours of earlier visits in the background and saves new ones there from now on.</summary>
        public Task OpenAsync(string directory) => Task.Run(() =>
        {
            var store = new PackStore(directory, MaximumStoreBytes);
            // The names of the records are in the order of their making
            foreach (var key in store.Keys().OrderByDescending(static key => key.Id))
            {
                if (_colors.Count >= MaximumLoaded)
                {
                    break;
                }

                if (store.Read(key) is { } record)
                {
                    for (var offset = 0; offset + EntryBytes <= record.Length; offset += EntryBytes)
                    {
                        _colors.TryAdd(new Guid(record.AsSpan(offset, 16)), BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(offset + 16)));
                    }
                }
            }

            Interlocked.Increment(ref _serial);
            lock (_gate)
            {
                _store?.Dispose();
                _store = store;
            }
        });

        /// <summary>Writes what a whole record was still waiting for.</summary>
        public void Flush()
        {
            (Guid, uint)[] batch;
            lock (_gate)
            {
                if (_store is null || _unsaved.Count == 0)
                {
                    return;
                }

                batch = [.. _unsaved];
                _unsaved.Clear();
            }

            Save(batch);
        }

        /// <summary>Forgets all of them, on disk as well.</summary>
        public long Clear()
        {
            _colors.Clear();
            Interlocked.Increment(ref _serial);
            lock (_gate)
            {
                _unsaved.Clear();
                return _store?.Clear() ?? 0;
            }
        }

        private void Save((Guid Id, uint Color)[] batch)
        {
            var record = new byte[batch.Length * EntryBytes];
            for (var index = 0; index < batch.Length; index++)
            {
                var entry = record.AsSpan(index * EntryBytes, EntryBytes);
                batch[index].Id.TryWriteBytes(entry);
                BinaryPrimitives.WriteUInt32LittleEndian(entry[16..], batch[index].Color);
            }

            _store?.TryWrite(new PackKey(Guid.CreateVersion7(), 0), record);
        }

        /// <summary>The average of RGBA pixels. A pixel counts as much as it covers, so the clear part of a leaf has no say.</summary>
        public static uint Average(ReadOnlySpan<byte> rgba)
        {
            ulong red = 0;
            ulong green = 0;
            ulong blue = 0;
            ulong alpha = 0;
            var pixels = rgba.Length / 4;
            for (var offset = 0; offset + 4 <= rgba.Length; offset += 4)
            {
                uint covers = rgba[offset + 3];
                red += rgba[offset] * covers;
                green += rgba[offset + 1] * covers;
                blue += rgba[offset + 2] * covers;
                alpha += covers;
            }

            if (alpha == 0)
            {
                return 0x00808080;
            }

            var half = alpha / 2;
            return (uint)((red + half) / alpha)
                | (uint)((green + half) / alpha) << 8
                | (uint)((blue + half) / alpha) << 16
                | (uint)((alpha + (ulong)pixels / 2) / (ulong)pixels) << 24;
        }

        /// <summary>
        /// The average colour of a finished texture from its smallest mip level, one pixel of a BC1 or BC3 block. False for other
        /// formats and for a chain that ends earlier.
        /// </summary>
        public static bool TryReadAverage(WorldCompressedTexture texture, out uint color)
        {
            color = 0;
            var levels = texture.Levels;
            if (levels.Count == 0
                || BitOperations.Log2((uint)Math.Max(1, Math.Max(texture.Width, texture.Height))) != levels.Count - 1)
            {
                return false;
            }

            ReadOnlySpan<byte> block = levels[^1];
            uint alpha = 255;
            switch (texture.Format)
            {
                case WorldTextureCompression.Bc1 when block.Length == 8:
                    break;
                case WorldTextureCompression.Bc3 when block.Length == 16:
                    var code = block[2] & 7;
                    alpha = AlphaOf(block[0], block[1], code);
                    block = block[8..];
                    break;
                default:
                    return false;
            }

            var first = BinaryPrimitives.ReadUInt16LittleEndian(block);
            var second = BinaryPrimitives.ReadUInt16LittleEndian(block[2..]);
            var index = block[4] & 3;
            var hasFour = texture.Format == WorldTextureCompression.Bc3 || first > second;
            var a = Expand(first);
            var b = Expand(second);
            if (index == 3 && hasFour == false)
            {
                return false;
            }

            var mixed = index switch
            {
                0 => a,
                1 => b,
                2 => hasFour ? ((a * 2) + b) / 3 : (a + b) / 2,
                _ => (a + (b * 2)) / 3,
            };
            color = (uint)MathF.Round(mixed.X) | (uint)MathF.Round(mixed.Y) << 8 | (uint)MathF.Round(mixed.Z) << 16 | alpha << 24;
            return true;

            static Vector3 Expand(ushort packed)
            {
                return new Vector3((packed >> 11) * 255f / 31f, ((packed >> 5) & 63) * 255f / 63f, (packed & 31) * 255f / 31f);
            }

            static uint AlphaOf(int first, int second, int code) => (uint)(code switch
            {
                0 => first,
                1 => second,
                _ when first > second => (((8 - code) * first) + ((code - 1) * second)) / 7,
                6 => 0,
                7 => 255,
                _ => (((6 - code) * first) + ((code - 1) * second)) / 5,
            });
        }
    }

    /// <summary>
    /// The colours a texture on its way can be painted with, one layer of one pixel each in a single texture array. Nothing is uploaded
    /// when a colour becomes known, and all these surfaces share their draws.
    /// </summary>
    public sealed class TextureColorPalette
    {
        private readonly int _reds;
        private readonly int _greens;
        private readonly int _blues;

        public TextureColorPalette(int maximumLayers)
        {
            (_reds, _greens, _blues) = maximumLayers >= 2016 ? (12, 14, 12) : (6, 7, 6);
        }

        public int Count => _reds * _greens * _blues;

        /// <summary>The layer of the nearest colour.</summary>
        public int LayerOf(uint color)
        {
            return (((Step(color & 255, _reds) * _greens) + Step((color >> 8) & 255, _greens)) * _blues) + Step((color >> 16) & 255, _blues);

            static int Step(uint value, int steps) => (int)(((value * (uint)(steps - 1)) + 127) / 255);
        }

        /// <summary>One opaque RGBA pixel for each layer.</summary>
        public byte[] Pixels()
        {
            var pixels = new byte[Count * 4];
            for (var layer = 0; layer < Count; layer++)
            {
                pixels[layer * 4] = (byte)(layer / (_greens * _blues) * 255 / (_reds - 1));
                pixels[(layer * 4) + 1] = (byte)(layer / _blues % _greens * 255 / (_greens - 1));
                pixels[(layer * 4) + 2] = (byte)(layer % _blues * 255 / (_blues - 1));
                pixels[(layer * 4) + 3] = 255;
            }

            return pixels;
        }
    }
}
