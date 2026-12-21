// Port of libopus 1.6.1 silk/NSQ.c, silk/NSQ_del_dec.c and silk/NSQ.h (see docs/opus-upstream.md).
// Copyright (c) 2006-2011 Skype Limited.
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE-Opus.txt)

using static LibFopSLop.Opus.SilkMath;

namespace LibFopSLop.Opus;

/// <summary>Side information indices (SideInfoIndices).</summary>
internal sealed class SilkSideInfoIndices
{
    public readonly sbyte[] GainsIndices = new sbyte[SilkEncoder.MaxNbSubfr];
    public readonly sbyte[] LtpIndex = new sbyte[SilkEncoder.MaxNbSubfr];
    public readonly sbyte[] NlsfIndices = new sbyte[SilkEncoder.MaxLpcOrder + 1];
    public short LagIndex;
    public sbyte ContourIndex;
    public sbyte SignalType;
    public sbyte QuantOffsetType;
    public sbyte NlsfInterpCoefQ2;
    public sbyte PerIndex;
    public sbyte LtpScaleIndex;
    public sbyte Seed;

    public void CopyFrom(SilkSideInfoIndices o)
    {
        o.GainsIndices.CopyTo(GainsIndices, 0);
        o.LtpIndex.CopyTo(LtpIndex, 0);
        o.NlsfIndices.CopyTo(NlsfIndices, 0);
        LagIndex = o.LagIndex;
        ContourIndex = o.ContourIndex;
        SignalType = o.SignalType;
        QuantOffsetType = o.QuantOffsetType;
        NlsfInterpCoefQ2 = o.NlsfInterpCoefQ2;
        PerIndex = o.PerIndex;
        LtpScaleIndex = o.LtpScaleIndex;
        Seed = o.Seed;
    }

    public void Clear()
    {
        Array.Clear(GainsIndices);
        Array.Clear(LtpIndex);
        Array.Clear(NlsfIndices);
        LagIndex = 0;
        ContourIndex = 0;
        SignalType = 0;
        QuantOffsetType = 0;
        NlsfInterpCoefQ2 = 0;
        PerIndex = 0;
        LtpScaleIndex = 0;
        Seed = 0;
    }
}

/// <summary>Noise shaping quantizer state (silk_nsq_state).</summary>
internal sealed class SilkNsqState
{
    public const int LpcBufLength = SilkEncoder.MaxLpcOrder;
    public const int MaxSubFrameLength = 80;

    public readonly short[] Xq = new short[2 * SilkEncoder.MaxFrameLength];
    public readonly int[] SLtpShpQ14 = new int[2 * SilkEncoder.MaxFrameLength];
    public readonly int[] SLpcQ14 = new int[MaxSubFrameLength + LpcBufLength];
    public readonly int[] SAr2Q14 = new int[SilkEncoder.MaxShapeLpcOrder];
    public int SLfArShpQ14;
    public int SDiffShpQ14;
    public int LagPrev;
    public int SLtpBufIdx;
    public int SLtpShpBufIdx;
    public int RandSeed;
    public int PrevGainQ16;
    public int RewhiteFlag;

    public void CopyFrom(SilkNsqState o)
    {
        o.Xq.CopyTo(Xq, 0);
        o.SLtpShpQ14.CopyTo(SLtpShpQ14, 0);
        o.SLpcQ14.CopyTo(SLpcQ14, 0);
        o.SAr2Q14.CopyTo(SAr2Q14, 0);
        SLfArShpQ14 = o.SLfArShpQ14;
        SDiffShpQ14 = o.SDiffShpQ14;
        LagPrev = o.LagPrev;
        SLtpBufIdx = o.SLtpBufIdx;
        SLtpShpBufIdx = o.SLtpShpBufIdx;
        RandSeed = o.RandSeed;
        PrevGainQ16 = o.PrevGainQ16;
        RewhiteFlag = o.RewhiteFlag;
    }

    public void Clear()
    {
        Array.Clear(Xq);
        Array.Clear(SLtpShpQ14);
        Array.Clear(SLpcQ14);
        Array.Clear(SAr2Q14);
        SLfArShpQ14 = 0;
        SDiffShpQ14 = 0;
        LagPrev = 0;
        SLtpBufIdx = 0;
        SLtpShpBufIdx = 0;
        RandSeed = 0;
        PrevGainQ16 = 0;
        RewhiteFlag = 0;
    }
}

/// <summary>Encoder parameters the quantizers read from silk_encoder_state.</summary>
internal readonly struct SilkNsqParams
{
    public required int LtpMemLength { get; init; }
    public required int FrameLength { get; init; }
    public required int SubfrLength { get; init; }
    public required int NbSubfr { get; init; }
    public required int PredictLpcOrder { get; init; }
    public required int ShapingLpcOrder { get; init; }
    public required int WarpingQ16 { get; init; }
    public required int NStatesDelayedDecision { get; init; }
}

/// <summary>silk_NSQ_c and silk_NSQ_del_dec_c.</summary>
internal static unsafe class SilkNsq
{
    private const int LtpOrder = SilkEncoder.LtpOrder;
    private const int HarmShapeFirTaps = 3;
    private const int QuantLevelAdjustQ10 = 80;
    private const int TypeVoiced = 2;
    private const int DecisionDelay = 40;
    private const int MaxShapeLpcOrder = SilkEncoder.MaxShapeLpcOrder;
    private const int MaxLpcOrder = SilkEncoder.MaxLpcOrder;
    private const int LpcBufLength = SilkNsqState.LpcBufLength;

    // NSQ_del_dec_struct as a flat int32 block so the partial struct copy matches the C memcpy.
    private const int DdSLpc = 0;
    private const int DdRandState = SilkNsqState.MaxSubFrameLength + LpcBufLength;
    private const int DdQ = DdRandState + DecisionDelay;
    private const int DdXq = DdQ + DecisionDelay;
    private const int DdPred = DdXq + DecisionDelay;
    private const int DdShape = DdPred + DecisionDelay;
    private const int DdSAr2 = DdShape + DecisionDelay;
    private const int DdLfAr = DdSAr2 + MaxShapeLpcOrder;
    private const int DdDiff = DdLfAr + 1;
    private const int DdSeed = DdDiff + 1;
    private const int DdSeedInit = DdSeed + 1;
    private const int DdRd = DdSeedInit + 1;
    private const int DdSize = DdRd + 1;

