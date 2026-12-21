// Port of libopus 1.6.1 SILK shared fixed-point routines (see docs/opus-upstream.md):
// silk/NLSF_decode.c, NLSF_unpack.c, NLSF_stabilize.c, NLSF2A.c, LPC_fit.c, LPC_inv_pred_gain.c, bwexpander.c,
// bwexpander_32.c, sort.c, LPC_analysis_filter.c, sum_sqr_shift.c, gain_quant.c (dequant), decode_pitch.c,
// stereo_decode_pred.c and stereo_MS_to_LR.c.
// Copyright (c) 2006-2011 Skype Limited.
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE-Opus.txt)

using static LibFopSLop.Opus.SilkMath;

namespace LibFopSLop.Opus;

internal static class SilkDsp
{
    public const int MaxLpcOrder = 16;
    public const int LtpOrder = 5;
    public const int MaxNbSubfr = 4;
    public const int NlsfQuantMaxAmplitude = 4;
    public const int NLevelsQGain = 64;
    public const int MaxDeltaGainQuant = 36;
    public const int MinDeltaGainQuant = -4;
    public const int StereoInterpLenMs = 8;
    public const int MaxLpcStabilizeIterations = 16;

    private const int NlsfQuantLevelAdjQ10 = 102; // SILK_FIX_CONST(0.1, 10)
    private const int GainOffset = (2 * 128 / 6) + (16 * 128);
    private const int GainInvScaleQ16 = 65536 * ((88 - 2) * 128 / 6) / (NLevelsQGain - 1);
    private const int InvPredQa = 24;
    private const int InvPredALimit = 16773022; // SILK_FIX_CONST(0.99975, 24)
    private const int InvPredMinGainQ30 = 107374; // SILK_FIX_CONST(1.0f / MAX_PREDICTION_POWER_GAIN, 30)

    private static readonly byte[] Ordering16 = [0, 15, 8, 7, 4, 11, 12, 3, 2, 13, 10, 5, 6, 9, 14, 1];
    private static readonly byte[] Ordering10 = [0, 9, 6, 3, 4, 5, 8, 1, 2, 7];

    /// <summary>silk_NLSF_unpack.</summary>
    public static void NlsfUnpack(Span<short> ecIx, Span<byte> predQ8, SilkNlsfCodebook cb, int cb1Index)
    {
        var selIndex = cb1Index * cb.Order / 2;
        for (var i = 0; i < cb.Order; i += 2)
        {
            var entry = cb.EcSel[selIndex++];
            ecIx[i] = (short)(((entry >> 1) & 7) * ((2 * NlsfQuantMaxAmplitude) + 1));
            predQ8[i] = cb.PredQ8[i + ((entry & 1) * (cb.Order - 1))];
            ecIx[i + 1] = (short)(((entry >> 5) & 7) * ((2 * NlsfQuantMaxAmplitude) + 1));
            predQ8[i + 1] = cb.PredQ8[i + (((entry >> 4) & 1) * (cb.Order - 1)) + 1];
        }
    }

    /// <summary>silk_NLSF_decode.</summary>
    public static void NlsfDecode(Span<short> nlsfQ15, ReadOnlySpan<sbyte> nlsfIndices, SilkNlsfCodebook cb)
    {
        Span<byte> predQ8 = stackalloc byte[MaxLpcOrder];
        Span<short> ecIx = stackalloc short[MaxLpcOrder];
        Span<short> resQ10 = stackalloc short[MaxLpcOrder];
        NlsfUnpack(ecIx, predQ8, cb, nlsfIndices[0]);

        // silk_NLSF_residual_dequant
        var outQ10 = 0;
        for (var i = cb.Order - 1; i >= 0; i--)
        {
            var predQ10 = SMULBB(outQ10, predQ8[i]) >> 8;
            outQ10 = nlsfIndices[i + 1] << 10;
            if (outQ10 > 0)
            {
                outQ10 -= NlsfQuantLevelAdjQ10;
            }
            else if (outQ10 < 0)
            {
                outQ10 += NlsfQuantLevelAdjQ10;
            }

            outQ10 = SMLAWB(predQ10, outQ10, cb.QuantStepSizeQ16);
            resQ10[i] = (short)outQ10;
        }

        var cbBase = nlsfIndices[0] * cb.Order;
        for (var i = 0; i < cb.Order; i++)
        {
            var tmp = ((resQ10[i] << 14) / cb.Cb1WghtQ9[cbBase + i]) + (cb.Cb1NlsfQ8[cbBase + i] << 7);
            nlsfQ15[i] = (short)LIMIT(tmp, 0, 32767);
        }

        NlsfStabilize(nlsfQ15, cb.DeltaMinQ15, cb.Order);
    }

