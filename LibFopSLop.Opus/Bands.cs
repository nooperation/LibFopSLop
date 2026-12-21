// Port of libopus 1.6.1 celt/bands.c (float build, no QEXT) (see docs/opus-upstream.md).
// Copyright (c) 2007-2008 CSIRO, 2007-2009 Xiph.Org Foundation, 2008-2009 Gregory Maxwell.
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE-Opus.txt)

namespace LibFopSLop.Opus;

/// <summary>Band energy normalisation, PVQ band coding with stereo/time-frequency splits, folding and anti-collapse.</summary>
internal static unsafe class Bands
{
    private const int BitRes = RangeCoder.BitRes;
    private const float MinStereoEnergy = 1e-10f;

    private static readonly int[] OrderyTable =
    [
        1, 0,
        3, 0, 2, 1,
        7, 0, 4, 3, 6, 1, 5, 2,
        15, 0, 8, 7, 12, 3, 11, 4, 14, 1, 9, 6, 13, 2, 10, 5,
    ];

    private static readonly short[] Exp2Table8 = [16384, 17866, 19483, 21247, 23170, 25267, 27554, 30048];
    private static readonly byte[] BitInterleaveTable = [0, 1, 1, 1, 2, 3, 3, 3, 2, 3, 3, 3, 2, 3, 3, 3];
    private static readonly byte[] BitDeinterleaveTable =
    [
        0x00, 0x03, 0x0C, 0x0F, 0x30, 0x33, 0x3C, 0x3F,
        0xC0, 0xC3, 0xCC, 0xCF, 0xF0, 0xF3, 0xFC, 0xFF,
    ];

    private struct BandCtx
    {
        public bool Encode;
        public bool Resynth;
        public CeltMode M;
        public int I;
        public int Intensity;
        public int Spread;
        public int TfChange;
        public RangeCoder Ec;
        public int RemainingBits;
        public float* BandE;
        public uint Seed;
        public int ThetaRound;
        public bool DisableInv;
        public bool AvoidSplitNoise;
    }

    private struct SplitCtx
    {
        public bool Inv;
        public int Imid;
        public int Iside;
        public int Delta;
        public int Itheta;
        public int Qalloc;
    }

    internal static int FracMul16(int a, int b) => (16384 + ((short)a * (short)b)) >> 15;

    public static int HysteresisDecision(float val, ReadOnlySpan<float> thresholds, ReadOnlySpan<float> hysteresis, int n, int prev)
    {
        int i;
        for (i = 0; i < n; i++)
        {
            if (val < thresholds[i])
            {
                break;
            }
        }

        if (i > prev && val < thresholds[prev] + hysteresis[prev])
        {
            i = prev;
        }

        if (i < prev && val > thresholds[prev - 1] - hysteresis[prev - 1])
        {
            i = prev;
        }

        return i;
    }

    public static uint LcgRand(uint seed) => unchecked((1664525 * seed) + 1013904223);

    public static int BitexactCos(int x)
    {
        var tmp = (4096 + ((short)x * (short)x)) >> 13;
        var x2 = (short)tmp;
        x2 = (short)((32767 - x2) + FracMul16(x2, -7651 + FracMul16(x2, 8277 + FracMul16(-626, x2))));
        return (short)(1 + x2);
    }

    public static int BitexactLog2tan(int isin, int icos)
    {
        var lc = RangeCoder.Ilog((uint)icos);
        var ls = RangeCoder.Ilog((uint)isin);
        icos <<= 15 - lc;
        isin <<= 15 - ls;
        return ((ls - lc) * (1 << 11))
            + FracMul16(isin, FracMul16(isin, -2597) + 7932)
            - FracMul16(icos, FracMul16(icos, -2597) + 7932);
    }

    public static void ComputeBandEnergies(CeltMode m, float* x, float* bandE, int end, int c, int lm)
    {
        var eBands = m.EBands;
        var n = m.ShortMdctSize << lm;
        var ch = 0;
        do
        {
            for (var i = 0; i < end; i++)
            {
                var start = x + (ch * n) + (eBands[i] << lm);
                var len = (eBands[i + 1] - eBands[i]) << lm;
                float sum = 0;
                for (var j = 0; j < len; j++)
                {
                    sum += start[j] * start[j];
                }

                bandE[i + (ch * m.NbEBands)] = MathOps.Sqrt(1e-27f + sum);
            }
        }
        while (++ch < c);
    }

    public static void NormaliseBands(CeltMode m, float* freq, float* x, float* bandE, int end, int c, int mm)
    {
        var eBands = m.EBands;
        var n = mm * m.ShortMdctSize;
        var ch = 0;
        do
        {
            for (var i = 0; i < end; i++)
            {
                var g = 1f / (1e-27f + bandE[i + (ch * m.NbEBands)]);
                for (var j = mm * eBands[i]; j < mm * eBands[i + 1]; j++)
                {
                    x[j + (ch * n)] = freq[j + (ch * n)] * g;
                }
            }
        }
        while (++ch < c);
    }

    public static void DenormaliseBands(CeltMode m, float* x, float* freq, float* bandLogE, int start, int end, int mm, int downsample, bool silence)
    {
        var eBands = m.EBands;
        var n = mm * m.ShortMdctSize;
        var bound = mm * eBands[end];
        if (downsample != 1)
        {
            bound = Math.Min(bound, n / downsample);
        }

        if (silence)
        {
            bound = 0;
            start = end = 0;
        }

        var f = freq;
        var xp = x + (mm * eBands[start]);
        if (start != 0)
        {
            for (var i = 0; i < mm * eBands[start]; i++)
            {
                *f++ = 0;
            }
        }
        else
        {
            f += mm * eBands[start];
        }

        for (var i = start; i < end; i++)
        {
            var j = mm * eBands[i];
            var bandEnd = mm * eBands[i + 1];
            var lg = bandLogE[i] + CeltEnergy.EMeans[i];
            var g = MathOps.Exp2(Math.Min(32f, lg));
            do
            {
                *f++ = *xp * g;
                xp++;
            }
            while (++j < bandEnd);
        }

        new Span<float>(freq + bound, n - bound).Clear();
    }