    // NSQ_sample_struct.
    private const int SsQ = 0;
    private const int SsRd = 1;
    private const int SsXq = 2;
    private const int SsLfAr = 3;
    private const int SsDiff = 4;
    private const int SsLtpShp = 5;
    private const int SsLpcExc = 6;
    private const int SsSize = 7;

    private static int ShortPrediction(int* buf32, short* coef16, int order)
    {
        var o = order >> 1;
        o = SMLAWB(o, buf32[0], coef16[0]);
        o = SMLAWB(o, buf32[-1], coef16[1]);
        o = SMLAWB(o, buf32[-2], coef16[2]);
        o = SMLAWB(o, buf32[-3], coef16[3]);
        o = SMLAWB(o, buf32[-4], coef16[4]);
        o = SMLAWB(o, buf32[-5], coef16[5]);
        o = SMLAWB(o, buf32[-6], coef16[6]);
        o = SMLAWB(o, buf32[-7], coef16[7]);
        o = SMLAWB(o, buf32[-8], coef16[8]);
        o = SMLAWB(o, buf32[-9], coef16[9]);
        if (order == 16)
        {
            o = SMLAWB(o, buf32[-10], coef16[10]);
            o = SMLAWB(o, buf32[-11], coef16[11]);
            o = SMLAWB(o, buf32[-12], coef16[12]);
            o = SMLAWB(o, buf32[-13], coef16[13]);
            o = SMLAWB(o, buf32[-14], coef16[14]);
            o = SMLAWB(o, buf32[-15], coef16[15]);
        }

        return o;
    }

    private static int NoiseShapeFeedbackLoop(int* data0, int* data1, short* coef, int order)
    {
        var tmp2 = data0[0];
        var tmp1 = data1[0];
        data1[0] = tmp2;
        var o = order >> 1;
        o = SMLAWB(o, tmp2, coef[0]);
        for (var j = 2; j < order; j += 2)
        {
            tmp2 = data1[j - 1];
            data1[j - 1] = tmp1;
            o = SMLAWB(o, tmp1, coef[j - 1]);
            tmp1 = data1[j];
            data1[j] = tmp2;
            o = SMLAWB(o, tmp2, coef[j]);
        }

        data1[order - 1] = tmp1;
        o = SMLAWB(o, tmp1, coef[order - 1]);
        return LSHIFT(o, 1);
    }

    private static void LpcAnalysisFilter(short* output, short* input, short* b, int len, int d) =>
        SilkDsp.LpcAnalysisFilter(new Span<short>(output, len), new ReadOnlySpan<short>(input, len), new ReadOnlySpan<short>(b, d), len, d);

    /// <summary>silk_NSQ_c.</summary>
    public static void Nsq(in SilkNsqParams p, SilkNsqState nsq, SilkSideInfoIndices indices, short* x16, sbyte* pulses, short* predCoefQ12,
        short* ltpCoefQ14, short* arQ13, int* harmShapeGainQ14, int* tiltQ14, int* lfShpQ14, int* gainsQ16, int* pitchL, int lambdaQ10, int ltpScaleQ14)
    {
        nsq.RandSeed = indices.Seed;
        var lag = nsq.LagPrev;
        int offsetQ10 = SilkTables.QuantizationOffsetsQ10[((indices.SignalType >> 1) * 2) + indices.QuantOffsetType];
        var lsfInterpolationFlag = indices.NlsfInterpCoefQ2 == 4 ? 0 : 1;
        var sLtpQ15 = stackalloc int[p.LtpMemLength + p.FrameLength];
        var sLtp = stackalloc short[p.LtpMemLength + p.FrameLength];
        var xScQ10 = stackalloc int[p.SubfrLength];
        nsq.SLtpShpBufIdx = p.LtpMemLength;
        nsq.SLtpBufIdx = p.LtpMemLength;
        fixed (short* xqBase = nsq.Xq)
        fixed (int* sLtpShpQ14 = nsq.SLtpShpQ14)
        fixed (int* sLpcQ14 = nsq.SLpcQ14)
        fixed (int* sAr2Q14 = nsq.SAr2Q14)
        {
            var pxq = xqBase + p.LtpMemLength;
            for (var k = 0; k < p.NbSubfr; k++)
            {
                var aQ12 = predCoefQ12 + (((k >> 1) | (1 - lsfInterpolationFlag)) * MaxLpcOrder);
                var bQ14 = ltpCoefQ14 + (k * LtpOrder);
                var arShpQ13 = arQ13 + (k * MaxShapeLpcOrder);
                var harmShapeFirPackedQ14 = harmShapeGainQ14[k] >> 2;
                harmShapeFirPackedQ14 |= LSHIFT(harmShapeGainQ14[k] >> 1, 16);
                nsq.RewhiteFlag = 0;
                if (indices.SignalType == TypeVoiced)
                {
                    lag = pitchL[k];
                    if ((k & (3 - LSHIFT(lsfInterpolationFlag, 1))) == 0)
                    {
                        var startIdx = p.LtpMemLength - lag - p.PredictLpcOrder - (LtpOrder / 2);
                        LpcAnalysisFilter(sLtp + startIdx, xqBase + startIdx + (k * p.SubfrLength), aQ12, p.LtpMemLength - startIdx, p.PredictLpcOrder);
                        nsq.RewhiteFlag = 1;
                        nsq.SLtpBufIdx = p.LtpMemLength;
                    }
                }

                ScaleStates(p, nsq, sLtpShpQ14, sLpcQ14, sAr2Q14, x16, xScQ10, sLtp, sLtpQ15, k, ltpScaleQ14, gainsQ16, pitchL, indices.SignalType);
                NoiseShapeQuantizer(nsq, sLtpShpQ14, sLpcQ14, sAr2Q14, indices.SignalType, xScQ10, pulses, pxq, sLtpQ15, aQ12, bQ14, arShpQ13, lag,
                    harmShapeFirPackedQ14, tiltQ14[k], lfShpQ14[k], gainsQ16[k], lambdaQ10, offsetQ10, p.SubfrLength, p.ShapingLpcOrder, p.PredictLpcOrder);
                x16 += p.SubfrLength;
                pulses += p.SubfrLength;
                pxq += p.SubfrLength;
            }

            nsq.LagPrev = pitchL[p.NbSubfr - 1];
            Buffer.MemoryCopy(xqBase + p.FrameLength, xqBase, p.LtpMemLength * sizeof(short), p.LtpMemLength * sizeof(short));
            Buffer.MemoryCopy(sLtpShpQ14 + p.FrameLength, sLtpShpQ14, p.LtpMemLength * sizeof(int), p.LtpMemLength * sizeof(int));
        }
    }