    /// <summary>silk_NLSF_stabilize.</summary>
    public static void NlsfStabilize(Span<short> nlsfQ15, ReadOnlySpan<short> deltaMinQ15, int l)
    {
        const int maxLoops = 20;
        int loops;
        for (loops = 0; loops < maxLoops; loops++)
        {
            var minDiffQ15 = nlsfQ15[0] - deltaMinQ15[0];
            var index = 0;
            int diffQ15;
            for (var i = 1; i <= l - 1; i++)
            {
                diffQ15 = nlsfQ15[i] - (nlsfQ15[i - 1] + deltaMinQ15[i]);
                if (diffQ15 < minDiffQ15)
                {
                    minDiffQ15 = diffQ15;
                    index = i;
                }
            }

            diffQ15 = (1 << 15) - (nlsfQ15[l - 1] + deltaMinQ15[l]);
            if (diffQ15 < minDiffQ15)
            {
                minDiffQ15 = diffQ15;
                index = l;
            }

            if (minDiffQ15 >= 0)
            {
                return;
            }

            if (index == 0)
            {
                nlsfQ15[0] = deltaMinQ15[0];
            }
            else if (index == l)
            {
                nlsfQ15[l - 1] = (short)((1 << 15) - deltaMinQ15[l]);
            }
            else
            {
                var minCenterQ15 = 0;
                for (var k = 0; k < index; k++)
                {
                    minCenterQ15 += deltaMinQ15[k];
                }

                minCenterQ15 += deltaMinQ15[index] >> 1;
                var maxCenterQ15 = 1 << 15;
                for (var k = l; k > index; k--)
                {
                    maxCenterQ15 -= deltaMinQ15[k];
                }

                maxCenterQ15 -= deltaMinQ15[index] >> 1;
                var centerFreqQ15 = (short)LIMIT(RSHIFT_ROUND(nlsfQ15[index - 1] + nlsfQ15[index], 1), minCenterQ15, maxCenterQ15);
                nlsfQ15[index - 1] = (short)(centerFreqQ15 - (deltaMinQ15[index] >> 1));
                nlsfQ15[index] = (short)(nlsfQ15[index - 1] + deltaMinQ15[index]);
            }
        }

        if (loops == maxLoops)
        {
            InsertionSortIncreasingAllValues(nlsfQ15, l);
            nlsfQ15[0] = (short)Math.Max(nlsfQ15[0], deltaMinQ15[0]);
            for (var i = 1; i < l; i++)
            {
                nlsfQ15[i] = (short)Math.Max(nlsfQ15[i], ADD_SAT16(nlsfQ15[i - 1], deltaMinQ15[i]));
            }

            nlsfQ15[l - 1] = (short)Math.Min(nlsfQ15[l - 1], (1 << 15) - deltaMinQ15[l]);
            for (var i = l - 2; i >= 0; i--)
            {
                nlsfQ15[i] = (short)Math.Min(nlsfQ15[i], nlsfQ15[i + 1] - deltaMinQ15[i + 1]);
            }
        }
    }

    /// <summary>silk_insertion_sort_increasing_all_values_int16.</summary>
    public static void InsertionSortIncreasingAllValues(Span<short> a, int l)
    {
        for (var i = 1; i < l; i++)
        {
            int value = a[i];
            int j;
            for (j = i - 1; j >= 0 && value < a[j]; j--)
            {
                a[j + 1] = a[j];
            }

            a[j + 1] = (short)value;
        }
    }

