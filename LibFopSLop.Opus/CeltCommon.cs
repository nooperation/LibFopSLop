// Port of libopus 1.6.1 celt/celt.c and the shared constants of celt/celt.h (float build) (see docs/opus-upstream.md).
// Copyright (c) 2007-2008 CSIRO, 2007-2010 Xiph.Org Foundation, 2008 Gregory Maxwell.
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE-Opus.txt)

namespace LibFopSLop.Opus;

internal static unsafe class CeltCommon
{
    public const int CombFilterMaxPeriod = 1024;
    public const int CombFilterMinPeriod = 15;

    public static readonly byte[] TrimIcdf = [126, 124, 119, 109, 87, 41, 19, 9, 4, 2, 0];
    public static readonly byte[] SpreadIcdf = [25, 23, 2, 0];
    public static readonly byte[] TapsetIcdf = [2, 1, 0];

    /// <summary>tf_select_table[LM][4*isTransient + 2*tf_select + per_band_flag].</summary>
    public static readonly sbyte[] TfSelectTable =
    [
        0, -1, 0, -1, 0, -1, 0, -1,
        0, -1, 0, -2, 1, 0, 1, -1,
        0, -2, 0, -3, 2, 0, 1, -1,
        0, -2, 0, -3, 3, 0, 1, -1,
    ];

    private static readonly float[] CombGains =
    [
        0.3066406250f, 0.2170410156f, 0.1296386719f,
        0.4638671875f, 0.2680664062f, 0f,
        0.7998046875f, 0.1000976562f, 0f,
    ];

    public static int ResamplingFactor(int rate) => rate switch
    {
        48000 => 1,
        24000 => 2,
        16000 => 3,
        12000 => 4,
        8000 => 6,
        _ => 0,
    };

    public static void InitCaps(CeltMode m, int[] cap, int lm, int c)
    {
        for (var i = 0; i < m.NbEBands; i++)
        {
            var n = (m.EBands[i + 1] - m.EBands[i]) << lm;
            cap[i] = (m.CacheCaps[(m.NbEBands * ((2 * lm) + c - 1)) + i] + 64) * c * n >> 2;
        }
    }

    private static void CombFilterConst(float* y, float* x, int t, int n, float g10, float g11, float g12)
    {
        var x4 = x[-t - 2];
        var x3 = x[-t - 1];
        var x2 = x[-t];
        var x1 = x[-t + 1];
        for (var i = 0; i < n; i++)
        {
            var x0 = x[i - t + 2];
            y[i] = x[i] + (g10 * x2) + (g11 * (x1 + x3)) + (g12 * (x0 + x4));
            x4 = x3;
            x3 = x2;
            x2 = x1;
            x1 = x0;
        }
    }

    /// <summary>comb_filter: the pitch pre/post-filter, cross-fading from (T0,g0,tapset0) to (T1,g1,tapset1) over the overlap.</summary>
    public static void CombFilter(float* y, float* x, int t0, int t1, int n, float g0, float g1, int tapset0, int tapset1, float[]? window, int overlap)
    {
        if (g0 == 0 && g1 == 0)
        {
            if (x != y)
            {
                Buffer.MemoryCopy(x, y, n * sizeof(float), n * sizeof(float));
            }

            return;
        }

        t0 = Math.Max(t0, CombFilterMinPeriod);
        t1 = Math.Max(t1, CombFilterMinPeriod);
        var g00 = g0 * CombGains[(tapset0 * 3) + 0];
        var g01 = g0 * CombGains[(tapset0 * 3) + 1];
        var g02 = g0 * CombGains[(tapset0 * 3) + 2];
        var g10 = g1 * CombGains[(tapset1 * 3) + 0];
        var g11 = g1 * CombGains[(tapset1 * 3) + 1];
        var g12 = g1 * CombGains[(tapset1 * 3) + 2];
        var x1 = x[-t1 + 1];
        var x2 = x[-t1];
        var x3 = x[-t1 - 1];
        var x4 = x[-t1 - 2];
        if (g0 == g1 && t0 == t1 && tapset0 == tapset1)
        {
            overlap = 0;
        }

        int i;
        for (i = 0; i < overlap; i++)
        {
            var x0 = x[i - t1 + 2];
            var f = window![i] * window[i];
            y[i] = x[i]
                + ((1f - f) * g00 * x[i - t0])
                + ((1f - f) * g01 * (x[i - t0 + 1] + x[i - t0 - 1]))
                + ((1f - f) * g02 * (x[i - t0 + 2] + x[i - t0 - 2]))
                + (f * g10 * x2)
                + (f * g11 * (x1 + x3))
                + (f * g12 * (x0 + x4));
            x4 = x3;
            x3 = x2;
            x2 = x1;
            x1 = x0;
        }

        if (g1 == 0)
        {
            if (x != y)
            {
                Buffer.MemoryCopy(x + overlap, y + overlap, (n - overlap) * sizeof(float), (n - overlap) * sizeof(float));
            }

            return;
        }

        CombFilterConst(y + i, x + i, t1, n - i, g10, g11, g12);
    }
}
