// Port of libopus 1.6.1 celt/pitch.c, celt/pitch.h and celt/celt_lpc.c (float build, C kernels) (see docs/opus-upstream.md).
// Copyright (c) 2007-2008 CSIRO, 2007-2009 Xiph.Org Foundation, 2009 Jean-Marc Valin.
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE-Opus.txt)

namespace LibFopSLop.Opus;

/// <summary>Pitch analysis (PLC and encoder pre-filter) and the LPC helpers used by the CELT PLC.</summary>
internal static unsafe class Pitch
{
    public const int LpcOrder = 24;

    private static readonly int[] SecondCheck = [0, 0, 3, 2, 3, 2, 5, 2, 3, 2, 3, 2, 5, 2, 3, 2];

    public static float InnerProd(float* x, float* y, int n)
    {
        float xy = 0;
        for (var i = 0; i < n; i++)
        {
            xy += x[i] * y[i];
        }

        return xy;
    }

    public static void DualInnerProd(float* x, float* y01, float* y02, int n, out float xy1, out float xy2)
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

    public static void XcorrKernel(float* x, float* y, float* sum, int len)
    {
        float y3 = 0;
        var y0 = *y++;
        var y1 = *y++;
        var y2 = *y++;
        int j;
        for (j = 0; j < len - 3; j += 4)
        {
            var tmp = *x++;
            y3 = *y++;
            sum[0] += tmp * y0;
            sum[1] += tmp * y1;
            sum[2] += tmp * y2;
            sum[3] += tmp * y3;
            tmp = *x++;
            y0 = *y++;
            sum[0] += tmp * y1;
            sum[1] += tmp * y2;
            sum[2] += tmp * y3;
            sum[3] += tmp * y0;
            tmp = *x++;
            y1 = *y++;
            sum[0] += tmp * y2;
            sum[1] += tmp * y3;
            sum[2] += tmp * y0;
            sum[3] += tmp * y1;
            tmp = *x++;
            y2 = *y++;
            sum[0] += tmp * y3;
            sum[1] += tmp * y0;
            sum[2] += tmp * y1;
            sum[3] += tmp * y2;
        }

        if (j++ < len)
        {
            var tmp = *x++;
            y3 = *y++;
            sum[0] += tmp * y0;
            sum[1] += tmp * y1;
            sum[2] += tmp * y2;
            sum[3] += tmp * y3;
        }

        if (j++ < len)
        {
            var tmp = *x++;
            y0 = *y++;
            sum[0] += tmp * y1;
            sum[1] += tmp * y2;
            sum[2] += tmp * y3;
            sum[3] += tmp * y0;
        }

        if (j < len)
        {
            var tmp = *x++;
            y1 = *y++;
            sum[0] += tmp * y2;
            sum[1] += tmp * y3;
            sum[2] += tmp * y0;
            sum[3] += tmp * y1;
        }
    }

    public static void PitchXcorr(float* x, float* y, float* xcorr, int len, int maxPitch)
    {
        var sum = stackalloc float[4];
        int i;
        for (i = 0; i < maxPitch - 3; i += 4)
        {
            sum[0] = sum[1] = sum[2] = sum[3] = 0;
            XcorrKernel(x, y + i, sum, len);
            xcorr[i] = sum[0];
            xcorr[i + 1] = sum[1];
            xcorr[i + 2] = sum[2];
            xcorr[i + 3] = sum[3];
        }

        for (; i < maxPitch; i++)
        {
            xcorr[i] = InnerProd(x, y + i, len);
        }
    }

    private static void FindBestPitch(float* xcorr, float* y, int len, int maxPitch, int* bestPitch)
    {
        float syy = 1;
        var bestNum = stackalloc float[2];
        var bestDen = stackalloc float[2];
        bestNum[0] = -1;
        bestNum[1] = -1;
        bestDen[0] = 0;
        bestDen[1] = 0;
        bestPitch[0] = 0;
        bestPitch[1] = 1;
        for (var j = 0; j < len; j++)
        {
            syy += y[j] * y[j];
        }

        for (var i = 0; i < maxPitch; i++)
        {
            if (xcorr[i] > 0)
            {
                var xcorr16 = xcorr[i];
                xcorr16 *= 1e-12f;
                var num = xcorr16 * xcorr16;
                if (num * bestDen[1] > bestNum[1] * syy)
                {
                    if (num * bestDen[0] > bestNum[0] * syy)
                    {
                        bestNum[1] = bestNum[0];
                        bestDen[1] = bestDen[0];
                        bestPitch[1] = bestPitch[0];
                        bestNum[0] = num;
                        bestDen[0] = syy;
                        bestPitch[0] = i;
                    }
                    else
                    {
                        bestNum[1] = num;
                        bestDen[1] = syy;
                        bestPitch[1] = i;
                    }
                }
            }

            syy += (y[i + len] * y[i + len]) - (y[i] * y[i]);
            syy = Math.Max(1, syy);
        }
    }