    private static void Nlsf2AFindPoly(Span<int> output, ReadOnlySpan<int> cLsf, int offset, int dd)
    {
        output[0] = 1 << 16;
        output[1] = -cLsf[offset];
        for (var k = 1; k < dd; k++)
        {
            var ftmp = cLsf[offset + (2 * k)];
            output[k + 1] = LSHIFT(output[k - 1], 1) - (int)RSHIFT_ROUND64(SMULL(ftmp, output[k]), 16);
            for (var n = k; n > 1; n--)
            {
                output[n] += output[n - 2] - (int)RSHIFT_ROUND64(SMULL(ftmp, output[n - 1]), 16);
            }

            output[1] -= ftmp;
        }
    }

    /// <summary>silk_NLSF2A: NLSF (Q15) to whitening filter coefficients (Q12).</summary>
    public static void Nlsf2A(Span<short> aQ12, ReadOnlySpan<short> nlsf, int d)
    {
        const int qa = 16;
        Span<int> cosLsfQa = stackalloc int[MaxLpcOrder];
        Span<int> p = stackalloc int[(MaxLpcOrder / 2) + 1];
        Span<int> q = stackalloc int[(MaxLpcOrder / 2) + 1];
        Span<int> a32Qa1 = stackalloc int[MaxLpcOrder];
        var ordering = d == 16 ? Ordering16 : Ordering10;
        var cosTab = SilkTables.LsfCosTabFixQ12;
        for (var k = 0; k < d; k++)
        {
            var fInt = nlsf[k] >> (15 - 7);
            var fFrac = nlsf[k] - (fInt << (15 - 7));
            int cosVal = cosTab[fInt];
            var delta = cosTab[fInt + 1] - cosVal;
            cosLsfQa[ordering[k]] = RSHIFT_ROUND((cosVal << 8) + (delta * fFrac), 20 - qa);
        }

        var dd = d >> 1;
        Nlsf2AFindPoly(p, cosLsfQa, 0, dd);
        Nlsf2AFindPoly(q, cosLsfQa, 1, dd);
        for (var k = 0; k < dd; k++)
        {
            var ptmp = p[k + 1] + p[k];
            var qtmp = q[k + 1] - q[k];
            a32Qa1[k] = -qtmp - ptmp;
            a32Qa1[d - k - 1] = qtmp - ptmp;
        }

        LpcFit(aQ12, a32Qa1, 12, qa + 1, d);
        for (var i = 0; LpcInversePredGain(aQ12, d) == 0 && i < MaxLpcStabilizeIterations; i++)
        {
            BwExpander32(a32Qa1, d, 65536 - LSHIFT(2, i));
            for (var k = 0; k < d; k++)
            {
                aQ12[k] = (short)RSHIFT_ROUND(a32Qa1[k], qa + 1 - 12);
            }
        }
    }

    /// <summary>silk_LPC_fit.</summary>
    public static void LpcFit(Span<short> aQout, Span<int> aQin, int qOut, int qIn, int d)
    {
        int i;
        var idx = 0;
        for (i = 0; i < 10; i++)
        {
            var maxabs = 0;
            for (var k = 0; k < d; k++)
            {
                var absval = Abs(aQin[k]);
                if (absval > maxabs)
                {
                    maxabs = absval;
                    idx = k;
                }
            }

            maxabs = RSHIFT_ROUND(maxabs, qIn - qOut);
            if (maxabs > Int16Max)
            {
                maxabs = Math.Min(maxabs, 163838);
                var chirpQ16 = 65470 - (LSHIFT(maxabs - Int16Max, 14) / ((maxabs * (idx + 1)) >> 2));
                BwExpander32(aQin, d, chirpQ16);
            }
            else
            {
                break;
            }
        }

        if (i == 10)
        {
            for (var k = 0; k < d; k++)
            {
                aQout[k] = (short)SAT16(RSHIFT_ROUND(aQin[k], qIn - qOut));
                aQin[k] = aQout[k] << (qIn - qOut);
            }
        }
        else
        {
            for (var k = 0; k < d; k++)
            {
                aQout[k] = (short)RSHIFT_ROUND(aQin[k], qIn - qOut);
            }
        }
    }