    public static void AntiCollapse(CeltMode m, float* x, byte* collapseMasks, int lm, int c, int size, int start, int end, float* logE,
        float* prev1LogE, float* prev2LogE, int* pulses, uint seed, bool encode)
    {
        for (var i = start; i < end; i++)
        {
            var n0 = m.EBands[i + 1] - m.EBands[i];
            var depth = (int)((uint)(1 + pulses[i]) / (uint)n0) >> lm;
            var thresh = .5f * MathOps.Exp2(-.125f * depth);
            var sqrt1 = MathOps.Rsqrt(n0 << lm);
            var ch = 0;
            do
            {
                var renormalize = false;
                var prev1 = prev1LogE[(ch * m.NbEBands) + i];
                var prev2 = prev2LogE[(ch * m.NbEBands) + i];
                if (!encode && c == 1)
                {
                    prev1 = Math.Max(prev1, prev1LogE[m.NbEBands + i]);
                    prev2 = Math.Max(prev2, prev2LogE[m.NbEBands + i]);
                }

                var ediff = logE[(ch * m.NbEBands) + i] - Math.Min(prev1, prev2);
                ediff = Math.Max(0, ediff);
                var r = 2f * MathOps.Exp2(-ediff);
                if (lm == 3)
                {
                    r *= 1.41421356f;
                }

                r = Math.Min(thresh, r);
                r *= sqrt1;
                var xp = x + (ch * size) + (m.EBands[i] << lm);
                for (var k = 0; k < 1 << lm; k++)
                {
                    if ((collapseMasks[(i * c) + ch] & (1 << k)) == 0)
                    {
                        for (var j = 0; j < n0; j++)
                        {
                            seed = LcgRand(seed);
                            xp[(j << lm) + k] = (seed & 0x8000) != 0 ? r : -r;
                        }

                        renormalize = true;
                    }
                }

                if (renormalize)
                {
                    Vq.RenormaliseVector(new Span<float>(xp, n0 << lm), n0 << lm, 1f);
                }
            }
            while (++ch < c);
        }
    }

    private static void ComputeChannelWeights(float ex, float ey, Span<float> w)
    {
        var minE = Math.Min(ex, ey);
        ex += minE / 3;
        ey += minE / 3;
        w[0] = ex;
        w[1] = ey;
    }

    private static void IntensityStereo(CeltMode m, float* x, float* y, float* bandE, int bandId, int n)
    {
        var left = bandE[bandId];
        var right = bandE[bandId + m.NbEBands];
        var norm = MathOps.Epsilon + MathOps.Sqrt(MathOps.Epsilon + (left * left) + (right * right));
        var a1 = left / norm;
        var a2 = right / norm;
        for (var j = 0; j < n; j++)
        {
            x[j] = (a1 * x[j]) + (a2 * y[j]);
        }
    }

    private static void StereoSplit(float* x, float* y, int n)
    {
        for (var j = 0; j < n; j++)
        {
            var l = .70710678f * x[j];
            var r = .70710678f * y[j];
            x[j] = l + r;
            y[j] = r - l;
        }
    }

    private static void StereoMerge(float* x, float* y, float mid, int n)
    {
        var xp = Dot(y, x, n);
        var side = Dot(y, y, n);
        xp = mid * xp;
        var el = (mid * mid) + side - (2 * xp);
        var er = (mid * mid) + side + (2 * xp);
        if (er < 6e-4f || el < 6e-4f)
        {
            Buffer.MemoryCopy(x, y, n * sizeof(float), n * sizeof(float));
            return;
        }

        var lgain = MathOps.Rsqrt(el);
        var rgain = MathOps.Rsqrt(er);
        for (var j = 0; j < n; j++)
        {
            var l = mid * x[j];
            var r = y[j];
            x[j] = lgain * (l - r);
            y[j] = rgain * (l + r);
        }
    }

    public static int SpreadingDecision(CeltMode m, float* x, ref int average, int lastDecision, ref int hfAverage, ref int tapsetDecision, bool updateHf,
        int end, int c, int mm, int* spreadWeight)
    {
        var eBands = m.EBands;
        var sum = 0;
        var nbBands = 0;
        var hfSum = 0;
        var n0 = mm * m.ShortMdctSize;
        if (mm * (eBands[end] - eBands[end - 1]) <= 8)
        {
            return Vq.SpreadNone;
        }

        var ch = 0;
        do
        {
            for (var i = 0; i < end; i++)
            {
                var xp = x + (mm * eBands[i]) + (ch * n0);
                var n = mm * (eBands[i + 1] - eBands[i]);
                if (n <= 8)
                {
                    continue;
                }

                int t0 = 0, t1 = 0, t2 = 0;
                for (var j = 0; j < n; j++)
                {
                    var x2N = xp[j] * xp[j] * n;
                    if (x2N < 0.25f)
                    {
                        t0++;
                    }

                    if (x2N < 0.0625f)
                    {
                        t1++;
                    }

                    if (x2N < 0.015625f)
                    {
                        t2++;
                    }
                }

                if (i > m.NbEBands - 4)
                {
                    hfSum += (int)((uint)(32 * (t1 + t0)) / (uint)n);
                }

                var tmp = (2 * t2 >= n ? 1 : 0) + (2 * t1 >= n ? 1 : 0) + (2 * t0 >= n ? 1 : 0);
                sum += tmp * spreadWeight[i];
                nbBands += spreadWeight[i];
            }
        }
        while (++ch < c);

        if (updateHf)
        {
            if (hfSum != 0)
            {
                hfSum = (int)((uint)hfSum / (uint)(c * (4 - m.NbEBands + end)));
            }

            hfAverage = (hfAverage + hfSum) >> 1;
            hfSum = hfAverage;
            if (tapsetDecision == 2)
            {
                hfSum += 4;
            }
            else if (tapsetDecision == 0)
            {
                hfSum -= 4;
            }

            tapsetDecision = hfSum > 22 ? 2 : hfSum > 18 ? 1 : 0;
        }

        sum = (int)((uint)(sum << 8) / (uint)nbBands);
        sum = (sum + average) >> 1;
        average = sum;
        sum = ((3 * sum) + (((3 - lastDecision) << 7) + 64) + 2) >> 2;
        if (sum < 80)
        {
            return Vq.SpreadAggressive;
        }

        if (sum < 256)
        {
            return Vq.SpreadNormal;
        }

        return sum < 384 ? Vq.SpreadLight : Vq.SpreadNone;
    }