    private static void Fir5(float* x, float* num, int n)
    {
        var num0 = num[0];
        var num1 = num[1];
        var num2 = num[2];
        var num3 = num[3];
        var num4 = num[4];
        float mem0 = 0, mem1 = 0, mem2 = 0, mem3 = 0, mem4 = 0;
        for (var i = 0; i < n; i++)
        {
            var sum = x[i];
            sum += num0 * mem0;
            sum += num1 * mem1;
            sum += num2 * mem2;
            sum += num3 * mem3;
            sum += num4 * mem4;
            mem4 = mem3;
            mem3 = mem2;
            mem2 = mem1;
            mem1 = mem0;
            mem0 = x[i];
            x[i] = sum;
        }
    }

    public static void PitchDownsample(float** x, float* xLp, int len, int c, int factor)
    {
        var ac = stackalloc float[5];
        var tmp = 1f;
        var lpc = stackalloc float[4];
        var lpc2 = stackalloc float[5];
        const float c1 = .8f;
        var offset = factor / 2;
        for (var i = 1; i < len; i++)
        {
            xLp[i] = (.25f * x[0][(factor * i) - offset]) + (.25f * x[0][(factor * i) + offset]) + (.5f * x[0][factor * i]);
        }

        xLp[0] = (.25f * x[0][offset]) + (.5f * x[0][0]);
        if (c == 2)
        {
            for (var i = 1; i < len; i++)
            {
                xLp[i] += (.25f * x[1][(factor * i) - offset]) + (.25f * x[1][(factor * i) + offset]) + (.5f * x[1][factor * i]);
            }

            xLp[0] += (.25f * x[1][offset]) + (.5f * x[1][0]);
        }

        Autocorr(xLp, ac, null, 0, 4, len);
        ac[0] *= 1.0001f;
        for (var i = 1; i <= 4; i++)
        {
            ac[i] -= ac[i] * (.008f * i) * (.008f * i);
        }

        Lpc(lpc, ac, 4);
        for (var i = 0; i < 4; i++)
        {
            tmp = .9f * tmp;
            lpc[i] = lpc[i] * tmp;
        }

        lpc2[0] = lpc[0] + .8f;
        lpc2[1] = lpc[1] + (c1 * lpc[0]);
        lpc2[2] = lpc[2] + (c1 * lpc[1]);
        lpc2[3] = lpc[3] + (c1 * lpc[2]);
        lpc2[4] = c1 * lpc[3];
        Fir5(xLp, lpc2, len);
    }

    public static void PitchSearch(float* xLp, float* y, int len, int maxPitch, out int pitch)
    {
        var bestPitch = stackalloc int[2];
        var lag = len + maxPitch;
        var xLp4 = OpusScratch.Floats(OpusScratch.PitchXLp4, len >> 2);
        var yLp4 = OpusScratch.Floats(OpusScratch.PitchYLp4, lag >> 2);
        var xcorrArray = OpusScratch.Floats(OpusScratch.PitchXcorr, maxPitch >> 1);
        fixed (float* xLp4P = xLp4)
        fixed (float* yLp4P = yLp4)
        fixed (float* xcorr = xcorrArray)
        {
            for (var j = 0; j < len >> 2; j++)
            {
                xLp4P[j] = xLp[2 * j];
            }

            for (var j = 0; j < lag >> 2; j++)
            {
                yLp4P[j] = y[2 * j];
            }

            PitchXcorr(xLp4P, yLp4P, xcorr, len >> 2, maxPitch >> 2);
            FindBestPitch(xcorr, yLp4P, len >> 2, maxPitch >> 2, bestPitch);
            for (var i = 0; i < maxPitch >> 1; i++)
            {
                xcorr[i] = 0;
                if (Math.Abs(i - (2 * bestPitch[0])) > 2 && Math.Abs(i - (2 * bestPitch[1])) > 2)
                {
                    continue;
                }

                var sum = InnerProd(xLp, y + i, len >> 1);
                xcorr[i] = Math.Max(-1, sum);
            }

            FindBestPitch(xcorr, y, len >> 1, maxPitch >> 1, bestPitch);
            int offset;
            if (bestPitch[0] > 0 && bestPitch[0] < (maxPitch >> 1) - 1)
            {
                var a = xcorr[bestPitch[0] - 1];
                var b = xcorr[bestPitch[0]];
                var cc = xcorr[bestPitch[0] + 1];
                if (cc - a > .7f * (b - a))
                {
                    offset = 1;
                }
                else if (a - cc > .7f * (b - cc))
                {
                    offset = -1;
                }
                else
                {
                    offset = 0;
                }
            }
            else
            {
                offset = 0;
            }

            pitch = (2 * bestPitch[0]) - offset;
        }
    }

