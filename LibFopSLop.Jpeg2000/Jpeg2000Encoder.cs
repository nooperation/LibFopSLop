// Lossless JPEG 2000 encoder; Jpeg2000Encoder.Lossy.cs has the lossy one. The MQ coder, packet-header bit writer, tag trees, packet header layout,
// reversible 5/3 forward transform, RCT and marker values follow OpenJPEG's encoder (mqc.c, bio.c, tgt.c, t2.c,
// dwt.c, mct.c, j2k.c; see docs/jpeg2000-upstream.md); tier-1 implements the same EBCOT passes and contexts as t1.c.
// Copyright (c) 2002-2014, Universite catholique de Louvain (UCL), Belgium, and the OpenJPEG contributors.
// SPDX-License-Identifier: BSD-2-Clause (see LICENSE-OpenJPEG.txt)

using System.Buffers.Binary;

namespace LibFopSLop.Jpeg2000;

/// <summary>
/// Encodes 8-bit images as a raw JPEG 2000 codestream (J2C): one tile, reversible 5/3 wavelet, RCT for three or more
/// components, 64×64 code-blocks, one quality layer, LRCP order, no precinct partition, no SOP/EPH markers. The
/// output is lossless and decodes with any conforming decoder. <see cref="Encode"/> keeps to a size instead.
/// </summary>
public static partial class Jpeg2000Encoder
{
    private const int CodeBlockExponent = 6; // 64×64
    private const int MinimumGuardBits = 2;
    private const int Precision = 8;

    // Tier-1 context numbers (t1.h).
    private const int CtxSc = 9;
    private const int CtxMag = 14;
    private const int CtxAgg = 17;
    private const int CtxUni = 18;
    private const int ContextCount = 19;

    /// <summary>
    /// Encodes interleaved 8-bit samples (<paramref name="components"/> per pixel) losslessly; the first three
    /// components go through the reversible colour transform when there are at least three.
    /// <paramref name="decompositionLevels"/> defaults to OpenJPEG's five, reduced for small images.
    /// </summary>
    public static byte[] EncodeLossless(
        ReadOnlySpan<byte> pixels,
        int width,
        int height,
        int components,
        int? decompositionLevels = null)
    {
        CheckInput(pixels, width, height, components);
        var levels = decompositionLevels ?? DefaultLevels(width, height);
        levels = Math.Clamp(levels, 0, 32);
        var useMct = components >= 3;

        // DC level shift, then the forward RCT on the first three components (mct.c opj_mct_encode).
        var planes = new int[components][];
        for (var component = 0; component < components; component++)
        {
            var plane = new int[width * height];
            for (var index = 0; index < plane.Length; index++)
            {
                plane[index] = pixels[(index * components) + component] - (1 << (Precision - 1));
            }

            planes[component] = plane;
        }

        if (useMct)
        {
            var red = planes[0];
            var green = planes[1];
            var blue = planes[2];
            for (var index = 0; index < red.Length; index++)
            {
                var r = red[index];
                var g = green[index];
                var b = blue[index];
                red[index] = (r + (g * 2) + b) >> 2;
                green[index] = b - g;
                blue[index] = r - g;
            }
        }

        foreach (var plane in planes)
        {
            ForwardDwt53(plane, width, height, levels);
        }

        // Tier-1 every code-block of every band, keeping the per-resolution packet inputs.
        var resolutionCount = levels + 1;
        var coded = EncodeBlocks(planes, width, height, levels);

        // Guard bits: OpenJPEG's default two, raised if a band (RCT chroma, high-pass gain) needs more planes.
        var guardBits = MinimumGuardBits;
        foreach (var componentBands in coded)
        {
            foreach (var resolutionBands in componentBands)
            {
                foreach (var band in resolutionBands)
                {
                    foreach (var block in band.Blocks)
                    {
                        guardBits = Math.Max(guardBits, block.NumBps - (Precision + Gain(band.Orient)) + 1);
                    }
                }
            }
        }

        foreach (var componentBands in coded)
        {
            foreach (var resolutionBands in componentBands)
            {
                foreach (var band in resolutionBands)
                {
                    band.BandNumBps = Precision + Gain(band.Orient) + guardBits - 1;
                }
            }
        }

        // Tier-2: one packet per (layer 0, resolution, component, precinct 0), LRCP.
        var body = new ByteSink(width * height * components);
        for (var resolution = 0; resolution < resolutionCount; resolution++)
        {
            for (var component = 0; component < components; component++)
            {
                EncodePacket(body, coded[component][resolution], 0);
            }
        }

        var bandSteps = new ushort[(3 * levels) + 1];
        for (var band = 0; band < bandSteps.Length; band++)
        {
            bandSteps[band] = (ushort)(Precision + Gain(band == 0 ? 0 : ((band - 1) % 3) + 1));
        }

        return WriteCodestream(width, height, components, levels, useMct, guardBits, layers: 1, reversible: true, bandSteps, body);
    }