    /// <summary>silk_bwexpander.</summary>
    public static void BwExpander(Span<short> ar, int d, int chirpQ16)
    {
        var chirpMinusOneQ16 = chirpQ16 - 65536;
        for (var i = 0; i < d - 1; i++)
        {
            ar[i] = (short)RSHIFT_ROUND(chirpQ16 * ar[i], 16);
            chirpQ16 += RSHIFT_ROUND(chirpQ16 * chirpMinusOneQ16, 16);
        }

        ar[d - 1] = (short)RSHIFT_ROUND(chirpQ16 * ar[d - 1], 16);
    }

    /// <summary>silk_bwexpander_32.</summary>
    public static void BwExpander32(Span<int> ar, int d, int chirpQ16)
    {
        var chirpMinusOneQ16 = chirpQ16 - 65536;
        for (var i = 0; i < d - 1; i++)
        {
            ar[i] = SMULWW(chirpQ16, ar[i]);
            chirpQ16 += RSHIFT_ROUND(chirpQ16 * chirpMinusOneQ16, 16);
        }

        ar[d - 1] = SMULWW(chirpQ16, ar[d - 1]);
    }

    private static int Mul32FracQ(int a32, int b32, int q) => (int)RSHIFT_ROUND64(SMULL(a32, b32), q);

    /// <summary>silk_LPC_inverse_pred_gain: returns the inverse prediction gain (Q30), or 0 for an unstable filter.</summary>
    public static int LpcInversePredGain(ReadOnlySpan<short> aQ12, int order)
    {
        Span<int> aQa = stackalloc int[MaxLpcOrder];
        var dcResp = 0;
        for (var k = 0; k < order; k++)
        {
            dcResp += aQ12[k];
            aQa[k] = aQ12[k] << (InvPredQa - 12);
        }

        if (dcResp >= 4096)
        {
            return 0;
        }

        var invGainQ30 = 1 << 30;
        int rcQ31;
        int rcMult1Q30;
        int kk;
        for (kk = order - 1; kk > 0; kk--)
        {
            if (aQa[kk] > InvPredALimit || aQa[kk] < -InvPredALimit)
            {
                return 0;
            }

            rcQ31 = -LSHIFT(aQa[kk], 31 - InvPredQa);
            rcMult1Q30 = (1 << 30) - SMMUL(rcQ31, rcQ31);
            invGainQ30 = LSHIFT(SMMUL(invGainQ30, rcMult1Q30), 2);
            if (invGainQ30 < InvPredMinGainQ30)
            {
                return 0;
            }

            var mult2Q = 32 - CLZ32(Abs(rcMult1Q30));
            var rcMult2 = INVERSE32_varQ(rcMult1Q30, mult2Q + 30);
            for (var n = 0; n < (kk + 1) >> 1; n++)
            {
                var tmp1 = aQa[n];
                var tmp2 = aQa[kk - n - 1];
                var tmp64 = RSHIFT_ROUND64(SMULL(SUB_SAT32(tmp1, Mul32FracQ(tmp2, rcQ31, 31)), rcMult2), mult2Q);
                if (tmp64 > int.MaxValue || tmp64 < int.MinValue)
                {
                    return 0;
                }

                aQa[n] = (int)tmp64;
                tmp64 = RSHIFT_ROUND64(SMULL(SUB_SAT32(tmp2, Mul32FracQ(tmp1, rcQ31, 31)), rcMult2), mult2Q);
                if (tmp64 > int.MaxValue || tmp64 < int.MinValue)
                {
                    return 0;
                }

                aQa[kk - n - 1] = (int)tmp64;
            }
        }

        if (aQa[kk] > InvPredALimit || aQa[kk] < -InvPredALimit)
        {
            return 0;
        }

        rcQ31 = -LSHIFT(aQa[0], 31 - InvPredQa);
        rcMult1Q30 = (1 << 30) - SMMUL(rcQ31, rcQ31);
        invGainQ30 = LSHIFT(SMMUL(invGainQ30, rcMult1Q30), 2);
        return invGainQ30 < InvPredMinGainQ30 ? 0 : invGainQ30;
    }

