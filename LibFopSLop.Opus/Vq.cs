// Port of libopus 1.6.1 celt/vq.c and the C inner products of celt/pitch.h (float build) (see docs/opus-upstream.md).
// Copyright (c) 2007-2008 CSIRO, 2007-2009 Xiph.Org Foundation.
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE-Opus.txt)

namespace LibFopSLop.Opus;

internal static class Vq
{
    public const int SpreadNone = 0;
    public const int SpreadLight = 1;
    public const int SpreadNormal = 2;
    public const int SpreadAggressive = 3;

    private static readonly int[] SpreadFactor = [15, 10, 5];

    public static float InnerProd(ReadOnlySpan<float> x, ReadOnlySpan<float> y, int n)
    {
        float xy = 0;
        for (var i = 0; i < n; i++)
        {
            xy += x[i] * y[i];
        }

        return xy;
    }

    public static void DualInnerProd(ReadOnlySpan<float> x, ReadOnlySpan<float> y01, ReadOnlySpan<float> y02, int n, out float xy1, out float xy2)
    {
        float xy01 = 0, xy02 = 0;
        for (var i = 0; i < n; i++)
        {
            xy01 += x[i] * y01[i];
            xy02 += x[i] * y02[i];
        }

        xy1 = xy01;
        xy2 = xy02;
    }

    private static void ExpRotation1(Span<float> x, int len, int stride, float c, float s)
    {
        var ms = -s;
        for (var i = 0; i < len - stride; i++)
        {
            var x1 = x[i];
            var x2 = x[i + stride];
            x[i + stride] = (c * x2) + (s * x1);
            x[i] = (c * x1) + (ms * x2);
        }

        for (var i = len - (2 * stride) - 1; i >= 0; i--)
        {
            var x1 = x[i];
            var x2 = x[i + stride];
            x[i + stride] = (c * x2) + (s * x1);
            x[i] = (c * x1) + (ms * x2);
        }
    }

    public static void ExpRotation(Span<float> x, int len, int dir, int stride, int k, int spread)
    {
        if (2 * k >= len || spread == SpreadNone)
        {
            return;
        }

        var factor = SpreadFactor[spread - 1];
        var gain = (float)len / (len + (factor * k));
        var theta = .5f * (gain * gain);
        var c = MathOps.CosNorm(theta);
        var s = MathOps.CosNorm(1f - theta);
        var stride2 = 0;
        if (len >= 8 * stride)
        {
            stride2 = 1;
            while ((((stride2 * stride2) + stride2) * stride) + (stride >> 2) < len)
            {
                stride2++;
            }
        }

        len = (int)((uint)len / (uint)stride);
        for (var i = 0; i < stride; i++)
        {
            var band = x.Slice(i * len, len);
            if (dir < 0)
            {
                if (stride2 != 0)
                {
                    ExpRotation1(band, len, stride2, s, c);
                }

                ExpRotation1(band, len, 1, c, s);
            }
            else
            {
                ExpRotation1(band, len, 1, c, -s);
                if (stride2 != 0)
                {
                    ExpRotation1(band, len, stride2, s, -c);
                }
            }
        }
    }

    private static void NormaliseResidual(ReadOnlySpan<int> iy, Span<float> x, int n, float ryy, float gain)
    {
        var g = MathOps.Rsqrt(ryy) * gain;
        var i = 0;
        do
        {
            x[i] = iy[i] * g;
        }
        while (++i < n);
    }

    private static uint ExtractCollapseMask(ReadOnlySpan<int> iy, int n, int b)
    {
        if (b <= 1)
        {
            return 1;
        }

        var n0 = (int)((uint)n / (uint)b);
        uint collapseMask = 0;
        var i = 0;
        do
        {
            var tmp = 0;
            var j = 0;
            do
            {
                tmp |= iy[(i * n0) + j];
            }
            while (++j < n0);
            collapseMask |= (tmp != 0 ? 1u : 0u) << i;
        }
        while (++i < b);
        return collapseMask;
    }

