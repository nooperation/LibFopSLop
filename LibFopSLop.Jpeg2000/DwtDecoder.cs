// Port of OpenJPEG dwt.c (decoder: opj_dwt_decode_tile 5/3 and opj_dwt_decode_tile_97 9/7) (see docs/jpeg2000-upstream.md).
// Copyright (c) 2002-2014, Universite catholique de Louvain (UCL), Belgium, and the OpenJPEG contributors.
// SPDX-License-Identifier: BSD-2-Clause (see LICENSE-OpenJPEG.txt)
//
// Restructured: lifting runs on de-interleaved low (L) and high (H) arrays whose elements are either single
// samples (horizontal pass) or row segments (vertical pass), so the same vector kernels serve both passes.
// The per-sample arithmetic (operation order, constants, boundary mirroring) is the one of
// opj_dwt_decode_1_ (5/3) and opj_v8dwt_decode (9/7), so results are bit-identical to upstream.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace LibFopSLop.Jpeg2000;

internal sealed unsafe class DwtDecoder
{
    private const float Alpha = -1.586134342f;
    private const float Beta = -0.052980118f;
    private const float Gamma = 0.882911075f;
    private const float Delta = 0.443506852f;
    private const float K = 1.230174105f;
    // BUG_WEIRD_TWO_INVK: upstream uses 2/invK's historic value instead of invK (compensated in tcd.c).
    private const float TwoInvK = 1.625732422f;

    // Columns processed per vertical block (keeps the working set in L1/L2).
    private const int ColumnBlock = 64;

    // Lifting scratch, one per thread so row/column ranges can run in parallel.
    [ThreadStatic]
    private static int[]? t_temp;