    private static void DeinterleaveHadamard(float* x, int n0, int stride, bool hadamard)
    {
        var n = n0 * stride;
        Span<float> tmp = n <= 512 ? stackalloc float[n] : new float[n];
        if (hadamard)
        {
            var ordery = stride - 2;
            for (var i = 0; i < stride; i++)
            {
                for (var j = 0; j < n0; j++)
                {
                    tmp[(OrderyTable[ordery + i] * n0) + j] = x[(j * stride) + i];
                }
            }
        }
        else
        {
            for (var i = 0; i < stride; i++)
            {
                for (var j = 0; j < n0; j++)
                {
                    tmp[(i * n0) + j] = x[(j * stride) + i];
                }
            }
        }

        tmp.CopyTo(new Span<float>(x, n));
    }

    private static void InterleaveHadamard(float* x, int n0, int stride, bool hadamard)
    {
        var n = n0 * stride;
        Span<float> tmp = n <= 512 ? stackalloc float[n] : new float[n];
        if (hadamard)
        {
            var ordery = stride - 2;
            for (var i = 0; i < stride; i++)
            {
                for (var j = 0; j < n0; j++)
                {
                    tmp[(j * stride) + i] = x[(OrderyTable[ordery + i] * n0) + j];
                }
            }
        }
        else
        {
            for (var i = 0; i < stride; i++)
            {
                for (var j = 0; j < n0; j++)
                {
                    tmp[(j * stride) + i] = x[(i * n0) + j];
                }
            }
        }

        tmp.CopyTo(new Span<float>(x, n));
    }

    public static void Haar1(float* x, int n0, int stride)
    {
        n0 >>= 1;
        for (var i = 0; i < stride; i++)
        {
            for (var j = 0; j < n0; j++)
            {
                var tmp1 = .70710678f * x[(stride * 2 * j) + i];
                var tmp2 = .70710678f * x[(stride * ((2 * j) + 1)) + i];
                x[(stride * 2 * j) + i] = tmp1 + tmp2;
                x[(stride * ((2 * j) + 1)) + i] = tmp1 - tmp2;
            }
        }
    }

    private static int ComputeQn(int n, int b, int offset, int pulseCap, bool stereo)
    {
        var n2 = (2 * n) - 1;
        if (stereo && n == 2)
        {
            n2--;
        }

        var qb = (b + (n2 * offset)) / n2;
        qb = Math.Min(b - pulseCap - (4 << BitRes), qb);
        qb = Math.Min(8 << BitRes, qb);
        int qn;
        if (qb < (1 << BitRes >> 1))
        {
            qn = 1;
        }
        else
        {
            qn = Exp2Table8[qb & 0x7] >> (14 - (qb >> BitRes));
            qn = (qn + 1) >> 1 << 1;
        }

        return qn;
    }