    private static void NoiseShapeQuantizer(SilkNsqState nsq, int* sLtpShpQ14, int* sLpcQ14, int* sAr2Q14, int signalType, int* xScQ10, sbyte* pulses,
        short* xq, int* sLtpQ15, short* aQ12, short* bQ14, short* arShpQ13, int lag, int harmShapeFirPackedQ14, int tiltQ14, int lfShpQ14,
        int gainQ16, int lambdaQ10, int offsetQ10, int length, int shapingLpcOrder, int predictLpcOrder)
    {
        var shpLagPtr = sLtpShpQ14 + nsq.SLtpShpBufIdx - lag + (HarmShapeFirTaps / 2);
        var predLagPtr = sLtpQ15 + nsq.SLtpBufIdx - lag + (LtpOrder / 2);
        var gainQ10 = gainQ16 >> 6;
        var psLpcQ14 = sLpcQ14 + LpcBufLength - 1;
        var sDiffShpQ14 = nsq.SDiffShpQ14;
        for (var i = 0; i < length; i++)
        {
            nsq.RandSeed = RAND(nsq.RandSeed);
            var lpcPredQ10 = ShortPrediction(psLpcQ14, aQ12, predictLpcOrder);
            int ltpPredQ13;
            if (signalType == TypeVoiced)
            {
                ltpPredQ13 = 2;
                ltpPredQ13 = SMLAWB(ltpPredQ13, predLagPtr[0], bQ14[0]);
                ltpPredQ13 = SMLAWB(ltpPredQ13, predLagPtr[-1], bQ14[1]);
                ltpPredQ13 = SMLAWB(ltpPredQ13, predLagPtr[-2], bQ14[2]);
                ltpPredQ13 = SMLAWB(ltpPredQ13, predLagPtr[-3], bQ14[3]);
                ltpPredQ13 = SMLAWB(ltpPredQ13, predLagPtr[-4], bQ14[4]);
                predLagPtr++;
            }
            else
            {
                ltpPredQ13 = 0;
            }

            var nArQ12 = NoiseShapeFeedbackLoop(&sDiffShpQ14, sAr2Q14, arShpQ13, shapingLpcOrder);
            nArQ12 = SMLAWB(nArQ12, nsq.SLfArShpQ14, tiltQ14);
            var nLfQ12 = SMULWB(sLtpShpQ14[nsq.SLtpShpBufIdx - 1], lfShpQ14);
            nLfQ12 = SMLAWT(nLfQ12, nsq.SLfArShpQ14, lfShpQ14);
            var tmp1 = LSHIFT(lpcPredQ10, 2) - nArQ12;
            tmp1 -= nLfQ12;
            if (lag > 0)
            {
                var nLtpQ13 = SMULWB(ADD_SAT32(shpLagPtr[0], shpLagPtr[-2]), harmShapeFirPackedQ14);
                nLtpQ13 = SMLAWT(nLtpQ13, shpLagPtr[-1], harmShapeFirPackedQ14);
                nLtpQ13 = LSHIFT(nLtpQ13, 1);
                shpLagPtr++;
                var tmp2 = ltpPredQ13 - nLtpQ13;
                tmp1 = tmp2 + LSHIFT(tmp1, 1);
                tmp1 = RSHIFT_ROUND(tmp1, 3);
            }
            else
            {
                tmp1 = RSHIFT_ROUND(tmp1, 2);
            }

            var rQ10 = xScQ10[i] - tmp1;
            if (nsq.RandSeed < 0)
            {
                rQ10 = -rQ10;
            }

            rQ10 = LIMIT(rQ10, -(31 << 10), 30 << 10);
            var q1Q10 = rQ10 - offsetQ10;
            var q1Q0 = q1Q10 >> 10;
            if (lambdaQ10 > 2048)
            {
                var rdoOffset = (lambdaQ10 / 2) - 512;
                if (q1Q10 > rdoOffset)
                {
                    q1Q0 = (q1Q10 - rdoOffset) >> 10;
                }
                else if (q1Q10 < -rdoOffset)
                {
                    q1Q0 = (q1Q10 + rdoOffset) >> 10;
                }
                else if (q1Q10 < 0)
                {
                    q1Q0 = -1;
                }
                else
                {
                    q1Q0 = 0;
                }
            }

            int q2Q10, rd1Q20, rd2Q20;
            if (q1Q0 > 0)
            {
                q1Q10 = LSHIFT(q1Q0, 10) - QuantLevelAdjustQ10;
                q1Q10 += offsetQ10;
                q2Q10 = q1Q10 + 1024;
                rd1Q20 = SMULBB(q1Q10, lambdaQ10);
                rd2Q20 = SMULBB(q2Q10, lambdaQ10);
            }
            else if (q1Q0 == 0)
            {
                q1Q10 = offsetQ10;
                q2Q10 = q1Q10 + 1024 - QuantLevelAdjustQ10;
                rd1Q20 = SMULBB(q1Q10, lambdaQ10);
                rd2Q20 = SMULBB(q2Q10, lambdaQ10);
            }
            else if (q1Q0 == -1)
            {
                q2Q10 = offsetQ10;
                q1Q10 = q2Q10 - (1024 - QuantLevelAdjustQ10);
                rd1Q20 = SMULBB(-q1Q10, lambdaQ10);
                rd2Q20 = SMULBB(q2Q10, lambdaQ10);
            }
            else
            {
                q1Q10 = LSHIFT(q1Q0, 10) + QuantLevelAdjustQ10;
                q1Q10 += offsetQ10;
                q2Q10 = q1Q10 + 1024;
                rd1Q20 = SMULBB(-q1Q10, lambdaQ10);
                rd2Q20 = SMULBB(-q2Q10, lambdaQ10);
            }

            var rrQ10 = rQ10 - q1Q10;
            rd1Q20 = SMLABB(rd1Q20, rrQ10, rrQ10);
            rrQ10 = rQ10 - q2Q10;
            rd2Q20 = SMLABB(rd2Q20, rrQ10, rrQ10);
            if (rd2Q20 < rd1Q20)
            {
                q1Q10 = q2Q10;
            }

            pulses[i] = (sbyte)RSHIFT_ROUND(q1Q10, 10);
            var excQ14 = LSHIFT(q1Q10, 4);
            if (nsq.RandSeed < 0)
            {
                excQ14 = -excQ14;
            }

            var lpcExcQ14 = AddLshift32(excQ14, ltpPredQ13, 1);
            var xqQ14 = lpcExcQ14 + LSHIFT(lpcPredQ10, 4);
            xq[i] = (short)SAT16(RSHIFT_ROUND(SMULWW(xqQ14, gainQ10), 8));
            psLpcQ14++;
            *psLpcQ14 = xqQ14;
            sDiffShpQ14 = xqQ14 - LSHIFT(xScQ10[i], 4);
            var sLfArShpQ14 = sDiffShpQ14 - LSHIFT(nArQ12, 2);
            nsq.SLfArShpQ14 = sLfArShpQ14;
            sLtpShpQ14[nsq.SLtpShpBufIdx] = sLfArShpQ14 - LSHIFT(nLfQ12, 2);
            sLtpQ15[nsq.SLtpBufIdx] = LSHIFT(lpcExcQ14, 1);
            nsq.SLtpShpBufIdx++;
            nsq.SLtpBufIdx++;
            nsq.RandSeed += pulses[i];
        }

        nsq.SDiffShpQ14 = sDiffShpQ14;
        Buffer.MemoryCopy(sLpcQ14 + length, sLpcQ14, LpcBufLength * sizeof(int), LpcBufLength * sizeof(int));
    }