    /// <summary>silk_LPC_analysis_filter: out[0..d) is zeroed, out[d..len) is the whitened signal.</summary>
    public static void LpcAnalysisFilter(Span<short> output, ReadOnlySpan<short> input, ReadOnlySpan<short> b, int len, int d)
    {
        for (var ix = d; ix < len; ix++)
        {
            var p = ix - 1;
            var out32Q12 = SMULBB(input[p], b[0]);
            for (var j = 1; j < d; j++)
            {
                out32Q12 += input[p - j] * b[j];
            }

            out32Q12 = (input[p + 1] << 12) - out32Q12;
            output[ix] = (short)SAT16(RSHIFT_ROUND(out32Q12, 12));
        }

        output[..d].Clear();
    }

    /// <summary>silk_sum_sqr_shift.</summary>
    public static void SumSqrShift(out int energy, out int shift, ReadOnlySpan<short> x, int len)
    {
        var shft = 31 - CLZ32(len);
        var nrg = len;
        int i;
        for (i = 0; i < len - 1; i += 2)
        {
            var nrgTmp = (uint)((x[i] * x[i]) + (x[i + 1] * x[i + 1]));
            nrg = (int)((uint)nrg + (nrgTmp >> shft));
        }

        if (i < len)
        {
            var nrgTmp = (uint)(x[i] * x[i]);
            nrg = (int)((uint)nrg + (nrgTmp >> shft));
        }

        shft = Math.Max(0, shft + 3 - CLZ32(nrg));
        nrg = 0;
        for (i = 0; i < len - 1; i += 2)
        {
            var nrgTmp = (uint)((x[i] * x[i]) + (x[i + 1] * x[i + 1]));
            nrg = (int)((uint)nrg + (nrgTmp >> shft));
        }

        if (i < len)
        {
            var nrgTmp = (uint)(x[i] * x[i]);
            nrg = (int)((uint)nrg + (nrgTmp >> shft));
        }

        shift = shft;
        energy = nrg;
    }

    /// <summary>silk_gains_dequant.</summary>
    public static void GainsDequant(Span<int> gainQ16, ReadOnlySpan<sbyte> ind, ref sbyte prevInd, bool conditional, int nbSubfr)
    {
        for (var k = 0; k < nbSubfr; k++)
        {
            int prev = prevInd;
            if (k == 0 && !conditional)
            {
                prev = Math.Max(ind[k], prev - 16);
            }
            else
            {
                var indTmp = ind[k] + MinDeltaGainQuant;
                var doubleStepSizeThreshold = (2 * MaxDeltaGainQuant) - NLevelsQGain + prev;
                if (indTmp > doubleStepSizeThreshold)
                {
                    prev += (indTmp << 1) - doubleStepSizeThreshold;
                }
                else
                {
                    prev += indTmp;
                }
            }

            prevInd = (sbyte)prev;
            prevInd = (sbyte)LIMIT(prevInd, 0, NLevelsQGain - 1);
            gainQ16[k] = Log2Lin(Math.Min(SMULWB(GainInvScaleQ16, prevInd) + GainOffset, 3967));
        }
    }

    /// <summary>silk_decode_pitch.</summary>
    public static void DecodePitch(int lagIndex, int contourIndex, Span<int> pitchLags, int fsKhz, int nbSubfr)
    {
        sbyte[] lagCb;
        int cbkSize;
        if (fsKhz == 8)
        {
            if (nbSubfr == MaxNbSubfr)
            {
                lagCb = SilkTables.CbLagsStage2;
                cbkSize = 11;
            }
            else
            {
                lagCb = SilkTables.CbLagsStage2_10Ms;
                cbkSize = 3;
            }
        }
        else if (nbSubfr == MaxNbSubfr)
        {
            lagCb = SilkTables.CbLagsStage3;
            cbkSize = 34;
        }
        else
        {
            lagCb = SilkTables.CbLagsStage3_10Ms;
            cbkSize = 12;
        }

        var minLag = 2 * fsKhz;
        var maxLag = 18 * fsKhz;
        var lag = minLag + lagIndex;
        for (var k = 0; k < nbSubfr; k++)
        {
            pitchLags[k] = LIMIT(lag + lagCb[(k * cbkSize) + contourIndex], minLag, maxLag);
        }
    }