    private static int* ThreadTemp(int length)
    {
        var temp = t_temp;
        if (temp is null || temp.Length < length)
        {
            t_temp = temp = GC.AllocateUninitializedArray<int>(Math.Max(length, 1024), pinned: true);
        }
        return (int*)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(temp));
    }

    // Below this many samples per pass the fork/join overhead outweighs the work.
    private const long ParallelMinimumSamples = 256 * 256;

    /// <summary>Runs <paramref name="body"/> over [0, count) in contiguous ranges, in parallel when worthwhile.</summary>
    private static void ForRanges(int count, int maxThreads, long samples, Action<int, int> body)
    {
        if (maxThreads <= 1 || count < 2 || samples < ParallelMinimumSamples)
        {
            body(0, count);
            return;
        }
        var chunks = Math.Min(count, maxThreads * 4);
        Parallel.For(0, chunks, new ParallelOptions { MaxDegreeOfParallelism = maxThreads },
            c => body((int)((long)count * c / chunks), (int)((long)count * (c + 1) / chunks)));
    }

    /// <summary>Upper bound on threads for the row/column passes (1 = caller only).</summary>
    public int MaxThreads { get; set; } = 1;

    private static uint MaxResolution(TileComponent tilec, uint numRes)
    {
        uint max = 0;
        for (var i = 1; i < numRes; i++)
        {
            var r = tilec.Resolutions[i];
            max = Math.Max(max, (uint)(r.X1 - r.X0));
            max = Math.Max(max, (uint)(r.Y1 - r.Y0));
        }
        return max;
    }

    /// <summary>opj_dwt_decode_tile (reversible 5/3).</summary>
    public void Decode53(TileComponent tilec, uint numRes)
    {
        var lowest = tilec.Resolutions[tilec.MinimumNumResolutions - 1];
        var w = (uint)(lowest.X1 - lowest.X0);
        if (numRes == 1 || w == 0)
        {
            return;
        }
        var maxRes = (int)MaxResolution(tilec, numRes);
        var tempLength = Math.Max(2 * maxRes, maxRes * ColumnBlock);
        var threads = MaxThreads;

        fixed (int* tilePointer = tilec.Data)
        {
            var tile = (nint)tilePointer;
            var tr = tilec.Resolutions[0];
            var rw = (uint)(tr.X1 - tr.X0);
            var rh = (uint)(tr.Y1 - tr.Y0);
            for (var resNo = 1; resNo < numRes; resNo++)
            {
                var hSn = (int)rw;
                var vSn = (int)rh;
                tr = tilec.Resolutions[resNo];
                rw = (uint)(tr.X1 - tr.X0);
                rh = (uint)(tr.Y1 - tr.Y0);
                var hDn = (int)rw - hSn;
                var hCas = tr.X0 % 2;
                var rowWidth = rw;
                ForRanges((int)rh, threads, (long)rw * rh, (start, end) =>
                {
                    var temp = ThreadTemp(tempLength);
                    for (var j = start; j < end; j++)
                    {
                        Horizontal53((int*)tile + (long)j * w, hSn, hDn, hCas, temp);
                    }
                });

                var vDn = (int)rh - vSn;
                var vCas = tr.Y0 % 2;
                var blocks = (int)((rw + ColumnBlock - 1) / ColumnBlock);
                ForRanges(blocks, threads, (long)rw * rh, (start, end) =>
                {
                    var temp = ThreadTemp(tempLength);
                    for (var b = start; b < end; b++)
                    {
                        var x = (uint)b * ColumnBlock;
                        var width = (int)Math.Min(ColumnBlock, rowWidth - x);
                        Vertical53((int*)tile + x, (int)w, vSn, vDn, vCas, width, temp);
                    }
                });
            }
        }
    }

    private static void Horizontal53(int* row, int sn, int dn, int cas, int* temp)
    {
        var len = sn + dn;
        if (cas == 0)
        {
            if (len <= 1)
            {
                return;
            }
        }
        else if (len == 1)
        {
            row[0] /= 2;
            return;
        }
        if (len == 0)
        {
            return;
        }
        var l = temp;
        var h = temp + sn;
        new ReadOnlySpan<int>(row, len).CopyTo(new Span<int>(temp, len));
        Lift53(l, h, sn, dn, cas, 1);
        Interleave(row, 1, l, h, sn, dn, cas, 1);
    }

    private static void Vertical53(int* column, int stride, int sn, int dn, int cas, int width, int* temp)
    {
        var len = sn + dn;
        if (cas == 0)
        {
            if (len <= 1)
            {
                return;
            }
        }
        else if (len == 1)
        {
            for (var c = 0; c < width; c++)
            {
                column[c] /= 2;
            }
            return;
        }
        if (len == 0)
        {
            return;
        }
        // Gather the rows of this column block (low rows then high rows, packed with stride = width).
        for (var k = 0; k < len; k++)
        {
            new ReadOnlySpan<int>(column + (long)k * stride, width).CopyTo(new Span<int>(temp + k * width, width));
        }
        var l = temp;
        var h = temp + sn * width;
        Lift53(l, h, sn, dn, cas, width);
        Interleave(column, stride, l, h, sn, dn, cas, width);
    }

    /// <summary>opj_dwt_decode_1_ on de-interleaved arrays of elements made of <paramref name="e"/> ints.</summary>
    private static void Lift53(int* l, int* h, int sn, int dn, int cas, int e)
    {
        if (cas == 0)
        {
            if (!(dn > 0 || sn > 1))
            {
                return;
            }
            // S(i) -= (D_(i-1) + D_(i) + 2) >> 2, D_ clamped to [0, dn-1]
            Low53(l, h, h, e);
            var m = Math.Min(sn, dn);
            if (m > 1)
            {
                Low53(l + e, h, h + e, (m - 1) * e);
            }
            for (var i = Math.Max(m, 1); i < sn; i++)
            {
                Low53(l + i * e, h + (dn - 1) * e, h + (dn - 1) * e, e);
            }
            // D(i) += (S_(i) + S_(i+1)) >> 1, S_ clamped to [0, sn-1]
            var n = Math.Min(dn, sn - 1);
            if (n > 0)
            {
                High53(h, l, l + e, n * e);
            }
            for (var i = Math.Max(n, 0); i < dn; i++)
            {
                High53(h + i * e, l + (sn - 1) * e, l + (sn - 1) * e, e);
            }
        }
        else
        {
            if (sn == 0 && dn == 1)
            {
                for (var c = 0; c < e; c++)
                {
                    h[c] /= 2;
                }
                return;
            }
            // D(i) -= (SS_(i) + SS_(i+1) + 2) >> 2 on the low samples, SS_ clamped to [0, dn-1]
            var m = Math.Min(sn, dn - 1);
            if (m > 0)
            {
                Low53(l, h, h + e, m * e);
            }
            for (var i = Math.Max(m, 0); i < sn; i++)
            {
                Low53(l + i * e, h + (dn - 1) * e, h + (dn - 1) * e, e);
            }
            // S(i) += (DD_(i) + DD_(i-1)) >> 1 on the high samples, DD_ clamped to [0, sn-1]
            High53(h, l, l, e);
            var n = Math.Min(dn, sn);
            if (n > 1)
            {
                High53(h + e, l + e, l, (n - 1) * e);
            }
            for (var i = Math.Max(n, 1); i < dn; i++)
            {
                High53(h + i * e, l + (sn - 1) * e, l + (sn - 1) * e, e);
            }
        }
    }

    /// <summary>t[k] -= (a[k] + b[k] + 2) >> 2</summary>
    private static void Low53(int* t, int* a, int* b, int count)
    {
        var k = 0;
        if (Vector256.IsHardwareAccelerated)
        {
            var two = Vector256.Create(2);
            for (; k + 8 <= count; k += 8)
            {
                var v = Vector256.Load(t + k) - Vector256.ShiftRightArithmetic(Vector256.Load(a + k) + Vector256.Load(b + k) + two, 2);
                v.Store(t + k);
            }
        }
        if (Vector128.IsHardwareAccelerated)
        {
            var two = Vector128.Create(2);
            for (; k + 4 <= count; k += 4)
            {
                var v = Vector128.Load(t + k) - Vector128.ShiftRightArithmetic(Vector128.Load(a + k) + Vector128.Load(b + k) + two, 2);
                v.Store(t + k);
            }
        }
        for (; k < count; k++)
        {
            t[k] -= (a[k] + b[k] + 2) >> 2;
        }
    }

    /// <summary>t[k] += (a[k] + b[k]) >> 1</summary>
    private static void High53(int* t, int* a, int* b, int count)
    {
        var k = 0;
        if (Vector256.IsHardwareAccelerated)
        {
            for (; k + 8 <= count; k += 8)
            {
                var v = Vector256.Load(t + k) + Vector256.ShiftRightArithmetic(Vector256.Load(a + k) + Vector256.Load(b + k), 1);
                v.Store(t + k);
            }
        }
        if (Vector128.IsHardwareAccelerated)
        {
            for (; k + 4 <= count; k += 4)
            {
                var v = Vector128.Load(t + k) + Vector128.ShiftRightArithmetic(Vector128.Load(a + k) + Vector128.Load(b + k), 1);
                v.Store(t + k);
            }
        }
        for (; k < count; k++)
        {
            t[k] += (a[k] + b[k]) >> 1;
        }
    }

    /// <summary>Writes L/H back in interleaved order: cas 0 = L,H,L,H...; cas 1 = H,L,H,L...</summary>
    private static void Interleave(int* output, int stride, int* l, int* h, int sn, int dn, int cas, int e)
    {
        var evenSource = cas == 0 ? l : h;
        var oddSource = cas == 0 ? h : l;
        var evenCount = cas == 0 ? sn : dn;
        var oddCount = cas == 0 ? dn : sn;
        if (e == 1 && stride == 1)
        {
            for (var i = 0; i < evenCount; i++)
            {
                output[2 * i] = evenSource[i];
            }
            for (var i = 0; i < oddCount; i++)
            {
                output[2 * i + 1] = oddSource[i];
            }
            return;
        }
        for (var i = 0; i < evenCount; i++)
        {
            new ReadOnlySpan<int>(evenSource + i * e, e).CopyTo(new Span<int>(output + (long)(2 * i) * stride, e));
        }
        for (var i = 0; i < oddCount; i++)
        {
            new ReadOnlySpan<int>(oddSource + i * e, e).CopyTo(new Span<int>(output + (long)(2 * i + 1) * stride, e));
        }
    }

    /// <summary>opj_dwt_decode_tile_97 (irreversible 9/7; tile samples hold float bits).</summary>
    public void Decode97(TileComponent tilec, uint numRes)
    {
        if (numRes == 1)
        {
            return;
        }
        var lowest = tilec.Resolutions[tilec.MinimumNumResolutions - 1];
        var w = (uint)(lowest.X1 - lowest.X0);
        var maxRes = (int)MaxResolution(tilec, numRes);
        var tempLength = Math.Max(2 * maxRes, maxRes * ColumnBlock);
        var threads = MaxThreads;

        fixed (int* tileInts = tilec.Data)
        {
            var tile = (nint)tileInts;
            var res = tilec.Resolutions[0];
            var rw = (uint)(res.X1 - res.X0);
            var rh = (uint)(res.Y1 - res.Y0);
            for (var resNo = 1; resNo < numRes; resNo++)
            {
                var hSn = (int)rw;
                var vSn = (int)rh;
                res = tilec.Resolutions[resNo];
                rw = (uint)(res.X1 - res.X0);
                rh = (uint)(res.Y1 - res.Y0);
                var hDn = (int)rw - hSn;
                var hCas = res.X0 % 2;
                var rowWidth = rw;
                ForRanges((int)rh, threads, (long)rw * rh, (start, end) =>
                {
                    var temp = (float*)ThreadTemp(tempLength);
                    var len = hSn + hDn;
                    if (len == 0)
                    {
                        return;
                    }
                    for (var j = start; j < end; j++)
                    {
                        var row = (float*)tile + (long)j * w;
                        new ReadOnlySpan<float>(row, len).CopyTo(new Span<float>(temp, len));
                        if (Lift97(temp, temp + hSn, hSn, hDn, hCas, 1))
                        {
                            Interleave((int*)row, 1, (int*)temp, (int*)(temp + hSn), hSn, hDn, hCas, 1);
                        }
                    }
                });

                var vDn = (int)rh - vSn;
                var vCas = res.Y0 % 2;
                var vLen = vSn + vDn;
                if (vLen == 0)
                {
                    continue;
                }
                var blocks = (int)((rw + ColumnBlock - 1) / ColumnBlock);
                ForRanges(blocks, threads, (long)rw * rh, (start, end) =>
                {
                    var temp = (float*)ThreadTemp(tempLength);
                    for (var b = start; b < end; b++)
                    {
                        var x = (uint)b * ColumnBlock;
                        var width = (int)Math.Min(ColumnBlock, rowWidth - x);
                        var column = (float*)tile + x;
                        for (var k = 0; k < vLen; k++)
                        {
                            new ReadOnlySpan<float>(column + (long)k * w, width).CopyTo(new Span<float>(temp + k * width, width));
                        }
                        if (Lift97(temp, temp + vSn * width, vSn, vDn, vCas, width))
                        {
                            Interleave((int*)column, (int)w, (int*)temp, (int*)(temp + vSn * width), vSn, vDn, vCas, width);
                        }
                    }
                });
            }
        }
    }

    /// <summary>opj_v8dwt_decode on de-interleaved arrays of elements made of <paramref name="e"/> floats. False = untouched.</summary>
    private static bool Lift97(float* l, float* h, int sn, int dn, int cas, int e)
    {
        if (cas == 0)
        {
            if (!(dn > 0 || sn > 1))
            {
                return false;
            }
        }
        else if (!(sn > 0 || dn > 1))
        {
            return false;
        }

        Scale(l, sn * e, K);
        Scale(h, dn * e, TwoInvK);
        if (cas == 0)
        {
            LowStep97Cas0(l, h, sn, dn, e, -Delta);
            HighStep97Cas0(l, h, sn, dn, e, -Gamma);
            LowStep97Cas0(l, h, sn, dn, e, -Beta);
            HighStep97Cas0(l, h, sn, dn, e, -Alpha);
        }
        else
        {
            LowStep97Cas1(l, h, sn, dn, e, -Delta);
            HighStep97Cas1(l, h, sn, dn, e, -Gamma);
            LowStep97Cas1(l, h, sn, dn, e, -Beta);
            HighStep97Cas1(l, h, sn, dn, e, -Alpha);
        }
        return true;
    }

    // Low samples at even positions: L_i += (H_{i-1} + H_i) * c (H_{-1} mirrors to H_0); m = min(sn, dn).
    private static void LowStep97Cas0(float* l, float* h, int sn, int dn, int e, float c)
    {
        var m = Math.Min(sn, dn);
        if (m >= 1)
        {
            Lift97Kernel(l, h, h, e, c);
            if (m > 1)
            {
                Lift97Kernel(l + e, h, h + e, (m - 1) * e, c);
            }
        }
        if (m < sn)
        {
            Edge97Kernel(l + m * e, m == 0 ? h : h + (m - 1) * e, e, c + c);
        }
    }

    // High samples at odd positions: H_i += (L_i + L_{i+1}) * c; m = min(dn, sn - 1).
    private static void HighStep97Cas0(float* l, float* h, int sn, int dn, int e, float c)
    {
        var m = Math.Min(dn, sn - 1);
        if (m > 0)
        {
            Lift97Kernel(h, l, l + e, m * e, c);
        }
        if (m < dn)
        {
            Edge97Kernel(h + m * e, l + m * e, e, c + c);
        }
    }

    // Low samples at odd positions: L_i += (H_i + H_{i+1}) * c; m = min(sn, dn - 1).
    private static void LowStep97Cas1(float* l, float* h, int sn, int dn, int e, float c)
    {
        var m = Math.Min(sn, dn - 1);
        if (m > 0)
        {
            Lift97Kernel(l, h, h + e, m * e, c);
        }
        if (m < sn)
        {
            Edge97Kernel(l + m * e, h + m * e, e, c + c);
        }
    }

    // High samples at even positions: H_i += (L_{i-1} + L_i) * c (L_{-1} mirrors to L_0); m = min(dn, sn).
    private static void HighStep97Cas1(float* l, float* h, int sn, int dn, int e, float c)
    {
        var m = Math.Min(dn, sn);
        if (m >= 1)
        {
            Lift97Kernel(h, l, l, e, c);
            if (m > 1)
            {
                Lift97Kernel(h + e, l, l + e, (m - 1) * e, c);
            }
        }
        if (m < dn)
        {
            Edge97Kernel(h + m * e, m == 0 ? l : l + (m - 1) * e, e, c + c);
        }
    }

    /// <summary>t[k] = t[k] * c</summary>
    private static void Scale(float* t, int count, float c)
    {
        var k = 0;
        if (Vector256.IsHardwareAccelerated)
        {
            var vc = Vector256.Create(c);
            for (; k + 8 <= count; k += 8)
            {
                (Vector256.Load(t + k) * vc).Store(t + k);
            }
        }
        if (Vector128.IsHardwareAccelerated)
        {
            var vc = Vector128.Create(c);
            for (; k + 4 <= count; k += 4)
            {
                (Vector128.Load(t + k) * vc).Store(t + k);
            }
        }
        for (; k < count; k++)
        {
            t[k] = t[k] * c;
        }
    }

    /// <summary>t[k] = t[k] + ((a[k] + b[k]) * c) (no fused multiply-add, like the SSE path upstream).</summary>
    private static void Lift97Kernel(float* t, float* a, float* b, int count, float c)
    {
        var k = 0;
        if (Vector256.IsHardwareAccelerated)
        {
            var vc = Vector256.Create(c);
            for (; k + 8 <= count; k += 8)
            {
                (Vector256.Load(t + k) + (Vector256.Load(a + k) + Vector256.Load(b + k)) * vc).Store(t + k);
            }
        }
        if (Vector128.IsHardwareAccelerated)
        {
            var vc = Vector128.Create(c);
            for (; k + 4 <= count; k += 4)
            {
                (Vector128.Load(t + k) + (Vector128.Load(a + k) + Vector128.Load(b + k)) * vc).Store(t + k);
            }
        }
        for (; k < count; k++)
        {
            t[k] = t[k] + ((a[k] + b[k]) * c);
        }
    }

    /// <summary>t[k] = t[k] + (a[k] * c2) for the mirrored last sample.</summary>
    private static void Edge97Kernel(float* t, float* a, int count, float c2)
    {
        for (var k = 0; k < count; k++)
        {
            t[k] = t[k] + (a[k] * c2);
        }
    }
}