    private static int AddLshift32(int a, int b, int s) => a + LSHIFT(b, s);

    private static void ScaleStates(in SilkNsqParams p, SilkNsqState nsq, int* sLtpShpQ14, int* sLpcQ14, int* sAr2Q14, short* x16, int* xScQ10,
        short* sLtp, int* sLtpQ15, int subfr, int ltpScaleQ14, int* gainsQ16, int* pitchL, int signalType)
    {
        var lag = pitchL[subfr];
        var invGainQ31 = INVERSE32_varQ(Math.Max(gainsQ16[subfr], 1), 47);
        var invGainQ26 = RSHIFT_ROUND(invGainQ31, 5);
        for (var i = 0; i < p.SubfrLength; i++)
        {
            xScQ10[i] = SMULWW(x16[i], invGainQ26);
        }

        if (nsq.RewhiteFlag != 0)
        {
            if (subfr == 0)
            {
                invGainQ31 = LSHIFT(SMULWB(invGainQ31, ltpScaleQ14), 2);
            }

            for (var i = nsq.SLtpBufIdx - lag - (LtpOrder / 2); i < nsq.SLtpBufIdx; i++)
            {
                sLtpQ15[i] = SMULWB(invGainQ31, sLtp[i]);
            }
        }

        if (gainsQ16[subfr] != nsq.PrevGainQ16)
        {
            var gainAdjQ16 = DIV32_varQ(nsq.PrevGainQ16, gainsQ16[subfr], 16);
            for (var i = nsq.SLtpShpBufIdx - p.LtpMemLength; i < nsq.SLtpShpBufIdx; i++)
            {
                sLtpShpQ14[i] = SMULWW(gainAdjQ16, sLtpShpQ14[i]);
            }

            if (signalType == TypeVoiced && nsq.RewhiteFlag == 0)
            {
                for (var i = nsq.SLtpBufIdx - lag - (LtpOrder / 2); i < nsq.SLtpBufIdx; i++)
                {
                    sLtpQ15[i] = SMULWW(gainAdjQ16, sLtpQ15[i]);
                }
            }

            nsq.SLfArShpQ14 = SMULWW(gainAdjQ16, nsq.SLfArShpQ14);
            nsq.SDiffShpQ14 = SMULWW(gainAdjQ16, nsq.SDiffShpQ14);
            for (var i = 0; i < LpcBufLength; i++)
            {
                sLpcQ14[i] = SMULWW(gainAdjQ16, sLpcQ14[i]);
            }

            for (var i = 0; i < MaxShapeLpcOrder; i++)
            {
                sAr2Q14[i] = SMULWW(gainAdjQ16, sAr2Q14[i]);
            }

            nsq.PrevGainQ16 = gainsQ16[subfr];
        }
    }

