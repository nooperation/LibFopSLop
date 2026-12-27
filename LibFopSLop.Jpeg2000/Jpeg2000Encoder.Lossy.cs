// The lossy half of the encoder: irreversible 9/7 transform, ICT, quantization steps, truncation of code-blocks by
// rate and distortion and quality layers follow OpenJPEG (dwt.c, mct.c, tcd.c; see docs/jpeg2000-upstream.md).
// Copyright (c) 2002-2014, Universite catholique de Louvain (UCL), Belgium, and the OpenJPEG contributors.
// SPDX-License-Identifier: BSD-2-Clause (see LICENSE-OpenJPEG.txt)

namespace LibFopSLop.Jpeg2000;

public static partial class Jpeg2000Encoder
{
    // 9/7 lifting (dwt.c); the last one is the decoder's scale of the high-pass half
    private const float LiftAlpha = -1.586134342f;
    private const float LiftBeta = -0.052980118f;
    private const float LiftGamma = 0.882911075f;
    private const float LiftDelta = 0.443506852f;
    private const float LowScale = 1.230174105f;
    private const float HighScale = 1.625732422f;
    private const int ColumnsAtOnce = 16;
    private const int ThresholdSteps = 32;

    /// <summary>opj_dwt_norms_real: how much one step of a band weighs in the picture, by orientation and level.</summary>
    private static readonly double[][] s_bandNorms =
    [
        [1.000, 1.965, 4.177, 8.403, 16.90, 33.84],
        [2.022, 3.989, 8.355, 17.04, 34.27],
        [2.022, 3.989, 8.355, 17.04, 34.27],
        [2.080, 3.865, 8.307, 17.18, 34.71],
    ];

    /// <summary>opj_mct_norms_real.</summary>
    private static readonly double[] s_colorNorms = [1.732, 1.805, 1.573];

    /// <summary>
    /// Encodes interleaved 8-bit samples in at most about 1/<paramref name="ratio"/> of their size (JPEG2KEncode::encode,
    /// llimagej2coj.cpp: 9/7 wavelet, RLCP, two to six layers of which each has four times the bytes of the one before).
    /// </summary>
    public static byte[] Encode(ReadOnlySpan<byte> pixels, int width, int height, int components, float ratio = 8)
    {
        CheckInput(pixels, width, height, components);
        ArgumentOutOfRangeException.ThrowIfLessThan(ratio, 1);
        var levels = DefaultLevels(width, height);
        var useMct = components >= 3;
        var planes = ToPlanes(pixels, width * height, components, useMct);
        var steps = new ushort[(3 * levels) + 1];
        var stepSizes = new float[steps.Length];
        for (var band = 0; band < steps.Length; band++)
        {
            var orient = band == 0 ? 0 : ((band - 1) % 3) + 1;
            var level = levels - (band == 0 ? 0 : ((band - 1) / 3) + 1);
            (steps[band], stepSizes[band]) = QuantizationStep(s_bandNorms[orient][level]);
        }

        var quantized = new int[components][];
        Parallel.For(0, components, component =>
        {
            ForwardDwt97(planes[component], width, height, levels);
            quantized[component] = Quantize(planes[component], width, height, levels, stepSizes);
        });

        var coded = EncodeBlocks(quantized, width, height, levels);
        var guardBits = MinimumGuardBits;
        ForEachBand(coded, (_, resolution, band) =>
        {
            foreach (var block in band.Blocks)
            {
                guardBits = Math.Max(guardBits, block.NumBps - Exponent(steps, resolution, band.Orient) + 1);
            }
        });
        ForEachBand(coded, (component, resolution, band) =>
        {
            band.BandNumBps = Exponent(steps, resolution, band.Orient) + guardBits - 1;
            var weight = useMct && component < 3 ? s_colorNorms[component] * s_colorNorms[component] : 1;
            foreach (var block in band.Blocks)
            {
                for (var pass = 0; pass < block.PassGains.Length; pass++)
                {
                    block.PassGains[pass] *= weight;
                }
            }
        });

        var layers = LayerCount(width, height);
        var size = (double)width * height * components / ratio;
        AllocateLayers(coded, layers, size);
        var body = new ByteSink((int)Math.Min(size + 4096, int.MaxValue / 2));
        WritePackets(body, coded, layers);
        return WriteCodestream(width, height, components, levels, useMct, guardBits, layers, reversible: false, steps, body);
    }

    /// <summary>estimate_num_layers (llimagej2coj.cpp:228).</summary>
    private static int LayerCount(int width, int height) => ((long)width * height) switch
    {
        <= 1024 => 2,
        <= 16384 => 3,
        <= 262144 => 4,
        <= 1048576 => 5,
        _ => 6,
    };