    private static float ComputePitchGain(float xy, float xx, float yy) => xy / MathOps.Sqrt(1 + (xx * yy));

    public static float RemoveDoubling(float* x, int maxPeriod, int minPeriod, int n, ref int t0Out, int prevPeriod, float prevGain)
    {
        var minPeriod0 = minPeriod;
        maxPeriod /= 2;
        minPeriod /= 2;
        t0Out /= 2;
        prevPeriod /= 2;
        n /= 2;
        x += maxPeriod;
        if (t0Out >= maxPeriod)
        {
            t0Out = maxPeriod - 1;
        }

        int t, t0;
        t = t0 = t0Out;
        var yyLookupArray = OpusScratch.Floats(OpusScratch.PitchYyLookup, maxPeriod + 1);
        float g, g0, pg;
        fixed (float* yyLookup = yyLookupArray)
        {
            DualInnerProd(x, x, x - t0, n, out var xx, out var xy);
            yyLookup[0] = xx;
            var yy = xx;
            for (var i = 1; i <= maxPeriod; i++)
            {
                yy = yy + (x[-i] * x[-i]) - (x[n - i] * x[n - i]);
                yyLookup[i] = Math.Max(0, yy);
            }

            yy = yyLookup[t0];
            var bestXy = xy;
            var bestYy = yy;
            g = g0 = ComputePitchGain(xy, xx, yy);
            for (var k = 2; k <= 15; k++)
            {
                var t1 = (int)((uint)((2 * t0) + k) / (uint)(2 * k));
                if (t1 < minPeriod)
                {
                    break;
                }

                int t1b;
                if (k == 2)
                {
                    t1b = t1 + t0 > maxPeriod ? t0 : t0 + t1;
                }
                else
                {
                    t1b = (int)((uint)((2 * SecondCheck[k] * t0) + k) / (uint)(2 * k));
                }

                DualInnerProd(x, x - t1, x - t1b, n, out xy, out var xy2);
                xy = .5f * (xy + xy2);
                yy = .5f * (yyLookup[t1] + yyLookup[t1b]);
                var g1 = ComputePitchGain(xy, xx, yy);
                float cont;
                if (Math.Abs(t1 - prevPeriod) <= 1)
                {
                    cont = prevGain;
                }
                else if (Math.Abs(t1 - prevPeriod) <= 2 && 5 * k * k < t0)
                {
                    cont = .5f * prevGain;
                }
                else
                {
                    cont = 0;
                }

                var thresh = Math.Max(.3f, (.7f * g0) - cont);
                if (t1 < 3 * minPeriod)
                {
                    thresh = Math.Max(.4f, (.85f * g0) - cont);
                }
                else if (t1 < 2 * minPeriod)
                {
                    thresh = Math.Max(.5f, (.9f * g0) - cont);
                }

                if (g1 > thresh)
                {
                    bestXy = xy;
                    bestYy = yy;
                    t = t1;
                    g = g1;
                }
            }

            bestXy = Math.Max(0, bestXy);
            pg = bestYy <= bestXy ? 1f : bestXy / (bestYy + 1);
            var xcorr = stackalloc float[3];
            for (var k = 0; k < 3; k++)
            {
                xcorr[k] = InnerProd(x, x - (t + k - 1), n);
            }

            int offset;
            if (xcorr[2] - xcorr[0] > .7f * (xcorr[1] - xcorr[0]))
            {
                offset = 1;
            }
            else if (xcorr[0] - xcorr[2] > .7f * (xcorr[1] - xcorr[2]))
            {
                offset = -1;
            }
            else
            {
                offset = 0;
            }

            if (pg > g)
            {
                pg = g;
            }

            t0Out = (2 * t) + offset;
            if (t0Out < minPeriod0)
            {
                t0Out = minPeriod0;
            }
        }

        return pg;
    }