    /// <summary>silk_NSQ_del_dec_c.</summary>
    public static void NsqDelDec(in SilkNsqParams p, SilkNsqState nsq, SilkSideInfoIndices indices, short* x16, sbyte* pulses, short* predCoefQ12,
        short* ltpCoefQ14, short* arQ13, int* harmShapeGainQ14, int* tiltQ14, int* lfShpQ14, int* gainsQ16, int* pitchL, int lambdaQ10, int ltpScaleQ14)
    {
        var nStates = p.NStatesDelayedDecision;
        var lag = nsq.LagPrev;
        var delDec = stackalloc int[nStates * DdSize];
        new Span<int>(delDec, nStates * DdSize).Clear();
        for (var k = 0; k < nStates; k++)
        {
            var dd = delDec + (k * DdSize);
            dd[DdSeed] = (k + indices.Seed) & 3;
            dd[DdSeedInit] = dd[DdSeed];
            dd[DdRd] = 0;
            dd[DdLfAr] = nsq.SLfArShpQ14;
            dd[DdDiff] = nsq.SDiffShpQ14;
            dd[DdShape] = nsq.SLtpShpQ14[p.LtpMemLength - 1];
            for (var i = 0; i < LpcBufLength; i++)
            {
                dd[DdSLpc + i] = nsq.SLpcQ14[i];
            }

            for (var i = 0; i < MaxShapeLpcOrder; i++)
            {
                dd[DdSAr2 + i] = nsq.SAr2Q14[i];
            }
        }

        int offsetQ10 = SilkTables.QuantizationOffsetsQ10[((indices.SignalType >> 1) * 2) + indices.QuantOffsetType];
        var smplBufIdx = 0;
        var decisionDelay = Math.Min(DecisionDelay, p.SubfrLength);
        if (indices.SignalType == TypeVoiced)
        {
            for (var k = 0; k < p.NbSubfr; k++)
            {
                decisionDelay = Math.Min(decisionDelay, pitchL[k] - (LtpOrder / 2) - 1);
            }
        }
        else if (lag > 0)
        {
            decisionDelay = Math.Min(decisionDelay, lag - (LtpOrder / 2) - 1);
        }

        var lsfInterpolationFlag = indices.NlsfInterpCoefQ2 == 4 ? 0 : 1;
        var sLtpQ15 = stackalloc int[p.LtpMemLength + p.FrameLength];
        var sLtp = stackalloc short[p.LtpMemLength + p.FrameLength];
        var xScQ10 = stackalloc int[p.SubfrLength];
        var delayedGainQ10 = stackalloc int[DecisionDelay];
        var sampleState = stackalloc int[nStates * 2 * SsSize];
        nsq.SLtpShpBufIdx = p.LtpMemLength;
        nsq.SLtpBufIdx = p.LtpMemLength;
        int winnerInd, lastSmpleIdx, rdMinQ10;
        int* psDd;
        fixed (short* xqBase = nsq.Xq)
        fixed (int* sLtpShpQ14 = nsq.SLtpShpQ14)
        {
            var pxq = xqBase + p.LtpMemLength;
            var subfr = 0;
            for (var k = 0; k < p.NbSubfr; k++)
            {
                var aQ12 = predCoefQ12 + (((k >> 1) | (1 - lsfInterpolationFlag)) * MaxLpcOrder);
                var bQ14 = ltpCoefQ14 + (k * LtpOrder);
                var arShpQ13 = arQ13 + (k * MaxShapeLpcOrder);
                var harmShapeFirPackedQ14 = harmShapeGainQ14[k] >> 2;
                harmShapeFirPackedQ14 |= LSHIFT(harmShapeGainQ14[k] >> 1, 16);
                nsq.RewhiteFlag = 0;
                if (indices.SignalType == TypeVoiced)
                {
                    lag = pitchL[k];
                    if ((k & (3 - LSHIFT(lsfInterpolationFlag, 1))) == 0)
                    {
                        if (k == 2)
                        {
                            rdMinQ10 = delDec[DdRd];
                            winnerInd = 0;
                            for (var i = 1; i < nStates; i++)
                            {
                                if (delDec[(i * DdSize) + DdRd] < rdMinQ10)
                                {
                                    rdMinQ10 = delDec[(i * DdSize) + DdRd];
                                    winnerInd = i;
                                }
                            }

                            for (var i = 0; i < nStates; i++)
                            {
                                if (i != winnerInd)
                                {
                                    delDec[(i * DdSize) + DdRd] += int.MaxValue >> 4;
                                }
                            }

                            psDd = delDec + (winnerInd * DdSize);
                            lastSmpleIdx = smplBufIdx + decisionDelay;
                            for (var i = 0; i < decisionDelay; i++)
                            {
                                lastSmpleIdx = (lastSmpleIdx - 1) % DecisionDelay;
                                if (lastSmpleIdx < 0)
                                {
                                    lastSmpleIdx += DecisionDelay;
                                }

                                pulses[i - decisionDelay] = (sbyte)RSHIFT_ROUND(psDd[DdQ + lastSmpleIdx], 10);
                                pxq[i - decisionDelay] = (short)SAT16(RSHIFT_ROUND(SMULWW(psDd[DdXq + lastSmpleIdx], gainsQ16[1]), 14));
                                sLtpShpQ14[nsq.SLtpShpBufIdx - decisionDelay + i] = psDd[DdShape + lastSmpleIdx];
                            }

                            subfr = 0;
                        }

                        var startIdx = p.LtpMemLength - lag - p.PredictLpcOrder - (LtpOrder / 2);
                        LpcAnalysisFilter(sLtp + startIdx, xqBase + startIdx + (k * p.SubfrLength), aQ12, p.LtpMemLength - startIdx, p.PredictLpcOrder);
                        nsq.SLtpBufIdx = p.LtpMemLength;
                        nsq.RewhiteFlag = 1;
                    }
                }

                DelDecScaleStates(p, nsq, sLtpShpQ14, delDec, x16, xScQ10, sLtp, sLtpQ15, k, nStates, ltpScaleQ14, gainsQ16, pitchL, indices.SignalType, decisionDelay);
                NoiseShapeQuantizerDelDec(nsq, sLtpShpQ14, delDec, sampleState, indices.SignalType, xScQ10, pulses, pxq, sLtpQ15, delayedGainQ10, aQ12, bQ14,
                    arShpQ13, lag, harmShapeFirPackedQ14, tiltQ14[k], lfShpQ14[k], gainsQ16[k], lambdaQ10, offsetQ10, p.SubfrLength, subfr++,
                    p.ShapingLpcOrder, p.PredictLpcOrder, p.WarpingQ16, nStates, &smplBufIdx, decisionDelay);
                x16 += p.SubfrLength;
                pulses += p.SubfrLength;
                pxq += p.SubfrLength;
            }

            rdMinQ10 = delDec[DdRd];
            winnerInd = 0;
            for (var k = 1; k < nStates; k++)
            {
                if (delDec[(k * DdSize) + DdRd] < rdMinQ10)
                {
                    rdMinQ10 = delDec[(k * DdSize) + DdRd];
                    winnerInd = k;
                }
            }

            psDd = delDec + (winnerInd * DdSize);
            indices.Seed = (sbyte)psDd[DdSeedInit];
            lastSmpleIdx = smplBufIdx + decisionDelay;
            var gainQ10 = gainsQ16[p.NbSubfr - 1] >> 6;
            for (var i = 0; i < decisionDelay; i++)
            {
                lastSmpleIdx = (lastSmpleIdx - 1) % DecisionDelay;
                if (lastSmpleIdx < 0)
                {
                    lastSmpleIdx += DecisionDelay;
                }

                pulses[i - decisionDelay] = (sbyte)RSHIFT_ROUND(psDd[DdQ + lastSmpleIdx], 10);
                pxq[i - decisionDelay] = (short)SAT16(RSHIFT_ROUND(SMULWW(psDd[DdXq + lastSmpleIdx], gainQ10), 8));
                sLtpShpQ14[nsq.SLtpShpBufIdx - decisionDelay + i] = psDd[DdShape + lastSmpleIdx];
            }

            for (var i = 0; i < LpcBufLength; i++)
            {
                nsq.SLpcQ14[i] = psDd[DdSLpc + p.SubfrLength + i];
            }

            for (var i = 0; i < MaxShapeLpcOrder; i++)
            {
                nsq.SAr2Q14[i] = psDd[DdSAr2 + i];
            }

            nsq.SLfArShpQ14 = psDd[DdLfAr];
            nsq.SDiffShpQ14 = psDd[DdDiff];
            nsq.LagPrev = pitchL[p.NbSubfr - 1];
            Buffer.MemoryCopy(xqBase + p.FrameLength, xqBase, p.LtpMemLength * sizeof(short), p.LtpMemLength * sizeof(short));
            Buffer.MemoryCopy(sLtpShpQ14 + p.FrameLength, sLtpShpQ14, p.LtpMemLength * sizeof(int), p.LtpMemLength * sizeof(int));
        }
    }