    private static int Exponent(ushort[] steps, int resolution, int orient) => steps[resolution == 0 ? 0 : (3 * (resolution - 1)) + orient] >> 11;

    private static void ForEachBand(BandBlocks[][][] coded, Action<int, int, BandBlocks> action)
    {
        for (var component = 0; component < coded.Length; component++)
        {
            for (var resolution = 0; resolution < coded[component].Length; resolution++)
            {
                foreach (var band in coded[component][resolution])
                {
                    action(component, resolution, band);
                }
            }
        }
    }

    /// <summary>DC level shift and the irreversible colour transform (opj_mct_encode_real).</summary>
    private static float[][] ToPlanes(ReadOnlySpan<byte> pixels, int count, int components, bool useMct)
    {
        var planes = new float[components][];
        for (var component = 0; component < components; component++)
        {
            var plane = planes[component] = new float[count];
            for (var index = 0; index < count; index++)
            {
                plane[index] = pixels[(index * components) + component] - 128;
            }
        }

        if (useMct)
        {
            var (first, second, third) = (planes[0], planes[1], planes[2]);
            for (var index = 0; index < count; index++)
            {
                var (r, g, b) = (first[index], second[index], third[index]);
                first[index] = (0.299f * r) + (0.587f * g) + (0.114f * b);
                second[index] = (-0.16875f * r) - (0.331260f * g) + (0.5f * b);
                third[index] = (0.5f * r) - (0.41869f * g) - (0.08131f * b);
            }
        }

        return planes;
    }

    /// <summary>opj_dwt_calc_explicit_stepsizes: a step of 1/norm costs the same error in every band.</summary>
    private static (ushort Coded, float Size) QuantizationStep(double norm)
    {
        var fixedStep = (int)Math.Floor(8192.0 / norm);
        var log = FloorLog2(fixedStep);
        var mantissa = (log > 11 ? fixedStep >> (log - 11) : fixedStep << (11 - log)) & 0x7ff;
        var exponent = Precision - (log - 13);
        return ((ushort)((exponent << 11) | mantissa), (float)((1 + (mantissa / 2048.0)) * Math.Pow(2, Precision - exponent)));
    }

    private static int[] Quantize(float[] plane, int width, int height, int levels, float[] stepSizes)
    {
        var result = new int[plane.Length];
        for (var resolution = 0; resolution <= levels; resolution++)
        {
            foreach (var band in LayOutBands(width, height, levels, resolution))
            {
                var scale = 1 / stepSizes[resolution == 0 ? 0 : (3 * (resolution - 1)) + band.Orient];
                for (var y = band.OriginY; y < band.OriginY + band.Height; y++)
                {
                    for (var index = (y * width) + band.OriginX; index < (y * width) + band.OriginX + band.Width; index++)
                    {
                        result[index] = (int)(plane[index] * scale);
                    }
                }
            }
        }

        return result;
    }

    private static void ForwardDwt97(float[] plane, int width, int height, int levels)
    {
        var scratch = new float[Math.Max(width, height * ColumnsAtOnce)];
        var columns = new float[height * ColumnsAtOnce];
        var levelWidth = width;
        var levelHeight = height;
        for (var level = 0; level < levels; level++)
        {
            for (var x = 0; x < levelWidth; x += ColumnsAtOnce)
            {
                var count = Math.Min(ColumnsAtOnce, levelWidth - x);
                for (var y = 0; y < levelHeight; y++)
                {
                    plane.AsSpan((y * width) + x, count).CopyTo(columns.AsSpan(y * count));
                }

                ForwardLift97(columns.AsSpan(0, levelHeight * count), count, scratch);
                for (var y = 0; y < levelHeight; y++)
                {
                    columns.AsSpan(y * count, count).CopyTo(plane.AsSpan((y * width) + x));
                }
            }

            for (var y = 0; y < levelHeight; y++)
            {
                ForwardLift97(plane.AsSpan(y * width, levelWidth), 1, scratch);
            }

            levelWidth = (levelWidth + 1) >> 1;
            levelHeight = (levelHeight + 1) >> 1;
        }
    }