    /// <summary>_celt_lpc: Levinson-Durbin recursion.</summary>
    public static void Lpc(float* lpc, float* ac, int p)
    {
        var error = ac[0];
        new Span<float>(lpc, p).Clear();
        if (ac[0] > 1e-10f)
        {
            for (var i = 0; i < p; i++)
            {
                float rr = 0;
                for (var j = 0; j < i; j++)
                {
                    rr += lpc[j] * ac[i - j];
                }

                rr += ac[i + 1];
                var r = -(rr / error);
                lpc[i] = r;
                for (var j = 0; j < (i + 1) >> 1; j++)
                {
                    var tmp1 = lpc[j];
                    var tmp2 = lpc[i - 1 - j];
                    lpc[j] = tmp1 + (r * tmp2);
                    lpc[i - 1 - j] = tmp2 + (r * tmp1);
                }

                error -= r * r * error;
                if (error <= .001f * ac[0])
                {
                    break;
                }
            }
        }
    }

    /// <summary>celt_fir_c: x must have ord samples of history before it; x and y must not overlap.</summary>
    public static void Fir(float* x, float* num, float* y, int n, int ord)
    {
        var rnum = stackalloc float[ord];
        for (var i = 0; i < ord; i++)
        {
            rnum[i] = num[ord - i - 1];
        }

        var sum = stackalloc float[4];
        int k;
        for (k = 0; k < n - 3; k += 4)
        {
            sum[0] = x[k];
            sum[1] = x[k + 1];
            sum[2] = x[k + 2];
            sum[3] = x[k + 3];
            XcorrKernel(rnum, x + k - ord, sum, ord);
            y[k] = sum[0];
            y[k + 1] = sum[1];
            y[k + 2] = sum[2];
            y[k + 3] = sum[3];
        }

        for (; k < n; k++)
        {
            var s = x[k];
            for (var j = 0; j < ord; j++)
            {
                s += rnum[j] * x[k + j - ord];
            }

            y[k] = s;
        }
    }

    /// <summary>celt_iir: in-place allowed (x may equal y).</summary>
    public static void Iir(float* x, float* den, float* yOut, int n, int ord, float* mem)
    {
        var rden = stackalloc float[ord];
        var yArray = OpusScratch.Floats(OpusScratch.IirY, n + ord);
        fixed (float* y = yArray)
        {
            for (var i = 0; i < ord; i++)
            {
                rden[i] = den[ord - i - 1];
            }

            for (var i = 0; i < ord; i++)
            {
                y[i] = -mem[ord - i - 1];
            }

            var sum = stackalloc float[4];
            int k;
            for (k = 0; k < n - 3; k += 4)
            {
                sum[0] = x[k];
                sum[1] = x[k + 1];
                sum[2] = x[k + 2];
                sum[3] = x[k + 3];
                XcorrKernel(rden, y + k, sum, ord);
                y[k + ord] = -sum[0];
                yOut[k] = sum[0];
                sum[1] += y[k + ord] * den[0];
                y[k + ord + 1] = -sum[1];
                yOut[k + 1] = sum[1];
                sum[2] += y[k + ord + 1] * den[0];
                sum[2] += y[k + ord] * den[1];
                y[k + ord + 2] = -sum[2];
                yOut[k + 2] = sum[2];
                sum[3] += y[k + ord + 2] * den[0];
                sum[3] += y[k + ord + 1] * den[1];
                sum[3] += y[k + ord] * den[2];
                y[k + ord + 3] = -sum[3];
                yOut[k + 3] = sum[3];
            }

            for (; k < n; k++)
            {
                var s = x[k];
                for (var j = 0; j < ord; j++)
                {
                    s -= rden[j] * y[k + j];
                }

                y[k + ord] = s;
                yOut[k] = s;
            }

            for (var i = 0; i < ord; i++)
            {
                mem[i] = yOut[n - i - 1];
            }
        }
    }

    /// <summary>_celt_autocorr: ac[0..lag] of x (optionally windowed at both ends).</summary>
    public static void Autocorr(float* x, float* ac, float[]? window, int overlap, int lag, int n)
    {
        var fastN = n - lag;
        var xxArray = overlap == 0 ? null : new float[n];
        fixed (float* xx = xxArray)
        {
            var xptr = x;
            if (overlap != 0)
            {
                for (var i = 0; i < n; i++)
                {
                    xx[i] = x[i];
                }

                for (var i = 0; i < overlap; i++)
                {
                    var w = window![i];
                    xx[i] = x[i] * w;
                    xx[n - i - 1] = x[n - i - 1] * w;
                }

                xptr = xx;
            }

            PitchXcorr(xptr, xptr, ac, fastN, lag + 1);
            for (var k = 0; k <= lag; k++)
            {
                float d = 0;
                for (var i = k + fastN; i < n; i++)
                {
                    d += xptr[i] * xptr[i - k];
                }

                ac[k] += d;
            }
        }
    }
}