    private static void NoiseShapeQuantizerDelDec(SilkNsqState nsq, int* sLtpShpQ14, int* delDec, int* sampleState, int signalType, int* xQ10,
        sbyte* pulses, short* xq, int* sLtpQ15, int* delayedGainQ10, short* aQ12, short* bQ14, short* arShpQ13, int lag, int harmShapeFirPackedQ14,
        int tiltQ14, int lfShpQ14, int gainQ16, int lambdaQ10, int offsetQ10, int length, int subfr, int shapingLpcOrder, int predictLpcOrder,
        int warpingQ16, int nStates, int* smplBufIdx, int decisionDelay)
    {
        var shpLagPtr = sLtpShpQ14 + nsq.SLtpShpBufIdx - lag + (HarmShapeFirTaps / 2);
        var predLagPtr = sLtpQ15 + nsq.SLtpBufIdx - lag + (LtpOrder / 2);
        var gainQ10 = gainQ16 >> 6;
        for (var i = 0; i < length; i++)
        {
            int ltpPredQ14;
            if (signalType == TypeVoiced)
            {
                ltpPredQ14 = 2;
                ltpPredQ14 = SMLAWB(ltpPredQ14, predLagPtr[0], bQ14[0]);
                ltpPredQ14 = SMLAWB(ltpPredQ14, predLagPtr[-1], bQ14[1]);
                ltpPredQ14 = SMLAWB(ltpPredQ14, predLagPtr[-2], bQ14[2]);
                ltpPredQ14 = SMLAWB(ltpPredQ14, predLagPtr[-3], bQ14[3]);
                ltpPredQ14 = SMLAWB(ltpPredQ14, predLagPtr[-4], bQ14[4]);
                ltpPredQ14 = LSHIFT(ltpPredQ14, 1);
                predLagPtr++;
            }
            else
            {
                ltpPredQ14 = 0;
            }

            int nLtpQ14;
            if (lag > 0)
            {
                nLtpQ14 = SMULWB(ADD_SAT32(shpLagPtr[0], shpLagPtr[-2]), harmShapeFirPackedQ14);
                nLtpQ14 = SMLAWT(nLtpQ14, shpLagPtr[-1], harmShapeFirPackedQ14);
                nLtpQ14 = ltpPredQ14 - LSHIFT(nLtpQ14, 2);
                shpLagPtr++;
            }
            else
            {
                nLtpQ14 = 0;
            }

            for (var k = 0; k < nStates; k++)
            {
                var dd = delDec + (k * DdSize);
                var ss = sampleState + (k * 2 * SsSize);
                dd[DdSeed] = RAND(dd[DdSeed]);
                var psLpcQ14 = dd + DdSLpc + LpcBufLength - 1 + i;
                var lpcPredQ14 = ShortPrediction(psLpcQ14, aQ12, predictLpcOrder);
                lpcPredQ14 = LSHIFT(lpcPredQ14, 4);

                var sAr2 = dd + DdSAr2;
                var tmp2 = SMLAWB(dd[DdDiff], sAr2[0], warpingQ16);
                var tmp1 = SMLAWB(sAr2[0], sAr2[1] - tmp2, warpingQ16);
                sAr2[0] = tmp2;
                var nArQ14 = shapingLpcOrder >> 1;
                nArQ14 = SMLAWB(nArQ14, tmp2, arShpQ13[0]);
                for (var j = 2; j < shapingLpcOrder; j += 2)
                {
                    tmp2 = SMLAWB(sAr2[j - 1], sAr2[j] - tmp1, warpingQ16);
                    sAr2[j - 1] = tmp1;
                    nArQ14 = SMLAWB(nArQ14, tmp1, arShpQ13[j - 1]);
                    tmp1 = SMLAWB(sAr2[j], sAr2[j + 1] - tmp2, warpingQ16);
                    sAr2[j] = tmp2;
                    nArQ14 = SMLAWB(nArQ14, tmp2, arShpQ13[j]);
                }

                sAr2[shapingLpcOrder - 1] = tmp1;
                nArQ14 = SMLAWB(nArQ14, tmp1, arShpQ13[shapingLpcOrder - 1]);
                nArQ14 = LSHIFT(nArQ14, 1);
                nArQ14 = SMLAWB(nArQ14, dd[DdLfAr], tiltQ14);
                nArQ14 = LSHIFT(nArQ14, 2);

                var nLfQ14 = SMULWB(dd[DdShape + *smplBufIdx], lfShpQ14);
                nLfQ14 = SMLAWT(nLfQ14, dd[DdLfAr], lfShpQ14);
                nLfQ14 = LSHIFT(nLfQ14, 2);

                tmp1 = ADD_SAT32(nArQ14, nLfQ14);
                tmp2 = nLtpQ14 + lpcPredQ14;
                tmp1 = SUB_SAT32(tmp2, tmp1);
                tmp1 = RSHIFT_ROUND(tmp1, 4);

                var rQ10 = xQ10[i] - tmp1;
                if (dd[DdSeed] < 0)
                {
                    rQ10 = -rQ10;
                }

                rQ10 = LIMIT(rQ10, -(31 << 10), 30 << 10);
                var q1Q10 = rQ10 - offsetQ10;
                var q1Q0 = q1Q10 >> 10;
                if (lambdaQ10 > 2048)
                {
                    var rdoOffset = (lambdaQ10 / 2) - 512;
                    if (q1Q10 > rdoOffset)
                    {
                        q1Q0 = (q1Q10 - rdoOffset) >> 10;
                    }
                    else if (q1Q10 < -rdoOffset)
                    {
                        q1Q0 = (q1Q10 + rdoOffset) >> 10;
                    }
                    else if (q1Q10 < 0)
                    {
                        q1Q0 = -1;
                    }
                    else
                    {
                        q1Q0 = 0;
                    }
                }

                int q2Q10, rd1Q10, rd2Q10;
                if (q1Q0 > 0)
                {
                    q1Q10 = LSHIFT(q1Q0, 10) - QuantLevelAdjustQ10;
                    q1Q10 += offsetQ10;
                    q2Q10 = q1Q10 + 1024;
                    rd1Q10 = SMULBB(q1Q10, lambdaQ10);
                    rd2Q10 = SMULBB(q2Q10, lambdaQ10);
                }
                else if (q1Q0 == 0)
                {
                    q1Q10 = offsetQ10;
                    q2Q10 = q1Q10 + 1024 - QuantLevelAdjustQ10;
                    rd1Q10 = SMULBB(q1Q10, lambdaQ10);
                    rd2Q10 = SMULBB(q2Q10, lambdaQ10);
                }
                else if (q1Q0 == -1)
                {
                    q2Q10 = offsetQ10;
                    q1Q10 = q2Q10 - (1024 - QuantLevelAdjustQ10);
                    rd1Q10 = SMULBB(-q1Q10, lambdaQ10);
                    rd2Q10 = SMULBB(q2Q10, lambdaQ10);
                }
                else
                {
                    q1Q10 = LSHIFT(q1Q0, 10) + QuantLevelAdjustQ10;
                    q1Q10 += offsetQ10;
                    q2Q10 = q1Q10 + 1024;
                    rd1Q10 = SMULBB(-q1Q10, lambdaQ10);
                    rd2Q10 = SMULBB(-q2Q10, lambdaQ10);
                }

                var rrQ10 = rQ10 - q1Q10;
                rd1Q10 = SMLABB(rd1Q10, rrQ10, rrQ10) >> 10;
                rrQ10 = rQ10 - q2Q10;
                rd2Q10 = SMLABB(rd2Q10, rrQ10, rrQ10) >> 10;

                var ss0 = ss;
                var ss1 = ss + SsSize;
                if (rd1Q10 < rd2Q10)
                {
                    ss0[SsRd] = dd[DdRd] + rd1Q10;
                    ss1[SsRd] = dd[DdRd] + rd2Q10;
                    ss0[SsQ] = q1Q10;
                    ss1[SsQ] = q2Q10;
                }
                else
                {
                    ss0[SsRd] = dd[DdRd] + rd2Q10;
                    ss1[SsRd] = dd[DdRd] + rd1Q10;
                    ss0[SsQ] = q2Q10;
                    ss1[SsQ] = q1Q10;
                }

                for (var s = 0; s < 2; s++)
                {
                    var st = s == 0 ? ss0 : ss1;
                    var excQ14 = LSHIFT(st[SsQ], 4);
                    if (dd[DdSeed] < 0)
                    {
                        excQ14 = -excQ14;
                    }

                    var lpcExcQ14 = excQ14 + ltpPredQ14;
                    var xqQ14 = lpcExcQ14 + lpcPredQ14;
                    st[SsDiff] = xqQ14 - LSHIFT(xQ10[i], 4);
                    var sLfArShpQ14 = st[SsDiff] - nArQ14;
                    st[SsLtpShp] = SUB_SAT32(sLfArShpQ14, nLfQ14);
                    st[SsLfAr] = sLfArShpQ14;
                    st[SsLpcExc] = lpcExcQ14;
                    st[SsXq] = xqQ14;
                }
            }

            *smplBufIdx = (*smplBufIdx - 1) % DecisionDelay;
            if (*smplBufIdx < 0)
            {
                *smplBufIdx += DecisionDelay;
            }

            var lastSmpleIdx = (*smplBufIdx + decisionDelay) % DecisionDelay;

            var rdMinQ10 = sampleState[SsRd];
            var winnerInd = 0;
            for (var k = 1; k < nStates; k++)
            {
                if (sampleState[(k * 2 * SsSize) + SsRd] < rdMinQ10)
                {
                    rdMinQ10 = sampleState[(k * 2 * SsSize) + SsRd];
                    winnerInd = k;
                }
            }

            var winnerRandState = delDec[(winnerInd * DdSize) + DdRandState + lastSmpleIdx];
            for (var k = 0; k < nStates; k++)
            {
                if (delDec[(k * DdSize) + DdRandState + lastSmpleIdx] != winnerRandState)
                {
                    sampleState[(k * 2 * SsSize) + SsRd] += int.MaxValue >> 4;
                    sampleState[(k * 2 * SsSize) + SsSize + SsRd] += int.MaxValue >> 4;
                }
            }

            var rdMaxQ10 = sampleState[SsRd];
            rdMinQ10 = sampleState[SsSize + SsRd];
            var rdMaxInd = 0;
            var rdMinInd = 0;
            for (var k = 1; k < nStates; k++)
            {
                if (sampleState[(k * 2 * SsSize) + SsRd] > rdMaxQ10)
                {
                    rdMaxQ10 = sampleState[(k * 2 * SsSize) + SsRd];
                    rdMaxInd = k;
                }

                if (sampleState[(k * 2 * SsSize) + SsSize + SsRd] < rdMinQ10)
                {
                    rdMinQ10 = sampleState[(k * 2 * SsSize) + SsSize + SsRd];
                    rdMinInd = k;
                }
            }

            if (rdMinQ10 < rdMaxQ10)
            {
                var dst = delDec + (rdMaxInd * DdSize) + i;
                var src = delDec + (rdMinInd * DdSize) + i;
                Buffer.MemoryCopy(src, dst, (DdSize - i) * sizeof(int), (DdSize - i) * sizeof(int));
                Buffer.MemoryCopy(sampleState + (rdMinInd * 2 * SsSize) + SsSize, sampleState + (rdMaxInd * 2 * SsSize), SsSize * sizeof(int), SsSize * sizeof(int));
            }

            var psDd = delDec + (winnerInd * DdSize);
            if (subfr > 0 || i >= decisionDelay)
            {
                pulses[i - decisionDelay] = (sbyte)RSHIFT_ROUND(psDd[DdQ + lastSmpleIdx], 10);
                xq[i - decisionDelay] = (short)SAT16(RSHIFT_ROUND(SMULWW(psDd[DdXq + lastSmpleIdx], delayedGainQ10[lastSmpleIdx]), 8));
                sLtpShpQ14[nsq.SLtpShpBufIdx - decisionDelay] = psDd[DdShape + lastSmpleIdx];
                sLtpQ15[nsq.SLtpBufIdx - decisionDelay] = psDd[DdPred + lastSmpleIdx];
            }

            nsq.SLtpShpBufIdx++;
            nsq.SLtpBufIdx++;

            for (var k = 0; k < nStates; k++)
            {
                var dd = delDec + (k * DdSize);
                var ss = sampleState + (k * 2 * SsSize);
                dd[DdLfAr] = ss[SsLfAr];
                dd[DdDiff] = ss[SsDiff];
                dd[DdSLpc + LpcBufLength + i] = ss[SsXq];
                dd[DdXq + *smplBufIdx] = ss[SsXq];
                dd[DdQ + *smplBufIdx] = ss[SsQ];
                dd[DdPred + *smplBufIdx] = LSHIFT(ss[SsLpcExc], 1);
                dd[DdShape + *smplBufIdx] = ss[SsLtpShp];
                dd[DdSeed] += RSHIFT_ROUND(ss[SsQ], 10);
                dd[DdRandState + *smplBufIdx] = dd[DdSeed];
                dd[DdRd] = ss[SsRd];
            }

            delayedGainQ10[*smplBufIdx] = gainQ10;
        }

        for (var k = 0; k < nStates; k++)
        {
            var dd = delDec + (k * DdSize);
            Buffer.MemoryCopy(dd + DdSLpc + length, dd + DdSLpc, LpcBufLength * sizeof(int), LpcBufLength * sizeof(int));
        }
    }