    /// <summary>The inverse of DwtDecoder.Lift97 on sequences of samples that are <paramref name="count"/> values wide: lowpass half first.</summary>
    private static void ForwardLift97(Span<float> data, int count, float[] scratch)
    {
        var length = data.Length / count;
        if (length <= 1)
        {
            return;
        }

        Lift(data, count, length, 1, LiftAlpha);
        Lift(data, count, length, 0, LiftBeta);
        Lift(data, count, length, 1, LiftGamma);
        Lift(data, count, length, 0, LiftDelta);
        var low = (length + 1) >> 1;
        for (var sample = 0; sample < length; sample++)
        {
            var isHigh = (sample & 1) != 0;
            var scale = 1 / (isHigh ? HighScale : LowScale);
            var target = scratch.AsSpan(((sample >> 1) + (isHigh ? low : 0)) * count, count);
            var source = data.Slice(sample * count, count);
            for (var index = 0; index < target.Length; index++)
            {
                target[index] = source[index] * scale;
            }
        }

        scratch.AsSpan(0, data.Length).CopyTo(data);
    }

    /// <summary>Adds the neighbours of every other sample to it; past an end the sequence is mirrored.</summary>
    private static void Lift(Span<float> data, int count, int length, int first, float factor)
    {
        for (var sample = first; sample < length; sample += 2)
        {
            var target = data.Slice(sample * count, count);
            var before = data.Slice((sample == 0 ? 1 : sample - 1) * count, count);
            var after = data.Slice((sample == length - 1 ? sample - 1 : sample + 1) * count, count);
            for (var index = 0; index < target.Length; index++)
            {
                target[index] += factor * (before[index] + after[index]);
            }
        }
    }

    /// <summary>
    /// opj_tcd_rateallocate: for each layer the lowest gain per byte whose passes still fit. The search runs over the
    /// logarithm of the gain, which spans many powers of ten.
    /// </summary>
    private static void AllocateLayers(BandBlocks[][][] coded, int layers, double size)
    {
        var minimum = double.MaxValue;
        var maximum = 0.0;
        ForEachBand(coded, (_, _, band) =>
        {
            foreach (var block in band.Blocks)
            {
                block.LayerPasses = new int[layers];
                for (var pass = 0; pass < block.PassRates.Length; pass++)
                {
                    var bytes = block.PassRates[pass] - (pass == 0 ? 0 : block.PassRates[pass - 1]);
                    var gain = (block.PassGains[pass] - (pass == 0 ? 0 : block.PassGains[pass - 1])) / Math.Max(1, bytes);
                    if (gain > 0)
                    {
                        minimum = Math.Min(minimum, gain);
                        maximum = Math.Max(maximum, gain);
                    }
                }
            }
        });
        if (maximum == 0)
        {
            return;
        }

        for (var layer = 0; layer < layers; layer++)
        {
            var allowed = size / (1L << (2 * (layers - 1 - layer)));
            var low = Math.Log(minimum);
            var high = Math.Log(maximum) + 1;
            FillLayer(coded, layer, 0);
            if (WritePackets(null, coded, layer + 1) <= allowed)
            {
                continue;
            }

            for (var step = 0; step < ThresholdSteps; step++)
            {
                var middle = (low + high) / 2;
                FillLayer(coded, layer, Math.Exp(middle));
                if (WritePackets(null, coded, layer + 1) <= allowed)
                {
                    high = middle;
                }
                else
                {
                    low = middle;
                }
            }

            FillLayer(coded, layer, Math.Exp(high));
        }
    }

    /// <summary>opj_tcd_makelayer: adds the passes that gain at least <paramref name="threshold"/> for each byte, all of them at 0.</summary>
    private static void FillLayer(BandBlocks[][][] coded, int layer, double threshold)
    {
        ForEachBand(coded, (_, _, band) =>
        {
            foreach (var block in band.Blocks)
            {
                var taken = block.PassesBefore(layer);
                for (var pass = taken; pass < block.PassRates.Length; pass++)
                {
                    var bytes = block.PassRates[pass] - (taken == 0 ? 0 : block.PassRates[taken - 1]);
                    var gain = block.PassGains[pass] - (taken == 0 ? 0 : block.PassGains[taken - 1]);
                    if (bytes == 0 ? gain > 0 : gain >= threshold * bytes)
                    {
                        taken = pass + 1;
                    }
                }

                block.LayerPasses[layer] = taken;
            }
        });
    }

    /// <summary>The packets of the first layers, by resolution, layer and component. Returns their size.</summary>
    private static long WritePackets(ByteSink? output, BandBlocks[][][] coded, int layers)
    {
        long written = 0;
        for (var resolution = 0; resolution < coded[0].Length; resolution++)
        {
            for (var layer = 0; layer < layers; layer++)
            {
                foreach (var component in coded)
                {
                    written += EncodePacket(output, component[resolution], layer);
                }
            }
        }

        return written;
    }
}