    private static void ComputeTheta(ref BandCtx ctx, out SplitCtx sctx, float* x, float* y, int n, ref int b, int bb, int b0, int lm, bool stereo, ref int fill)
    {
        var itheta = 0;
        int delta, imid, iside;
        var inv = false;
        var encode = ctx.Encode;
        var m = ctx.M;
        var i = ctx.I;
        var intensity = ctx.Intensity;
        var ec = ctx.Ec;
        var bandE = ctx.BandE;
        var pulseCap = m.LogN[i] + (lm * (1 << BitRes));
        var offset = (pulseCap >> 1) - (stereo && n == 2 ? CeltRate.QthetaOffsetTwophase : CeltRate.QthetaOffset);
        var qn = ComputeQn(n, b, offset, pulseCap, stereo);
        if (stereo && i >= intensity)
        {
            qn = 1;
        }

        if (encode)
        {
            itheta = Vq.StereoItheta(new ReadOnlySpan<float>(x, n), new ReadOnlySpan<float>(y, n), stereo, n) >> 16;
        }

        var tell = (int)ec.TellFrac();
        if (qn != 1)
        {
            if (encode)
            {
                if (!stereo || ctx.ThetaRound == 0)
                {
                    itheta = ((itheta * qn) + 8192) >> 14;
                    if (!stereo && ctx.AvoidSplitNoise && itheta > 0 && itheta < qn)
                    {
                        var unquantized = (int)((uint)(itheta * 16384) / (uint)qn);
                        imid = BitexactCos((short)unquantized);
                        iside = BitexactCos((short)(16384 - unquantized));
                        delta = FracMul16((n - 1) << 7, BitexactLog2tan(iside, imid));
                        if (delta > b)
                        {
                            itheta = qn;
                        }
                        else if (delta < -b)
                        {
                            itheta = 0;
                        }
                    }
                }
                else
                {
                    var bias = itheta > 8192 ? 32767 / qn : -32767 / qn;
                    var down = Math.Min(qn - 1, Math.Max(0, ((itheta * qn) + bias) >> 14));
                    itheta = ctx.ThetaRound < 0 ? down : down + 1;
                }
            }

            if (stereo && n > 2)
            {
                const int p0 = 3;
                var xv = itheta;
                var x0 = qn / 2;
                var ft = (p0 * (x0 + 1)) + x0;
                if (encode)
                {
                    ec.Encode(
                        (uint)(xv <= x0 ? p0 * xv : (xv - 1 - x0) + ((x0 + 1) * p0)),
                        (uint)(xv <= x0 ? p0 * (xv + 1) : (xv - x0) + ((x0 + 1) * p0)),
                        (uint)ft);
                }
                else
                {
                    var fs = (int)ec.Decode((uint)ft);
                    xv = fs < (x0 + 1) * p0 ? fs / p0 : x0 + 1 + (fs - ((x0 + 1) * p0));
                    ec.Update(
                        (uint)(xv <= x0 ? p0 * xv : (xv - 1 - x0) + ((x0 + 1) * p0)),
                        (uint)(xv <= x0 ? p0 * (xv + 1) : (xv - x0) + ((x0 + 1) * p0)),
                        (uint)ft);
                    itheta = xv;
                }
            }
            else if (b0 > 1 || stereo)
            {
                if (encode)
                {
                    ec.EncodeUInt((uint)itheta, (uint)(qn + 1));
                }
                else
                {
                    itheta = (int)ec.DecodeUInt((uint)(qn + 1));
                }
            }
            else
            {
                int fs, fl;
                var ft = ((qn >> 1) + 1) * ((qn >> 1) + 1);
                if (encode)
                {
                    fs = itheta <= (qn >> 1) ? itheta + 1 : qn + 1 - itheta;
                    fl = itheta <= (qn >> 1) ? itheta * (itheta + 1) >> 1 : ft - ((qn + 1 - itheta) * (qn + 2 - itheta) >> 1);
                    ec.Encode((uint)fl, (uint)(fl + fs), (uint)ft);
                }
                else
                {
                    var fm = (int)ec.Decode((uint)ft);
                    if (fm < ((qn >> 1) * ((qn >> 1) + 1) >> 1))
                    {
                        itheta = (int)(MathOps.Isqrt32((8 * (uint)fm) + 1) - 1) >> 1;
                        fs = itheta + 1;
                        fl = itheta * (itheta + 1) >> 1;
                    }
                    else
                    {
                        itheta = ((2 * (qn + 1)) - (int)MathOps.Isqrt32((8 * (uint)(ft - fm - 1)) + 1)) >> 1;
                        fs = qn + 1 - itheta;
                        fl = ft - ((qn + 1 - itheta) * (qn + 2 - itheta) >> 1);
                    }

                    ec.Update((uint)fl, (uint)(fl + fs), (uint)ft);
                }
            }

            itheta = (int)((uint)(itheta * 16384) / (uint)qn);
            if (encode && stereo)
            {
                if (itheta == 0)
                {
                    IntensityStereo(m, x, y, bandE, i, n);
                }
                else
                {
                    StereoSplit(x, y, n);
                }
            }
        }
        else if (stereo)
        {
            if (encode)
            {
                inv = itheta > 8192 && !ctx.DisableInv;
                if (inv)
                {
                    for (var j = 0; j < n; j++)
                    {
                        y[j] = -y[j];
                    }
                }

                IntensityStereo(m, x, y, bandE, i, n);
            }

            if (b > 2 << BitRes && ctx.RemainingBits > 2 << BitRes)
            {
                if (encode)
                {
                    ec.EncodeBitLogp(inv, 2);
                }
                else
                {
                    inv = ec.DecodeBitLogp(2);
                }
            }
            else
            {
                inv = false;
            }

            if (ctx.DisableInv)
            {
                inv = false;
            }

            itheta = 0;
        }

        var qalloc = (int)ec.TellFrac() - tell;
        b -= qalloc;
        if (itheta == 0)
        {
            imid = 32767;
            iside = 0;
            fill &= (1 << bb) - 1;
            delta = -16384;
        }
        else if (itheta == 16384)
        {
            imid = 0;
            iside = 32767;
            fill &= ((1 << bb) - 1) << bb;
            delta = 16384;
        }
        else
        {
            imid = BitexactCos((short)itheta);
            iside = BitexactCos((short)(16384 - itheta));
            delta = FracMul16((n - 1) << 7, BitexactLog2tan(iside, imid));
        }

        sctx = new SplitCtx { Inv = inv, Imid = imid, Iside = iside, Delta = delta, Itheta = itheta, Qalloc = qalloc };
    }

    private static uint QuantBandN1(ref BandCtx ctx, float* x, float* y, float* lowbandOut)
    {
        var stereo = y != null;
        var xp = x;
        var c = 0;
        do
        {
            var sign = 0;
            if (ctx.RemainingBits >= 1 << BitRes)
            {
                if (ctx.Encode)
                {
                    sign = xp[0] < 0 ? 1 : 0;
                    ctx.Ec.EncodeBits((uint)sign, 1);
                }
                else
                {
                    sign = (int)ctx.Ec.DecodeBits(1);
                }

                ctx.RemainingBits -= 1 << BitRes;
            }

            if (ctx.Resynth)
            {
                xp[0] = sign != 0 ? -1f : 1f;
            }

            xp = y;
        }
        while (++c < 1 + (stereo ? 1 : 0));

        if (lowbandOut != null)
        {
            lowbandOut[0] = x[0];
        }

        return 1;
    }