    /// <summary>op_pvq_search_c: the K-pulse codeword closest in direction to X (X is made non-negative).</summary>
    public static float PvqSearch(Span<float> x, Span<int> iy, int k, int n)
    {
        Span<float> y = n <= 256 ? stackalloc float[n] : new float[n];
        Span<int> signx = n <= 256 ? stackalloc int[n] : new int[n];
        float sum = 0;
        var j = 0;
        do
        {
            signx[j] = x[j] < 0 ? 1 : 0;
            x[j] = Math.Abs(x[j]);
            iy[j] = 0;
            y[j] = 0;
        }
        while (++j < n);

        float xy = 0, yy = 0;
        var pulsesLeft = k;
        if (k > (n >> 1))
        {
            j = 0;
            do
            {
                sum += x[j];
            }
            while (++j < n);

            if (!(sum > MathOps.Epsilon && sum < 64))
            {
                x[0] = 1f;
                j = 1;
                do
                {
                    x[j] = 0;
                }
                while (++j < n);
                sum = 1f;
            }

            var rcp = (k + 0.8f) * MathOps.Rcp(sum);
            j = 0;
            do
            {
                iy[j] = (int)Math.Floor(rcp * x[j]);
                y[j] = iy[j];
                yy += y[j] * y[j];
                xy += x[j] * y[j];
                y[j] *= 2;
                pulsesLeft -= iy[j];
            }
            while (++j < n);
        }

        if (pulsesLeft > n + 3)
        {
            float tmp = pulsesLeft;
            yy += tmp * tmp;
            yy += tmp * y[0];
            iy[0] += pulsesLeft;
            pulsesLeft = 0;
        }

        for (var i = 0; i < pulsesLeft; i++)
        {
            var bestId = 0;
            yy += 1;
            var rxy = xy + x[0];
            var ryy = yy + y[0];
            rxy *= rxy;
            var bestDen = ryy;
            var bestNum = rxy;
            j = 1;
            do
            {
                rxy = xy + x[j];
                ryy = yy + y[j];
                rxy *= rxy;
                if (bestDen * rxy > ryy * bestNum)
                {
                    bestDen = ryy;
                    bestNum = rxy;
                    bestId = j;
                }
            }
            while (++j < n);

            xy += x[bestId];
            yy += y[bestId];
            y[bestId] += 2;
            iy[bestId]++;
        }

        j = 0;
        do
        {
            iy[j] = (iy[j] ^ -signx[j]) + signx[j];
        }
        while (++j < n);
        return yy;
    }

    public static uint AlgQuant(Span<float> x, int n, int k, int spread, int b, RangeCoder enc, float gain, bool resynth)
    {
        Span<int> iy = n + 3 <= 256 ? stackalloc int[n + 3] : new int[n + 3];
        ExpRotation(x, n, 1, b, k, spread);
        var yy = PvqSearch(x, iy, k, n);
        var collapseMask = ExtractCollapseMask(iy, n, b);
        Cwrs.EncodePulses(iy, n, k, enc);
        if (resynth)
        {
            NormaliseResidual(iy, x, n, yy, gain);
            ExpRotation(x, n, -1, b, k, spread);
        }

        return collapseMask;
    }

    public static uint AlgUnquant(Span<float> x, int n, int k, int spread, int b, RangeCoder dec, float gain)
    {
        Span<int> iy = n <= 256 ? stackalloc int[n] : new int[n];
        var ryy = Cwrs.DecodePulses(iy, n, k, dec);
        NormaliseResidual(iy, x, n, ryy, gain);
        ExpRotation(x, n, -1, b, k, spread);
        return ExtractCollapseMask(iy, n, b);
    }

    public static void RenormaliseVector(Span<float> x, int n, float gain)
    {
        var e = MathOps.Epsilon + InnerProd(x, x, n);
        var g = MathOps.Rsqrt(e) * gain;
        for (var i = 0; i < n; i++)
        {
            x[i] = g * x[i];
        }
    }

    /// <summary>celt_atan_norm / celt_atan2p_norm from mathops.h.</summary>
    private static float AtanNorm(float x)
    {
        const float twoOverPi = 0.636619772367581f;
        var xSq = x * x;
        var poly = -4.3554059229791164398193359375e-03f;
        poly = 2.30401363223791122436523437500e-02f + (xSq * poly);
        poly = -5.7773590087890625000000000000e-02f + (xSq * poly);
        poly = 9.79423448443412780761718750000e-02f + (xSq * poly);
        poly = -1.3976582884788513183593750000e-01f + (xSq * poly);
        poly = 1.99627041816711425781250000000e-01f + (xSq * poly);
        poly = -3.3331659436225891113281250000e-01f + (xSq * poly);
        return twoOverPi * (x + (x * xSq * poly));
    }

    public static float Atan2pNorm(float y, float x)
    {
        if ((x * x) + (y * y) < 1e-18f)
        {
            return 0;
        }

        return y < x ? AtanNorm(y / x) : 1f - AtanNorm(x / y);
    }

    public static int StereoItheta(ReadOnlySpan<float> x, ReadOnlySpan<float> y, bool stereo, int n)
    {
        float emid = 0, eside = 0;
        if (stereo)
        {
            for (var i = 0; i < n; i++)
            {
                var m = x[i] + y[i];
                var s = x[i] - y[i];
                emid += m * m;
                eside += s * s;
            }
        }
        else
        {
            emid += InnerProd(x, x, n);
            eside += InnerProd(y, y, n);
        }

        var mid = MathOps.Sqrt(emid);
        var side = MathOps.Sqrt(eside);
        return (int)Math.Floor(.5f + (65536f * 16384 * Atan2pNorm(side, mid)));
    }
}
