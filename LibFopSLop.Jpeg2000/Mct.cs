// Port of OpenJPEG mct.c (decoder: opj_mct_decode, opj_mct_decode_real) and the DC level shift of
// tcd.c (opj_tcd_dc_level_shift_decode) (see docs/jpeg2000-upstream.md).
// Copyright (c) 2002-2014, Universite catholique de Louvain (UCL), Belgium, and the OpenJPEG contributors.
// SPDX-License-Identifier: BSD-2-Clause (see LICENSE-OpenJPEG.txt)

using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace LibFopSLop.Jpeg2000;

internal static unsafe class Mct
{
    /// <summary>opj_mct_decode: inverse reversible colour transform (RCT), in place.</summary>
    public static void DecodeReversible(Span<int> c0, Span<int> c1, Span<int> c2)
    {
        var n = c0.Length;
        fixed (int* p0 = c0)
        fixed (int* p1 = c1)
        fixed (int* p2 = c2)
        {
            var i = 0;
            if (Vector256.IsHardwareAccelerated)
            {
                for (; i + 8 <= n; i += 8)
                {
                    var y = Vector256.Load(p0 + i);
                    var u = Vector256.Load(p1 + i);
                    var v = Vector256.Load(p2 + i);
                    var g = y - Vector256.ShiftRightArithmetic(u + v, 2);
                    (v + g).Store(p0 + i);
                    g.Store(p1 + i);
                    (u + g).Store(p2 + i);
                }
            }
            if (Vector128.IsHardwareAccelerated)
            {
                for (; i + 4 <= n; i += 4)
                {
                    var y = Vector128.Load(p0 + i);
                    var u = Vector128.Load(p1 + i);
                    var v = Vector128.Load(p2 + i);
                    var g = y - Vector128.ShiftRightArithmetic(u + v, 2);
                    (v + g).Store(p0 + i);
                    g.Store(p1 + i);
                    (u + g).Store(p2 + i);
                }
            }
            for (; i < n; i++)
            {
                var y = p0[i];
                var u = p1[i];
                var v = p2[i];
                var g = y - ((u + v) >> 2);
                p0[i] = v + g;
                p1[i] = g;
                p2[i] = u + g;
            }
        }
    }

    /// <summary>opj_mct_decode_real: inverse irreversible colour transform (ICT), in place.</summary>
    public static void DecodeIrreversible(Span<float> c0, Span<float> c1, Span<float> c2)
    {
        var n = c0.Length;
        fixed (float* p0 = c0)
        fixed (float* p1 = c1)
        fixed (float* p2 = c2)
        {
            var i = 0;
            if (Vector256.IsHardwareAccelerated)
            {
                var vrv = Vector256.Create(1.402f);
                var vgu = Vector256.Create(0.34413f);
                var vgv = Vector256.Create(0.71414f);
                var vbu = Vector256.Create(1.772f);
                for (; i + 8 <= n; i += 8)
                {
                    var y = Vector256.Load(p0 + i);
                    var u = Vector256.Load(p1 + i);
                    var v = Vector256.Load(p2 + i);
                    (y + v * vrv).Store(p0 + i);
                    (y - u * vgu - v * vgv).Store(p1 + i);
                    (y + u * vbu).Store(p2 + i);
                }
            }
            if (Vector128.IsHardwareAccelerated)
            {
                var vrv = Vector128.Create(1.402f);
                var vgu = Vector128.Create(0.34413f);
                var vgv = Vector128.Create(0.71414f);
                var vbu = Vector128.Create(1.772f);
                for (; i + 4 <= n; i += 4)
                {
                    var y = Vector128.Load(p0 + i);
                    var u = Vector128.Load(p1 + i);
                    var v = Vector128.Load(p2 + i);
                    (y + v * vrv).Store(p0 + i);
                    (y - u * vgu - v * vgv).Store(p1 + i);
                    (y + u * vbu).Store(p2 + i);
                }
            }
            for (; i < n; i++)
            {
                var y = p0[i];
                var u = p1[i];
                var v = p2[i];
                p0[i] = y + (v * 1.402f);
                p1[i] = y - (u * 0.34413f) - (v * 0.71414f);
                p2[i] = y + (u * 1.772f);
            }
        }
    }

    /// <summary>DC level shift + clamp of a 5/3 (integer) tile component region.</summary>
    public static void DcShiftReversible(int[] data, int stride, int width, int height, int shift, int min, int max)
    {
        fixed (int* basePtr = data)
        {
            var vShift = Vector128.Create(shift);
            var vMin = Vector128.Create(min);
            var vMax = Vector128.Create(max);
            for (var j = 0; j < height; j++)
            {
                var row = basePtr + (long)j * stride;
                var i = 0;
                if (Vector128.IsHardwareAccelerated)
                {
                    for (; i + 4 <= width; i += 4)
                    {
                        var v = Vector128.Load(row + i) + vShift;
                        Vector128.Min(Vector128.Max(v, vMin), vMax).Store(row + i);
                    }
                }
                for (; i < width; i++)
                {
                    var v = row[i] + shift;
                    row[i] = v < min ? min : v > max ? max : v;
                }
            }
        }
    }

    /// <summary>DC level shift + round-to-nearest-even + clamp of a 9/7 (float) tile component region, to int.</summary>
    public static void DcShiftIrreversible(int[] data, int stride, int width, int height, int shift, int min, int max)
    {
        fixed (int* basePtr = data)
        {
            for (var j = 0; j < height; j++)
            {
                var row = basePtr + (long)j * stride;
                var frow = (float*)row;
                var i = 0;
                if (Vector128.IsHardwareAccelerated)
                {
                    // In-range lanes: |v| < 2^30 keeps ConvertToInt32 (round-to-nearest-even via Round) exact;
                    // anything else goes through the scalar path for upstream's saturation rules.
                    var vShift = Vector128.Create(shift);
                    var vMin = Vector128.Create(min);
                    var vMax = Vector128.Create(max);
                    var limit = Vector128.Create(1073741824f);
                    for (; i + 4 <= width; i += 4)
                    {
                        var f = Vector128.Load(frow + i);
                        if (!Vector128.LessThanAll(Vector128.Abs(f), limit))
                        {
                            for (var k = 0; k < 4; k++)
                            {
                                row[i + k] = ShiftOne(frow[i + k], shift, min, max);
                            }
                            continue;
                        }
                        var v = Vector128.ConvertToInt32(Vector128.Round(f)) + vShift;
                        Vector128.Min(Vector128.Max(v, vMin), vMax).Store(row + i);
                    }
                }
                for (; i < width; i++)
                {
                    row[i] = ShiftOne(frow[i], shift, min, max);
                }
            }
        }
    }

    internal static int ShiftOne(float value, int shift, int min, int max)
    {
        if (value > 2147483647f)
        {
            return max;
        }
        if (value < -2147483648f)
        {
            return min;
        }
        if (float.IsNaN(value))
        {
            // lrintf(NaN) yields the integer indefinite value (most negative) on x86/x64.
            return min;
        }
        var rounded = (long)MathF.Round(value, MidpointRounding.ToEven) + shift;
        return rounded < min ? min : rounded > max ? max : (int)rounded;
    }
}