    private static uint QuantPartition(ref BandCtx ctx, float* x, int n, int b, int bb, float* lowband, int lm, float gain, int fill)
    {
        var b0 = bb;
        uint cm = 0;
        var m = ctx.M;
        var i = ctx.I;
        var cache = m.CacheIndex[((lm + 1) * m.NbEBands) + i];
        if (lm != -1 && b > m.CacheBits[cache + m.CacheBits[cache]] + 12 && n > 2)
        {
            float* nextLowband2 = null;
            n >>= 1;
            var y = x + n;
            lm -= 1;
            if (bb == 1)
            {
                fill = (fill & 1) | (fill << 1);
            }

            bb = (bb + 1) >> 1;
            ComputeTheta(ref ctx, out var sctx, x, y, n, ref b, bb, b0, lm, false, ref fill);
            var delta = sctx.Delta;
            var itheta = sctx.Itheta;
            var mid = (1f / 32768) * sctx.Imid;
            var side = (1f / 32768) * sctx.Iside;
            if (b0 > 1 && (itheta & 0x3fff) != 0)
            {
                if (itheta > 8192)
                {
                    delta -= delta >> (4 - lm);
                }
                else
                {
                    delta = Math.Min(0, delta + (n << BitRes >> (5 - lm)));
                }
            }

            var mbits = Math.Max(0, Math.Min(b, (b - delta) / 2));
            var sbits = b - mbits;
            ctx.RemainingBits -= sctx.Qalloc;
            if (lowband != null)
            {
                nextLowband2 = lowband + n;
            }

            var rebalance = ctx.RemainingBits;
            if (mbits >= sbits)
            {
                cm = QuantPartition(ref ctx, x, n, mbits, bb, lowband, lm, gain * mid, fill);
                rebalance = mbits - (rebalance - ctx.RemainingBits);
                if (rebalance > 3 << BitRes && itheta != 0)
                {
                    sbits += rebalance - (3 << BitRes);
                }

                cm |= QuantPartition(ref ctx, y, n, sbits, bb, nextLowband2, lm, gain * side, fill >> bb) << (b0 >> 1);
            }
            else
            {
                cm = QuantPartition(ref ctx, y, n, sbits, bb, nextLowband2, lm, gain * side, fill >> bb) << (b0 >> 1);
                rebalance = sbits - (rebalance - ctx.RemainingBits);
                if (rebalance > 3 << BitRes && itheta != 16384)
                {
                    mbits += rebalance - (3 << BitRes);
                }

                cm |= QuantPartition(ref ctx, x, n, mbits, bb, lowband, lm, gain * mid, fill);
            }
        }
        else
        {
            var q = CeltRate.Bits2Pulses(m, i, lm, b);
            var currBits = CeltRate.Pulses2Bits(m, i, lm, q);
            ctx.RemainingBits -= currBits;
            while (ctx.RemainingBits < 0 && q > 0)
            {
                ctx.RemainingBits += currBits;
                q--;
                currBits = CeltRate.Pulses2Bits(m, i, lm, q);
                ctx.RemainingBits -= currBits;
            }

            if (q != 0)
            {
                var k = CeltRate.GetPulses(q);
                var band = new Span<float>(x, n);
                cm = ctx.Encode
                    ? Vq.AlgQuant(band, n, k, ctx.Spread, bb, ctx.Ec, gain, ctx.Resynth)
                    : Vq.AlgUnquant(band, n, k, ctx.Spread, bb, ctx.Ec, gain);
            }
            else if (ctx.Resynth)
            {
                var cmMask = (uint)((1UL << bb) - 1);
                fill &= (int)cmMask;
                if (fill == 0)
                {
                    new Span<float>(x, n).Clear();
                }
                else
                {
                    if (lowband == null)
                    {
                        for (var j = 0; j < n; j++)
                        {
                            ctx.Seed = LcgRand(ctx.Seed);
                            x[j] = (int)ctx.Seed >> 20;
                        }

                        cm = cmMask;
                    }
                    else
                    {
                        for (var j = 0; j < n; j++)
                        {
                            ctx.Seed = LcgRand(ctx.Seed);
                            var tmp = 1.0f / 256;
                            tmp = (ctx.Seed & 0x8000) != 0 ? tmp : -tmp;
                            x[j] = lowband[j] + tmp;
                        }

                        cm = (uint)fill;
                    }

                    Vq.RenormaliseVector(new Span<float>(x, n), n, gain);
                }
            }
        }

        return cm;
    }