    private static void CheckInput(ReadOnlySpan<byte> pixels, int width, int height, int components)
    {
        if (width <= 0 || height <= 0 || width > 16384 || height > 16384)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Dimensions must be 1–16384.");
        }

        if (components is < 1 or > 255)
        {
            throw new ArgumentOutOfRangeException(nameof(components), "1–255 components are supported.");
        }

        if (pixels.Length < (long)width * height * components)
        {
            throw new ArgumentException("The pixel buffer is too small.", nameof(pixels));
        }
    }

    private static int DefaultLevels(int width, int height) => Math.Min(5, FloorLog2(Math.Min(width, height)));

    // ---------------------------------------------------------------------------------------------------------
    // Codestream

    /// <param name="bandSteps">Per band the exponent alone (reversible), or exponent and mantissa.</param>
    private static byte[] WriteCodestream(
        int width, int height, int components, int levels, bool useMct, int guardBits, int layers, bool reversible, ushort[] bandSteps, ByteSink body)
    {
        var output = new ByteSink(body.Length + 256);
        output.WriteUInt16(0xFF4F); // SOC

        output.WriteUInt16(0xFF51); // SIZ
        output.WriteUInt16((ushort)(38 + (3 * components)));
        output.WriteUInt16(0); // Rsiz
        output.WriteUInt32((uint)width);
        output.WriteUInt32((uint)height);
        output.WriteUInt32(0);
        output.WriteUInt32(0);
        output.WriteUInt32((uint)width); // one tile
        output.WriteUInt32((uint)height);
        output.WriteUInt32(0);
        output.WriteUInt32(0);
        output.WriteUInt16((ushort)components);
        for (var component = 0; component < components; component++)
        {
            output.WriteByte(Precision - 1); // unsigned, 8 bits
            output.WriteByte(1);
            output.WriteByte(1);
        }

        output.WriteUInt16(0xFF52); // COD
        output.WriteUInt16(12);
        output.WriteByte(0); // Scod: default precincts, no SOP/EPH
        output.WriteByte(reversible ? (byte)0 : (byte)1); // LRCP, or RLCP: a part from the start is a smaller picture
        output.WriteUInt16((ushort)layers);
        output.WriteByte(useMct ? (byte)1 : (byte)0);
        output.WriteByte((byte)levels);
        output.WriteByte(CodeBlockExponent - 2);
        output.WriteByte(CodeBlockExponent - 2);
        output.WriteByte(0); // code-block style
        output.WriteByte(reversible ? (byte)1 : (byte)0); // 5/3 or 9/7

        output.WriteUInt16(0xFF5C); // QCD: no quantization, or a step for each band
        output.WriteUInt16((ushort)(3 + (bandSteps.Length * (reversible ? 1 : 2))));
        output.WriteByte((byte)((guardBits << 5) | (reversible ? 0 : 2)));
        foreach (var step in bandSteps)
        {
            if (reversible)
            {
                output.WriteByte((byte)(step << 3));
            }
            else
            {
                output.WriteUInt16(step);
            }
        }

        output.WriteUInt16(0xFF90); // SOT
        output.WriteUInt16(10);
        output.WriteUInt16(0); // tile 0
        output.WriteUInt32((uint)(12 + 2 + body.Length)); // Psot: SOT segment + SOD + data
        output.WriteByte(0);
        output.WriteByte(1);
        output.WriteUInt16(0xFF93); // SOD
        output.Write(body.Span);
        output.WriteUInt16(0xFFD9); // EOC
        return output.ToArray();
    }

    private static int Gain(int orient) => orient == 0 ? 0 : orient == 3 ? 2 : 1;

    // ---------------------------------------------------------------------------------------------------------
    // Reversible 5/3 forward transform (dwt.c, tile origin 0: every sequence starts on an even sample)

    private static void ForwardDwt53(int[] plane, int width, int height, int levels)
    {
        var scratch = new int[Math.Max(width, height)];
        var column = new int[height];
        var levelWidth = width;
        var levelHeight = height;
        for (var level = 0; level < levels; level++)
        {
            // Vertical pass first, then horizontal, mirroring the decoder's horizontal-then-vertical inverse.
            for (var x = 0; x < levelWidth; x++)
            {
                for (var y = 0; y < levelHeight; y++)
                {
                    column[y] = plane[(y * width) + x];
                }

                ForwardLift(column.AsSpan(0, levelHeight), scratch);
                for (var y = 0; y < levelHeight; y++)
                {
                    plane[(y * width) + x] = column[y];
                }
            }

            for (var y = 0; y < levelHeight; y++)
            {
                ForwardLift(plane.AsSpan(y * width, levelWidth), scratch);
            }

            levelWidth = (levelWidth + 1) >> 1;
            levelHeight = (levelHeight + 1) >> 1;
        }
    }

    /// <summary>opj_dwt_encode_and_deinterleave_h_one_row (5/3, even): lowpass first, then highpass, in place.</summary>
    private static void ForwardLift(Span<int> row, int[] tmp)
    {
        var width = row.Length;
        if (width <= 1)
        {
            return;
        }

        var sn = (width + 1) >> 1;
        var dn = width - sn;
        int i;
        for (i = 0; i < sn - 1; i++)
        {
            tmp[sn + i] = row[(2 * i) + 1] - ((row[i * 2] + row[(i + 1) * 2]) >> 1);
        }

        if ((width % 2) == 0)
        {
            tmp[sn + i] = row[(2 * i) + 1] - row[i * 2];
        }

        row[0] += (tmp[sn] + tmp[sn] + 2) >> 2;
        for (i = 1; i < dn; i++)
        {
            row[i] = row[2 * i] + ((tmp[sn + (i - 1)] + tmp[sn + i] + 2) >> 2);
        }

        if ((width % 2) == 1)
        {
            row[i] = row[2 * i] + ((tmp[sn + (i - 1)] + tmp[sn + (i - 1)] + 2) >> 2);
        }

        tmp.AsSpan(sn, dn).CopyTo(row.Slice(sn));
    }

    // ---------------------------------------------------------------------------------------------------------
    // Bands and code-blocks

    private sealed class CodeBlock
    {
        public int NumBps;
        public byte[] Data = [];
        /// <summary>For each pass, the bytes that decode up to its end and the squared error it has removed so far.</summary>
        public int[] PassRates = [];
        public double[] PassGains = [];
        /// <summary>For each layer, the passes in it and those before it.</summary>
        public int[] LayerPasses = [0];
        public int LengthBits;

        public int PassesBefore(int layer) => layer == 0 ? 0 : LayerPasses[layer - 1];

        public int RateBefore(int layer) => PassesBefore(layer) is > 0 and var passes ? PassRates[passes - 1] : 0;
    }

    private sealed class BandBlocks
    {
        public int BandNumBps;
        public int Orient;
        public int BlocksWide;
        public int BlocksHigh;
        public CodeBlock[] Blocks = [];
        public bool Empty;
        public int OriginX;
        public int OriginY;
        public int Width;
        public int Height;
        public TagTreeEncoder? Inclusion;
        public TagTreeEncoder? ZeroPlanes;
    }

    /// <summary>The coded bands by component and resolution.</summary>
    private static BandBlocks[][][] EncodeBlocks(int[][] planes, int width, int height, int levels)
    {
        var coded = new BandBlocks[planes.Length][][];
        var jobs = new List<(int Component, BandBlocks Band, int Block)>();
        for (var component = 0; component < planes.Length; component++)
        {
            coded[component] = new BandBlocks[levels + 1][];
            for (var resolution = 0; resolution <= levels; resolution++)
            {
                var bands = coded[component][resolution] = LayOutBands(width, height, levels, resolution);
                foreach (var band in bands)
                {
                    for (var block = 0; block < band.Blocks.Length; block++)
                    {
                        jobs.Add((component, band, block));
                    }
                }
            }
        }

        Parallel.For(
            0,
            jobs.Count,
            static () => new Tier1Encoder(),
            (index, _, encoder) =>
            {
                const int size = 1 << CodeBlockExponent;
                var (component, band, block) = jobs[index];
                var x = block % band.BlocksWide * size;
                var y = block / band.BlocksWide * size;
                band.Blocks[block] = encoder.Encode(
                    planes[component], width, band.OriginX + x, band.OriginY + y, Math.Min(size, band.Width - x), Math.Min(size, band.Height - y), band.Orient);
                return encoder;
            },
            static _ => { });
        return coded;
    }

    private static BandBlocks[] LayOutBands(int width, int height, int levels, int resolution)
    {
        if (resolution == 0)
        {
            return [LayOutBand(0, 0, CeilShift(width, levels), CeilShift(height, levels), orient: 0)];
        }

        // Decomposition level n of this resolution; the low part of level n − 1 has the sizes below.
        var n = levels - resolution + 1;
        var parentWidth = CeilShift(width, n - 1);
        var parentHeight = CeilShift(height, n - 1);
        var lowW = (parentWidth + 1) >> 1;
        var lowH = (parentHeight + 1) >> 1;
        var highW = parentWidth - lowW;
        var highH = parentHeight - lowH;
        return
        [
            LayOutBand(lowW, 0, highW, lowH, orient: 1),
            LayOutBand(0, lowH, lowW, highH, orient: 2),
            LayOutBand(lowW, lowH, highW, highH, orient: 3),
        ];
    }

    private static BandBlocks LayOutBand(int originX, int originY, int bandWidth, int bandHeight, int orient)
    {
        if (bandWidth <= 0 || bandHeight <= 0)
        {
            return new BandBlocks { Empty = true, Orient = orient };
        }

        const int size = 1 << CodeBlockExponent;
        var blocksWide = (bandWidth + size - 1) / size;
        var blocksHigh = (bandHeight + size - 1) / size;
        return new BandBlocks
        {
            Orient = orient,
            BlocksWide = blocksWide,
            BlocksHigh = blocksHigh,
            Blocks = new CodeBlock[blocksWide * blocksHigh],
            OriginX = originX,
            OriginY = originY,
            Width = bandWidth,
            Height = bandHeight,
        };
    }

    private static int CeilShift(int value, int shift) => (int)(((long)value + (1L << shift) - 1) >> shift);

    private static int FloorLog2(int value)
    {
        var log = 0;
        while (value > 1)
        {
            value >>= 1;
            log++;
        }

        return log;
    }

    // ---------------------------------------------------------------------------------------------------------
    // Tier-2 (t2.c opj_t2_encode_packet)

    /// <summary>
    /// Writes what one layer adds to one resolution, and returns its size. The layers of a resolution must come in order:
    /// later headers build on earlier ones. Without <paramref name="output"/> it only measures.
    /// </summary>
    private static int EncodePacket(ByteSink? output, BandBlocks[] bands, int layer)
    {
        var header = new BitWriter();
        header.PutBit(1); // non-empty packet (OpenJPEG never writes empty-packet headers)
        foreach (var band in bands)
        {
            if (band.Empty)
            {
                continue;
            }

            if (layer == 0)
            {
                band.Inclusion = new TagTreeEncoder(band.BlocksWide, band.BlocksHigh);
                band.ZeroPlanes = new TagTreeEncoder(band.BlocksWide, band.BlocksHigh);
                for (var index = 0; index < band.Blocks.Length; index++)
                {
                    band.ZeroPlanes.SetValue(index, band.BandNumBps - band.Blocks[index].NumBps);
                }
            }

            for (var index = 0; index < band.Blocks.Length; index++)
            {
                if (band.Blocks[index].PassesBefore(layer) == 0 && band.Blocks[index].PassesBefore(layer + 1) > 0)
                {
                    band.Inclusion!.SetValue(index, layer);
                }
            }

            for (var index = 0; index < band.Blocks.Length; index++)
            {
                var block = band.Blocks[index];
                var before = block.PassesBefore(layer);
                var passes = block.PassesBefore(layer + 1) - before;
                if (before == 0)
                {
                    band.Inclusion!.Encode(header, index, layer + 1);
                }
                else
                {
                    header.PutBit(passes > 0 ? 1 : 0);
                }

                if (passes == 0)
                {
                    continue;
                }

                if (before == 0)
                {
                    block.LengthBits = 3;
                    band.ZeroPlanes!.Encode(header, index, 999);
                }

                PutNumPasses(header, passes);
                // One codeword segment (code-block style 0): the length covers every pass.
                var length = block.RateBefore(layer + 1) - block.RateBefore(layer);
                var passBits = FloorLog2(passes);
                var increment = Math.Max(0, FloorLog2(length) + 1 - (block.LengthBits + passBits));
                for (var bit = 0; bit < increment; bit++)
                {
                    header.PutBit(1);
                }

                header.PutBit(0);
                block.LengthBits += increment;
                header.Write((uint)length, block.LengthBits + passBits);
            }
        }

        header.Flush();
        output?.Write(header.Span);
        var written = header.Span.Length;
        foreach (var band in bands)
        {
            if (band.Empty)
            {
                continue;
            }

            foreach (var block in band.Blocks)
            {
                var start = block.RateBefore(layer);
                var length = block.RateBefore(layer + 1) - start;
                output?.Write(block.Data.AsSpan(start, length));
                written += length;
            }
        }

        return written;
    }

    /// <summary>opj_t2_putnumpasses.</summary>
    private static void PutNumPasses(BitWriter writer, int n)
    {
        if (n == 1)
        {
            writer.PutBit(0);
        }
        else if (n == 2)
        {
            writer.Write(2, 2);
        }
        else if (n <= 5)
        {
            writer.Write((uint)(0xc | (n - 3)), 4);
        }
        else if (n <= 36)
        {
            writer.Write((uint)(0x1e0 | (n - 6)), 9);
        }
        else
        {
            writer.Write((uint)(0xff80 | (n - 37)), 16);
        }
    }

    /// <summary>opj_bio_t (encoder): packet-header bits with a stuffed zero after every 0xFF byte.</summary>
    private sealed class BitWriter
    {
        private readonly ByteSink _bytes = new(64);
        private uint _buffer;
        private int _count = 8;

        public ReadOnlySpan<byte> Span => _bytes.Span;

        private void ByteOut()
        {
            _buffer = (_buffer << 8) & 0xffff;
            _count = _buffer == 0xff00 ? 7 : 8;
            _bytes.WriteByte((byte)(_buffer >> 8));
        }

        public void PutBit(int bit)
        {
            if (_count == 0)
            {
                ByteOut();
            }

            _count--;
            _buffer |= (uint)bit << _count;
        }

        public void Write(uint value, int bits)
        {
            for (var i = bits - 1; i >= 0; i--)
            {
                PutBit((int)((value >> i) & 1));
            }
        }

        /// <summary>opj_bio_flush.</summary>
        public void Flush()
        {
            ByteOut();
            if (_count == 7)
            {
                ByteOut();
            }
        }
    }

    /// <summary>opj_tgt_tree_t encoder side (tgt.c create/reset/setvalue/encode).</summary>
    private sealed class TagTreeEncoder
    {
        private readonly int[] _parent;
        private readonly int[] _value;
        private readonly int[] _low;
        private readonly bool[] _known;
        private readonly int[] _stack = new int[32];

        public TagTreeEncoder(int leavesWide, int leavesHigh)
        {
            Span<int> nplh = stackalloc int[32];
            Span<int> nplv = stackalloc int[32];
            nplh[0] = leavesWide;
            nplv[0] = leavesHigh;
            var levels = 0;
            var nodes = 0;
            int n;
            do
            {
                n = nplh[levels] * nplv[levels];
                nplh[levels + 1] = (nplh[levels] + 1) / 2;
                nplv[levels + 1] = (nplv[levels] + 1) / 2;
                nodes += n;
                ++levels;
            }
            while (n > 1);

            _parent = new int[nodes];
            _value = new int[nodes];
            _low = new int[nodes];
            _known = new bool[nodes];
            var node = 0;
            var parentNode = leavesWide * leavesHigh;
            var parentNode0 = parentNode;
            for (var i = 0; i < levels - 1; ++i)
            {
                for (var j = 0; j < nplv[i]; ++j)
                {
                    var k = nplh[i];
                    while (--k >= 0)
                    {
                        _parent[node++] = parentNode;
                        if (--k >= 0)
                        {
                            _parent[node++] = parentNode;
                        }

                        ++parentNode;
                    }

                    if ((j & 1) != 0 || j == nplv[i] - 1)
                    {
                        parentNode0 = parentNode;
                    }
                    else
                    {
                        parentNode = parentNode0;
                        parentNode0 += nplh[i];
                    }
                }
            }

            _parent[node] = -1;
            Array.Fill(_value, 999);
        }

        public void SetValue(int leaf, int value)
        {
            var node = leaf;
            while (node >= 0 && _value[node] > value)
            {
                _value[node] = value;
                node = _parent[node];
            }
        }

        public void Encode(BitWriter writer, int leaf, int threshold)
        {
            var depth = 0;
            var node = leaf;
            while (_parent[node] >= 0)
            {
                _stack[depth++] = node;
                node = _parent[node];
            }

            var low = 0;
            for (;;)
            {
                if (low > _low[node])
                {
                    _low[node] = low;
                }
                else
                {
                    low = _low[node];
                }

                while (low < threshold)
                {
                    if (low >= _value[node])
                    {
                        if (_known[node] == false)
                        {
                            writer.PutBit(1);
                            _known[node] = true;
                        }

                        break;
                    }

                    writer.PutBit(0);
                    ++low;
                }

                _low[node] = low;
                if (depth == 0)
                {
                    break;
                }

                node = _stack[--depth];
            }
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // Tier-1 (EBCOT bit-plane coding, code-block style 0)

    private sealed class Tier1Encoder
    {
        private const int Size = 1 << CodeBlockExponent;
        private const int Stride = Size + 2;
        private readonly int[] _magnitude = new int[Stride * (Size + 2)];
        private readonly bool[] _negative = new bool[Stride * (Size + 2)];
        private readonly bool[] _significant = new bool[Stride * (Size + 2)];
        private readonly bool[] _visited = new bool[Stride * (Size + 2)];
        private readonly bool[] _refined = new bool[Stride * (Size + 2)];
        private readonly MqEncoder _mq = new();
        // Squared error removed so far, in quantized steps, against what a decoder makes of the passes it has
        private double _gain;

        public CodeBlock Encode(int[] plane, int planeStride, int x0, int y0, int width, int height, int orient)
        {
            Array.Clear(_significant);
            Array.Clear(_visited);
            Array.Clear(_refined);
            Array.Clear(_negative);
            var maximum = 0;
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var value = plane[((y0 + y) * planeStride) + x0 + x];
                    var index = Index(x, y);
                    _magnitude[index] = Math.Abs(value);
                    _negative[index] = value < 0;
                    maximum = Math.Max(maximum, Math.Abs(value));
                }
            }

            var numBps = maximum == 0 ? 0 : FloorLog2(maximum) + 1;
            if (numBps == 0)
            {
                return new CodeBlock();
            }

            _mq.Init(width * height);
            _gain = 0;
            var passes = (3 * numBps) - 2;
            var rates = new int[passes];
            var gains = new double[passes];
            var pass = 0;
            for (var plane2 = numBps - 1; plane2 >= 0; plane2--)
            {
                if (plane2 != numBps - 1)
                {
                    SignificancePass(width, height, plane2, orient);
                    EndPass(rates, gains, pass++);
                    RefinementPass(width, height, plane2);
                    EndPass(rates, gains, pass++);
                }

                CleanupPass(width, height, plane2, orient);
                EndPass(rates, gains, pass++);
            }

            _mq.Flush();
            var data = _mq.Buffer;
            // The end of opj_t1_encode_cblk: no pass needs more than a later one, and none ends with 0xFF
            var last = data.Length;
            for (pass = passes - 1; pass >= 0; pass--)
            {
                last = rates[pass] = Math.Min(rates[pass], last);
            }

            for (pass = 0; pass < passes - 1; pass++)
            {
                if (rates[pass] > 0 && data[rates[pass] - 1] == 0xFF)
                {
                    rates[pass]--;
                }
            }

            rates[^1] = data.Length;
            return new CodeBlock
            {
                NumBps = numBps,
                Data = data,
                PassRates = rates,
                PassGains = gains,
                LayerPasses = [passes],
            };
        }

        private void EndPass(int[] rates, double[] gains, int pass)
        {
            rates[pass] = _mq.TruncationLength;
            gains[pass] = _gain;
        }

        private void NoteSignificant(int index, int bitPlane)
        {
            var value = _magnitude[index] + 0.5;
            var left = value - (1.5 * (1 << bitPlane));
            _gain += (value * value) - (left * left);
        }

        private void NoteRefined(int index, int bitPlane)
        {
            var magnitude = _magnitude[index];
            var before = magnitude + 0.5 - (((magnitude >> (bitPlane + 1)) + 0.5) * (1 << (bitPlane + 1)));
            var left = magnitude + 0.5 - (((magnitude >> bitPlane) + 0.5) * (1 << bitPlane));
            _gain += (before * before) - (left * left);
        }

        private static int Index(int x, int y) => ((y + 1) * Stride) + x + 1;

        private int Sig(int index) => _significant[index] ? 1 : 0;

        private int ZeroContext(int index, int orient)
        {
            var h = Sig(index - 1) + Sig(index + 1);
            var v = Sig(index - Stride) + Sig(index + Stride);
            var d = Sig(index - Stride - 1) + Sig(index - Stride + 1) + Sig(index + Stride - 1) + Sig(index + Stride + 1);
            if (orient == 3)
            {
                var hv = h + v;
                return d switch
                {
                    0 => hv == 0 ? 0 : hv == 1 ? 1 : 2,
                    1 => hv == 0 ? 3 : hv == 1 ? 4 : 5,
                    2 => hv == 0 ? 6 : 7,
                    _ => 8,
                };
            }

            // OpenJPEG keeps the encoder flags column-major, so its "orient 2 swaps h and v" (t1_init_ctxno_zc)
            // lands on the horizontally high-pass band here (orient 1, the HL band to the right of LL).
            if (orient == 1)
            {
                (h, v) = (v, h);
            }

            if (h == 0)
            {
                return v == 0 ? (d == 0 ? 0 : d == 1 ? 1 : 2) : v == 1 ? 3 : 4;
            }

            if (h == 1)
            {
                return v == 0 ? (d == 0 ? 5 : 6) : 7;
            }

            return 8;
        }

        private bool HasSignificantNeighbour(int index)
        {
            return _significant[index - 1] || _significant[index + 1]
                || _significant[index - Stride] || _significant[index + Stride]
                || _significant[index - Stride - 1] || _significant[index - Stride + 1]
                || _significant[index + Stride - 1] || _significant[index + Stride + 1];
        }

        private int SignContribution(int index)
        {
            return _significant[index] ? (_negative[index] ? -1 : 1) : 0;
        }

        private void EncodeSign(int index)
        {
            var hc = Math.Clamp(SignContribution(index - 1) + SignContribution(index + 1), -1, 1);
            var vc = Math.Clamp(SignContribution(index - Stride) + SignContribution(index + Stride), -1, 1);
            // t1_init_spb: the XOR bit is 0 when the dominant neighbour sign is positive.
            var xorBit = (hc == 0 && vc == 0) ? 0 : (hc > 0 || (hc == 0 && vc > 0)) ? 0 : 1;
            if (hc < 0)
            {
                hc = -hc;
                vc = -vc;
            }

            var context = hc == 0 ? (vc == 0 ? 0 : 1) : (vc == -1 ? 2 : vc == 0 ? 3 : 4);
            _mq.Encode(CtxSc + context, (_negative[index] ? 1 : 0) ^ xorBit);
        }

        private void SignificancePass(int width, int height, int bitPlane, int orient)
        {
            for (var stripe = 0; stripe < height; stripe += 4)
            {
                var stripeEnd = Math.Min(height, stripe + 4);
                for (var x = 0; x < width; x++)
                {
                    for (var y = stripe; y < stripeEnd; y++)
                    {
                        var index = Index(x, y);
                        if (_significant[index] || HasSignificantNeighbour(index) == false)
                        {
                            continue;
                        }

                        var bit = (_magnitude[index] >> bitPlane) & 1;
                        _mq.Encode(ZeroContext(index, orient), bit);
                        _visited[index] = true;
                        if (bit != 0)
                        {
                            EncodeSign(index);
                            _significant[index] = true;
                            NoteSignificant(index, bitPlane);
                        }
                    }
                }
            }
        }

        private void RefinementPass(int width, int height, int bitPlane)
        {
            for (var stripe = 0; stripe < height; stripe += 4)
            {
                var stripeEnd = Math.Min(height, stripe + 4);
                for (var x = 0; x < width; x++)
                {
                    for (var y = stripe; y < stripeEnd; y++)
                    {
                        var index = Index(x, y);
                        if (_significant[index] == false || _visited[index])
                        {
                            continue;
                        }

                        var context = _refined[index]
                            ? CtxMag + 2
                            : HasSignificantNeighbour(index) ? CtxMag + 1 : CtxMag;
                        _mq.Encode(context, (_magnitude[index] >> bitPlane) & 1);
                        _refined[index] = true;
                        NoteRefined(index, bitPlane);
                    }
                }
            }
        }

        private void CleanupPass(int width, int height, int bitPlane, int orient)
        {
            for (var stripe = 0; stripe < height; stripe += 4)
            {
                var fullStripe = stripe + 4 <= height;
                var stripeEnd = Math.Min(height, stripe + 4);
                for (var x = 0; x < width; x++)
                {
                    var start = stripe;
                    var runSample = -1;
                    if (fullStripe && CanRunLength(x, stripe))
                    {
                        var run = -1;
                        for (var y = stripe; y < stripe + 4; y++)
                        {
                            if (((_magnitude[Index(x, y)] >> bitPlane) & 1) != 0)
                            {
                                run = y - stripe;
                                break;
                            }
                        }

                        if (run < 0)
                        {
                            _mq.Encode(CtxAgg, 0);
                            continue;
                        }

                        _mq.Encode(CtxAgg, 1);
                        _mq.Encode(CtxUni, run >> 1);
                        _mq.Encode(CtxUni, run & 1);
                        start = stripe + run;
                        runSample = start;
                    }

                    for (var y = start; y < stripeEnd; y++)
                    {
                        var index = Index(x, y);
                        if (y == runSample)
                        {
                            // The run-length symbols already said this sample turns significant.
                            EncodeSign(index);
                            _significant[index] = true;
                            NoteSignificant(index, bitPlane);
                            continue;
                        }

                        if (_significant[index] || _visited[index])
                        {
                            continue;
                        }

                        var bit = (_magnitude[index] >> bitPlane) & 1;
                        _mq.Encode(ZeroContext(index, orient), bit);
                        if (bit != 0)
                        {
                            EncodeSign(index);
                            _significant[index] = true;
                            NoteSignificant(index, bitPlane);
                        }
                    }
                }
            }

            // The pass flags (pi) are per bit-plane.
            Array.Clear(_visited);
        }

        private bool CanRunLength(int x, int stripe)
        {
            for (var y = stripe; y < stripe + 4; y++)
            {
                var index = Index(x, y);
                if (_significant[index] || _visited[index] || HasSignificantNeighbour(index))
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>opj_mqc_t encoder (mqc.c / mqc_inl.h), one codeword segment per code-block.</summary>
    private sealed class MqEncoder
    {
        private readonly int[] _state = new int[ContextCount];
        private byte[] _buffer = new byte[4096];
        private int _bp;
        private uint _a;
        private uint _c;
        private int _ct;

        /// <summary>The bytes start at index 1 (index 0 is the fake byte before the stream).</summary>
        public byte[] Buffer
        {
            get
            {
                var copy = new byte[NumBytes];
                Array.Copy(_buffer, 1, copy, 0, NumBytes);
                return copy;
            }
        }

        public int NumBytes { get; private set; }

        /// <summary>The bytes a decoder needs for all symbols so far (opj_t1_encode_cblk: written ones and three more).</summary>
        public int TruncationLength => _bp + 2;

        public void Init(int samples)
        {
            var capacity = Math.Max(64, samples * 2) + 8;
            if (_buffer.Length < capacity)
            {
                _buffer = new byte[capacity];
            }

            _buffer[0] = 0;
            _bp = 0;
            _a = 0x8000;
            _c = 0;
            _ct = 12;
            NumBytes = 0;
            // opj_mqc_resetstates + the three setstate calls in opj_t1_encode_cblk.
            Array.Clear(_state);
            _state[CtxUni] = 46 << 1;
            _state[CtxAgg] = 3 << 1;
            _state[0] = 4 << 1;
        }

        public void Encode(int context, int bit)
        {
            var state = _state[context];
            var qeval = MqcStates.Qeval[state];
            if (MqcStates.Mps[state] == bit)
            {
                _a -= qeval;
                if ((_a & 0x8000) == 0)
                {
                    if (_a < qeval)
                    {
                        _a = qeval;
                    }
                    else
                    {
                        _c += qeval;
                    }

                    _state[context] = MqcStates.Nmps[state];
                    Renormalize();
                }
                else
                {
                    _c += qeval;
                }
            }
            else
            {
                _a -= qeval;
                if (_a < qeval)
                {
                    _c += qeval;
                }
                else
                {
                    _a = qeval;
                }

                _state[context] = MqcStates.Nlps[state];
                Renormalize();
            }
        }

        private void Renormalize()
        {
            do
            {
                _a <<= 1;
                _c <<= 1;
                _ct--;
                if (_ct == 0)
                {
                    ByteOut();
                }
            }
            while ((_a & 0x8000) == 0);
        }

        private void EnsureCapacity()
        {
            if (_bp + 2 >= _buffer.Length)
            {
                Array.Resize(ref _buffer, _buffer.Length * 2);
            }
        }

        private void ByteOut()
        {
            EnsureCapacity();
            if (_buffer[_bp] == 0xff)
            {
                _bp++;
                _buffer[_bp] = (byte)(_c >> 20);
                _c &= 0xfffff;
                _ct = 7;
            }
            else if ((_c & 0x8000000) == 0)
            {
                _bp++;
                _buffer[_bp] = (byte)(_c >> 19);
                _c &= 0x7ffff;
                _ct = 8;
            }
            else
            {
                _buffer[_bp]++;
                if (_buffer[_bp] == 0xff)
                {
                    _c &= 0x7ffffff;
                    _bp++;
                    _buffer[_bp] = (byte)(_c >> 20);
                    _c &= 0xfffff;
                    _ct = 7;
                }
                else
                {
                    _bp++;
                    _buffer[_bp] = (byte)(_c >> 19);
                    _c &= 0x7ffff;
                    _ct = 8;
                }
            }
        }

        public void Flush()
        {
            var tempc = _c + _a;
            _c |= 0xffff;
            if (_c >= tempc)
            {
                _c -= 0x8000;
            }

            _c <<= _ct;
            ByteOut();
            _c <<= _ct;
            ByteOut();
            if (_buffer[_bp] != 0xff)
            {
                _bp++;
            }

            // Bytes run from index 1 to _bp − 1 (opj_mqc_numbytes: bp − start, start = 1).
            NumBytes = _bp - 1;
        }
    }

    /// <summary>Growable big-endian byte writer.</summary>
    private sealed class ByteSink(int capacity)
    {
        private byte[] _bytes = new byte[Math.Max(16, capacity)];

        public int Length { get; private set; }

        public ReadOnlySpan<byte> Span => _bytes.AsSpan(0, Length);

        private Span<byte> Reserve(int count)
        {
            if (Length + count > _bytes.Length)
            {
                Array.Resize(ref _bytes, Math.Max(_bytes.Length * 2, Length + count));
            }

            var span = _bytes.AsSpan(Length, count);
            Length += count;
            return span;
        }

        public void WriteByte(byte value) => Reserve(1)[0] = value;

        public void WriteUInt16(ushort value) => BinaryPrimitives.WriteUInt16BigEndian(Reserve(2), value);

        public void WriteUInt16(int value) => WriteUInt16((ushort)value);

        public void WriteUInt32(uint value) => BinaryPrimitives.WriteUInt32BigEndian(Reserve(4), value);

        public void Write(ReadOnlySpan<byte> data) => data.CopyTo(Reserve(data.Length));

        public byte[] ToArray() => Span.ToArray();
    }
}