    /// <summary>silk_stereo_decode_pred.</summary>
    public static void StereoDecodePred(RangeCoder dec, Span<int> predQ13)
    {
        Span<int> ix = stackalloc int[6];
        var n = dec.DecodeIcdf(SilkTables.StereoPredJointIcdf, 8);
        ix[2] = n / 5;
        ix[3 + 2] = n - (5 * ix[2]);
        for (n = 0; n < 2; n++)
        {
            ix[(n * 3) + 0] = dec.DecodeIcdf(SilkTables.Uniform3Icdf, 8);
            ix[(n * 3) + 1] = dec.DecodeIcdf(SilkTables.Uniform5Icdf, 8);
        }

        var quant = SilkTables.StereoPredQuantQ13;
        for (n = 0; n < 2; n++)
        {
            ix[(n * 3) + 0] += 3 * ix[(n * 3) + 2];
            int lowQ13 = quant[ix[n * 3]];
            var stepQ13 = SMULWB(quant[ix[n * 3] + 1] - lowQ13, 6554); // SILK_FIX_CONST(0.5 / STEREO_QUANT_SUB_STEPS, 16)
            predQ13[n] = SMLABB(lowQ13, stepQ13, (2 * ix[(n * 3) + 1]) + 1);
        }

        predQ13[0] -= predQ13[1];
    }

    /// <summary>silk_stereo_MS_to_LR. x1 and x2 each hold frameLength + 2 samples.</summary>
    public static void StereoMsToLr(short[] predPrevQ13, short[] sMid, short[] sSide, Span<short> x1, Span<short> x2, ReadOnlySpan<int> predQ13, int fsKhz, int frameLength)
    {
        x1[0] = sMid[0];
        x1[1] = sMid[1];
        x2[0] = sSide[0];
        x2[1] = sSide[1];
        sMid[0] = x1[frameLength];
        sMid[1] = x1[frameLength + 1];
        sSide[0] = x2[frameLength];
        sSide[1] = x2[frameLength + 1];

        int pred0Q13 = predPrevQ13[0];
        int pred1Q13 = predPrevQ13[1];
        var denomQ16 = (1 << 16) / (StereoInterpLenMs * fsKhz);
        var delta0Q13 = RSHIFT_ROUND(SMULBB(predQ13[0] - predPrevQ13[0], denomQ16), 16);
        var delta1Q13 = RSHIFT_ROUND(SMULBB(predQ13[1] - predPrevQ13[1], denomQ16), 16);
        int n;
        for (n = 0; n < StereoInterpLenMs * fsKhz; n++)
        {
            pred0Q13 += delta0Q13;
            pred1Q13 += delta1Q13;
            var sum = LSHIFT(x1[n] + x1[n + 2] + (x1[n + 1] << 1), 9);
            sum = SMLAWB(x2[n + 1] << 8, sum, pred0Q13);
            sum = SMLAWB(sum, x1[n + 1] << 11, pred1Q13);
            x2[n + 1] = (short)SAT16(RSHIFT_ROUND(sum, 8));
        }

        pred0Q13 = predQ13[0];
        pred1Q13 = predQ13[1];
        for (; n < frameLength; n++)
        {
            var sum = LSHIFT(x1[n] + x1[n + 2] + (x1[n + 1] << 1), 9);
            sum = SMLAWB(x2[n + 1] << 8, sum, pred0Q13);
            sum = SMLAWB(sum, x1[n + 1] << 11, pred1Q13);
            x2[n + 1] = (short)SAT16(RSHIFT_ROUND(sum, 8));
        }

        predPrevQ13[0] = (short)predQ13[0];
        predPrevQ13[1] = (short)predQ13[1];
        for (n = 0; n < frameLength; n++)
        {
            var sum = x1[n + 1] + x2[n + 1];
            var diff = x1[n + 1] - x2[n + 1];
            x1[n + 1] = (short)SAT16(sum);
            x2[n + 1] = (short)SAT16(diff);
        }
    }
}