    private static uint QuantBand(ref BandCtx ctx, float* x, int n, int b, int bb, float* lowband, int lm, float* lowbandOut, float gain,
        float* lowbandScratch, int fill)
    {
        var n0 = n;
        var nB = n;
        var b0 = bb;
        var timeDivide = 0;
        var recombine = 0;
        var longBlocks = b0 == 1;
        uint cm;
        var encode = ctx.Encode;
        var tfChange = ctx.TfChange;
        nB = (int)((uint)nB / (uint)bb);
        if (n == 1)
        {
            return QuantBandN1(ref ctx, x, null, lowbandOut);
        }

        if (tfChange > 0)
        {
            recombine = tfChange;
        }

        if (lowbandScratch != null && lowband != null && (recombine != 0 || ((nB & 1) == 0 && tfChange < 0) || b0 > 1))
        {
            Buffer.MemoryCopy(lowband, lowbandScratch, n * sizeof(float), n * sizeof(float));
            lowband = lowbandScratch;
        }

        for (var k = 0; k < recombine; k++)
        {
            if (encode)
            {
                Haar1(x, n >> k, 1 << k);
            }

            if (lowband != null)
            {
                Haar1(lowband, n >> k, 1 << k);
            }

            fill = BitInterleaveTable[fill & 0xF] | (BitInterleaveTable[fill >> 4] << 2);
        }

        bb >>= recombine;
        nB <<= recombine;
        while ((nB & 1) == 0 && tfChange < 0)
        {
            if (encode)
            {
                Haar1(x, nB, bb);
            }

            if (lowband != null)
            {
                Haar1(lowband, nB, bb);
            }

            fill |= fill << bb;
            bb <<= 1;
            nB >>= 1;
            timeDivide++;
            tfChange++;
        }

        b0 = bb;
        var nB0 = nB;
        if (b0 > 1)
        {
            if (encode)
            {
                DeinterleaveHadamard(x, nB >> recombine, b0 << recombine, longBlocks);
            }

            if (lowband != null)
            {
                DeinterleaveHadamard(lowband, nB >> recombine, b0 << recombine, longBlocks);
            }
        }

        cm = QuantPartition(ref ctx, x, n, b, bb, lowband, lm, gain, fill);
        if (ctx.Resynth)
        {
            if (b0 > 1)
            {
                InterleaveHadamard(x, nB >> recombine, b0 << recombine, longBlocks);
            }

            nB = nB0;
            bb = b0;
            for (var k = 0; k < timeDivide; k++)
            {
                bb >>= 1;
                nB <<= 1;
                cm |= cm >> bb;
                Haar1(x, nB, bb);
            }

            for (var k = 0; k < recombine; k++)
            {
                cm = BitDeinterleaveTable[cm];
                Haar1(x, n0 >> k, 1 << k);
            }

            bb <<= recombine;
            if (lowbandOut != null)
            {
                var nn = MathOps.Sqrt(n0);
                for (var j = 0; j < n0; j++)
                {
                    lowbandOut[j] = nn * x[j];
                }
            }

            cm &= (uint)((1 << bb) - 1);
        }

        return cm;
    }

    private static uint QuantBandStereo(ref BandCtx ctx, float* x, float* y, int n, int b, int bb, float* lowband, int lm, float* lowbandOut,
        float* lowbandScratch, int fill)
    {
        uint cm;
        int mbits, sbits;
        var encode = ctx.Encode;
        var ec = ctx.Ec;
        if (n == 1)
        {
            return QuantBandN1(ref ctx, x, y, lowbandOut);
        }

        var origFill = fill;
        if (encode)
        {
            if (ctx.BandE[ctx.I] < MinStereoEnergy || ctx.BandE[ctx.M.NbEBands + ctx.I] < MinStereoEnergy)
            {
                if (ctx.BandE[ctx.I] > ctx.BandE[ctx.M.NbEBands + ctx.I])
                {
                    Buffer.MemoryCopy(x, y, n * sizeof(float), n * sizeof(float));
                }
                else
                {
                    Buffer.MemoryCopy(y, x, n * sizeof(float), n * sizeof(float));
                }
            }
        }

        ComputeTheta(ref ctx, out var sctx, x, y, n, ref b, bb, bb, lm, true, ref fill);
        var inv = sctx.Inv;
        var delta = sctx.Delta;
        var itheta = sctx.Itheta;
        var qalloc = sctx.Qalloc;
        var mid = (1f / 32768) * sctx.Imid;
        var side = (1f / 32768) * sctx.Iside;
        if (n == 2)
        {
            var sign = 0;
            mbits = b;
            sbits = 0;
            if (itheta != 0 && itheta != 16384)
            {
                sbits = 1 << BitRes;
            }

            mbits -= sbits;
            var c = itheta > 8192;
            ctx.RemainingBits -= qalloc + sbits;
            var x2 = c ? y : x;
            var y2 = c ? x : y;
            if (sbits != 0)
            {
                if (encode)
                {
                    sign = (x2[0] * y2[1]) - (x2[1] * y2[0]) < 0 ? 1 : 0;
                    ec.EncodeBits((uint)sign, 1);
                }
                else
                {
                    sign = (int)ec.DecodeBits(1);
                }
            }

            sign = 1 - (2 * sign);
            cm = QuantBand(ref ctx, x2, n, mbits, bb, lowband, lm, lowbandOut, 1f, lowbandScratch, origFill);
            y2[0] = -sign * x2[1];
            y2[1] = sign * x2[0];
            if (ctx.Resynth)
            {
                x[0] = mid * x[0];
                x[1] = mid * x[1];
                y[0] = side * y[0];
                y[1] = side * y[1];
                var tmp = x[0];
                x[0] = tmp - y[0];
                y[0] = tmp + y[0];
                tmp = x[1];
                x[1] = tmp - y[1];
                y[1] = tmp + y[1];
            }
        }
        else
        {
            mbits = Math.Max(0, Math.Min(b, (b - delta) / 2));
            sbits = b - mbits;
            ctx.RemainingBits -= qalloc;
            var rebalance = ctx.RemainingBits;
            if (mbits >= sbits)
            {
                cm = QuantBand(ref ctx, x, n, mbits, bb, lowband, lm, lowbandOut, 1f, lowbandScratch, fill);
                rebalance = mbits - (rebalance - ctx.RemainingBits);
                if (rebalance > 3 << BitRes && itheta != 0)
                {
                    sbits += rebalance - (3 << BitRes);
                }

                cm |= QuantBand(ref ctx, y, n, sbits, bb, null, lm, null, side, null, fill >> bb);
            }
            else
            {
                cm = QuantBand(ref ctx, y, n, sbits, bb, null, lm, null, side, null, fill >> bb);
                rebalance = sbits - (rebalance - ctx.RemainingBits);
                if (rebalance > 3 << BitRes && itheta != 16384)
                {
                    mbits += rebalance - (3 << BitRes);
                }

                cm |= QuantBand(ref ctx, x, n, mbits, bb, lowband, lm, lowbandOut, 1f, lowbandScratch, fill);
            }
        }

        if (ctx.Resynth)
        {
            if (n != 2)
            {
                StereoMerge(x, y, mid, n);
            }

            if (inv)
            {
                for (var j = 0; j < n; j++)
                {
                    y[j] = -y[j];
                }
            }
        }

        return cm;
    }