    private static void DelDecScaleStates(in SilkNsqParams p, SilkNsqState nsq, int* sLtpShpQ14, int* delDec, short* x16, int* xScQ10, short* sLtp,
        int* sLtpQ15, int subfr, int nStates, int ltpScaleQ14, int* gainsQ16, int* pitchL, int signalType, int decisionDelay)
    {
        var lag = pitchL[subfr];
        var invGainQ31 = INVERSE32_varQ(Math.Max(gainsQ16[subfr], 1), 47);
        var invGainQ26 = RSHIFT_ROUND(invGainQ31, 5);
        for (var i = 0; i < p.SubfrLength; i++)
        {
            xScQ10[i] = SMULWW(x16[i], invGainQ26);
        }

        if (nsq.RewhiteFlag != 0)
        {
            if (subfr == 0)
            {
                invGainQ31 = LSHIFT(SMULWB(invGainQ31, ltpScaleQ14), 2);
            }

            for (var i = nsq.SLtpBufIdx - lag - (LtpOrder / 2); i < nsq.SLtpBufIdx; i++)
            {
                sLtpQ15[i] = SMULWB(invGainQ31, sLtp[i]);
            }
        }

        if (gainsQ16[subfr] != nsq.PrevGainQ16)
        {
            var gainAdjQ16 = DIV32_varQ(nsq.PrevGainQ16, gainsQ16[subfr], 16);
            for (var i = nsq.SLtpShpBufIdx - p.LtpMemLength; i < nsq.SLtpShpBufIdx; i++)
            {
                sLtpShpQ14[i] = SMULWW(gainAdjQ16, sLtpShpQ14[i]);
            }

            if (signalType == TypeVoiced && nsq.RewhiteFlag == 0)
            {
                for (var i = nsq.SLtpBufIdx - lag - (LtpOrder / 2); i < nsq.SLtpBufIdx - decisionDelay; i++)
                {
                    sLtpQ15[i] = SMULWW(gainAdjQ16, sLtpQ15[i]);
                }
            }

            for (var k = 0; k < nStates; k++)
            {
                var dd = delDec + (k * DdSize);
                dd[DdLfAr] = SMULWW(gainAdjQ16, dd[DdLfAr]);
                dd[DdDiff] = SMULWW(gainAdjQ16, dd[DdDiff]);
                for (var i = 0; i < LpcBufLength; i++)
                {
                    dd[DdSLpc + i] = SMULWW(gainAdjQ16, dd[DdSLpc + i]);
                }

                for (var i = 0; i < MaxShapeLpcOrder; i++)
                {
                    dd[DdSAr2 + i] = SMULWW(gainAdjQ16, dd[DdSAr2 + i]);
                }

                for (var i = 0; i < DecisionDelay; i++)
                {
                    dd[DdPred + i] = SMULWW(gainAdjQ16, dd[DdPred + i]);
                    dd[DdShape + i] = SMULWW(gainAdjQ16, dd[DdShape + i]);
                }
            }

            nsq.PrevGainQ16 = gainsQ16[subfr];
        }
    }
}