    private static void SpecialHybridFolding(CeltMode m, float* norm, float* norm2, int start, int mm, bool dualStereo)
    {
        var eBands = m.EBands;
        var n1 = mm * (eBands[start + 1] - eBands[start]);
        var n2 = mm * (eBands[start + 2] - eBands[start + 1]);
        if (n2 > n1)
        {
            Buffer.MemoryCopy(norm + (2 * n1) - n2, norm + n1, (n2 - n1) * sizeof(float), (n2 - n1) * sizeof(float));
            if (dualStereo)
            {
                Buffer.MemoryCopy(norm2 + (2 * n1) - n2, norm2 + n1, (n2 - n1) * sizeof(float), (n2 - n1) * sizeof(float));
            }
        }
    }

    /// <summary>quant_all_bands: codes (or decodes) the normalised shape of every band. y_ is null for mono.</summary>
    public static void QuantAllBands(bool encode, CeltMode m, int start, int end, float* x_, float* y_, byte* collapseMasks, float* bandE, int* pulses,
        bool shortBlocks, int spread, bool dualStereo, int intensity, int* tfRes, int totalBits, int balance, RangeCoder ec, int lm, int codedBands,
        ref uint seed, int complexity, bool disableInv)
    {
        var eBands = m.EBands;
        var updateLowband = true;
        var c = y_ != null ? 2 : 1;
        var thetaRdo = encode && y_ != null && !dualStereo && complexity >= 8;
        var resynth = !encode || thetaRdo;
        var mm = 1 << lm;
        var bb = shortBlocks ? mm : 1;
        var normOffset = mm * eBands[start];
        var normLength = c * ((mm * eBands[m.NbEBands - 1]) - normOffset);
        var normArray = OpusScratch.Floats(OpusScratch.BandsNorm, Math.Max(1, normLength));
        var resynthAlloc = encode && resynth ? mm * (eBands[m.NbEBands] - eBands[m.NbEBands - 1]) : 1;
        var scratchArray = OpusScratch.Floats(OpusScratch.BandsScratch, resynthAlloc);
        var xSave = OpusScratch.Floats(OpusScratch.BandsXSave, resynthAlloc);
        var ySave = OpusScratch.Floats(OpusScratch.BandsYSave, resynthAlloc);
        var xSave2 = OpusScratch.Floats(OpusScratch.BandsXSave2, resynthAlloc);
        var ySave2 = OpusScratch.Floats(OpusScratch.BandsYSave2, resynthAlloc);
        var normSave2 = OpusScratch.Floats(OpusScratch.BandsNormSave2, resynthAlloc);
        var bytesSave = thetaRdo ? OpusScratch.ThetaRdoBytes() : [];
        var ecSave = thetaRdo ? OpusScratch.EcSave() : null;
        var ecSave2 = thetaRdo ? OpusScratch.EcSave2() : null;
        fixed (float* normBase = normArray)
        fixed (float* scratchBase = scratchArray)
        fixed (float* xSaveP = xSave)
        fixed (float* ySaveP = ySave)
        fixed (float* xSave2P = xSave2)
        fixed (float* ySave2P = ySave2)
        fixed (float* normSave2P = normSave2)
        {
            var norm = normBase;
            var norm2 = norm + (mm * eBands[m.NbEBands - 1]) - normOffset;
            var lowbandScratch = encode && resynth ? scratchBase : x_ + (mm * eBands[m.EffEBands - 1]);
            var lowbandOffset = 0;
            var ctx = new BandCtx
            {
                BandE = bandE,
                Ec = ec,
                Encode = encode,
                Intensity = intensity,
                M = m,
                Seed = seed,
                Spread = spread,
                DisableInv = disableInv,
                Resynth = resynth,
                ThetaRound = 0,
                AvoidSplitNoise = bb > 1,
            };
            for (var i = start; i < end; i++)
            {
                var effectiveLowband = -1;
                uint xCm, yCm;
                ctx.I = i;
                var last = i == end - 1;
                var x = x_ + (mm * eBands[i]);
                var y = y_ != null ? y_ + (mm * eBands[i]) : null;
                var n = (mm * eBands[i + 1]) - (mm * eBands[i]);
                var tell = (int)ec.TellFrac();
                if (i != start)
                {
                    balance -= tell;
                }

                var remainingBits = totalBits - tell - 1;
                ctx.RemainingBits = remainingBits;
                int b;
                if (i <= codedBands - 1)
                {
                    var currBalance = balance / Math.Min(3, codedBands - i);
                    b = Math.Max(0, Math.Min(16383, Math.Min(remainingBits + 1, pulses[i] + currBalance)));
                }
                else
                {
                    b = 0;
                }

                if (resynth && ((mm * eBands[i]) - n >= mm * eBands[start] || i == start + 1) && (updateLowband || lowbandOffset == 0))
                {
                    lowbandOffset = i;
                }

                if (i == start + 1)
                {
                    SpecialHybridFolding(m, norm, norm2, start, mm, dualStereo);
                }

                var tfChange = tfRes[i];
                ctx.TfChange = tfChange;
                if (i >= m.EffEBands)
                {
                    x = norm;
                    if (y_ != null)
                    {
                        y = norm;
                    }

                    lowbandScratch = null;
                }

                if (last && !thetaRdo)
                {
                    lowbandScratch = null;
                }

                if (lowbandOffset != 0 && (spread != Vq.SpreadAggressive || bb > 1 || tfChange < 0))
                {
                    effectiveLowband = Math.Max(0, (mm * eBands[lowbandOffset]) - normOffset - n);
                    var foldStart = lowbandOffset;
                    while (mm * eBands[--foldStart] > effectiveLowband + normOffset)
                    {
                    }

                    var foldEnd = lowbandOffset - 1;
                    while (++foldEnd < i && mm * eBands[foldEnd] < effectiveLowband + normOffset + n)
                    {
                    }

                    xCm = yCm = 0;
                    var foldI = foldStart;
                    do
                    {
                        xCm |= collapseMasks[(foldI * c) + 0];
                        yCm |= collapseMasks[(foldI * c) + c - 1];
                    }
                    while (++foldI < foldEnd);
                }
                else
                {
                    xCm = yCm = (uint)((1 << bb) - 1);
                }

                if (dualStereo && i == intensity)
                {
                    dualStereo = false;
                    if (resynth)
                    {
                        for (var j = 0; j < (mm * eBands[i]) - normOffset; j++)
                        {
                            norm[j] = .5f * (norm[j] + norm2[j]);
                        }
                    }
                }

                var lowbandPtr = effectiveLowband != -1 ? norm + effectiveLowband : null;
                var lowbandOut = last ? null : norm + (mm * eBands[i]) - normOffset;
                if (dualStereo)
                {
                    xCm = QuantBand(ref ctx, x, n, b / 2, bb, lowbandPtr, lm, lowbandOut, 1f, lowbandScratch, (int)xCm);
                    yCm = QuantBand(ref ctx, y, n, b / 2, bb, effectiveLowband != -1 ? norm2 + effectiveLowband : null, lm,
                        last ? null : norm2 + (mm * eBands[i]) - normOffset, 1f, lowbandScratch, (int)yCm);
                }
                else
                {
                    if (y != null)
                    {
                        if (thetaRdo && i < intensity)
                        {
                            Span<float> w = stackalloc float[2];
                            ComputeChannelWeights(bandE[i], bandE[i + m.NbEBands], w);
                            var cm = xCm | yCm;
                            ecSave!.CopyFrom(ec);
                            var ctxSave = ctx;
                            Buffer.MemoryCopy(x, xSaveP, n * sizeof(float), n * sizeof(float));
                            Buffer.MemoryCopy(y, ySaveP, n * sizeof(float), n * sizeof(float));
                            ctx.ThetaRound = -1;
                            xCm = QuantBandStereo(ref ctx, x, y, n, b, bb, lowbandPtr, lm, lowbandOut, lowbandScratch, (int)cm);
                            var dist0 = (w[0] * Dot(xSaveP, x, n)) + (w[1] * Dot(ySaveP, y, n));
                            var cm2 = xCm;
                            ecSave2!.CopyFrom(ec);
                            var ctxSave2 = ctx;
                            Buffer.MemoryCopy(x, xSave2P, n * sizeof(float), n * sizeof(float));
                            Buffer.MemoryCopy(y, ySave2P, n * sizeof(float), n * sizeof(float));
                            if (!last)
                            {
                                Buffer.MemoryCopy(lowbandOut, normSave2P, n * sizeof(float), n * sizeof(float));
                            }

                            var nstartBytes = (int)ecSave.Offset;
                            var nendBytes = (int)ecSave.Storage;
                            var saveBytes = nendBytes - nstartBytes;
                            Array.Copy(ecSave.Buffer, ecSave.BufferOffset + nstartBytes, bytesSave, 0, saveBytes);
                            ec.CopyFrom(ecSave);
                            ctx = ctxSave;
                            Buffer.MemoryCopy(xSaveP, x, n * sizeof(float), n * sizeof(float));
                            Buffer.MemoryCopy(ySaveP, y, n * sizeof(float), n * sizeof(float));
                            if (i == start + 1)
                            {
                                SpecialHybridFolding(m, norm, norm2, start, mm, dualStereo);
                            }

                            ctx.ThetaRound = 1;
                            xCm = QuantBandStereo(ref ctx, x, y, n, b, bb, lowbandPtr, lm, lowbandOut, lowbandScratch, (int)cm);
                            var dist1 = (w[0] * Dot(xSaveP, x, n)) + (w[1] * Dot(ySaveP, y, n));
                            if (dist0 >= dist1)
                            {
                                xCm = cm2;
                                ec.CopyFrom(ecSave2);
                                ctx = ctxSave2;
                                Buffer.MemoryCopy(xSave2P, x, n * sizeof(float), n * sizeof(float));
                                Buffer.MemoryCopy(ySave2P, y, n * sizeof(float), n * sizeof(float));
                                if (!last)
                                {
                                    Buffer.MemoryCopy(normSave2P, lowbandOut, n * sizeof(float), n * sizeof(float));
                                }

                                Array.Copy(bytesSave, 0, ecSave.Buffer, ecSave.BufferOffset + nstartBytes, saveBytes);
                            }
                        }
                        else
                        {
                            ctx.ThetaRound = 0;
                            xCm = QuantBandStereo(ref ctx, x, y, n, b, bb, lowbandPtr, lm, lowbandOut, lowbandScratch, (int)(xCm | yCm));
                        }
                    }
                    else
                    {
                        xCm = QuantBand(ref ctx, x, n, b, bb, lowbandPtr, lm, lowbandOut, 1f, lowbandScratch, (int)(xCm | yCm));
                    }

                    yCm = xCm;
                }

                collapseMasks[(i * c) + 0] = (byte)xCm;
                collapseMasks[(i * c) + c - 1] = (byte)yCm;
                balance += pulses[i] + tell;
                updateLowband = b > (n << BitRes);
                ctx.AvoidSplitNoise = false;
            }

            seed = ctx.Seed;
        }
    }

    private static float Dot(float* a, float* b, int n)
    {
        float sum = 0;
        for (var i = 0; i < n; i++)
        {
            sum += a[i] * b[i];
        }

        return sum;
    }
}
