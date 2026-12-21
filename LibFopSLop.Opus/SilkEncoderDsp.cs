// Port of libopus 1.6.1 silk fixed-point encoder helpers: A2NLSF.c, NLSF_encode.c, NLSF_VQ.c, NLSF_del_dec_quant.c,
// NLSF_VQ_weights_laroia.c, interpolate.c, sort.c (increasing), quant_LTP_gains.c, VQ_WMat_EC.c, gain_quant.c,
// VAD.c, ana_filt_bank_1.c, sigm_Q15.c, stereo_LR_to_MS.c, stereo_find_predictor.c, stereo_quant_pred.c,
// stereo_encode_pred.c, inner_prod_aligned.c, encode_pulses.c, shell_coder.c, code_signs.c, biquad_alt.c,
// resampler_down2.c and resampler_down2_3.c (see docs/opus-upstream.md).
// Copyright (c) 2006-2011 Skype Limited.
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE-Opus.txt)

using static LibFopSLop.Opus.SilkMath;

namespace LibFopSLop.Opus;

/// <summary>VAD state (silk_VAD_state).</summary>
internal sealed class SilkVadState
{
    public readonly int[] AnaState = new int[2];
    public readonly int[] AnaState1 = new int[2];
    public readonly int[] AnaState2 = new int[2];
    public readonly int[] XnrgSubfr = new int[SilkEncoderDsp.VadNBands];
    public readonly int[] NrgRatioSmthQ8 = new int[SilkEncoderDsp.VadNBands];
    public short HpState;
    public readonly int[] Nl = new int[SilkEncoderDsp.VadNBands];
    public readonly int[] InvNl = new int[SilkEncoderDsp.VadNBands];
    public readonly int[] NoiseLevelBias = new int[SilkEncoderDsp.VadNBands];
    public int Counter;

    public void CopyFrom(SilkVadState o)
    {
        o.AnaState.CopyTo(AnaState, 0);
        o.AnaState1.CopyTo(AnaState1, 0);
        o.AnaState2.CopyTo(AnaState2, 0);
        o.XnrgSubfr.CopyTo(XnrgSubfr, 0);
        o.NrgRatioSmthQ8.CopyTo(NrgRatioSmthQ8, 0);
        HpState = o.HpState;
        o.Nl.CopyTo(Nl, 0);
        o.InvNl.CopyTo(InvNl, 0);
        o.NoiseLevelBias.CopyTo(NoiseLevelBias, 0);
        Counter = o.Counter;
    }

    /// <summary>silk_VAD_Init.</summary>
    public void Init()
    {
        Array.Clear(AnaState);
        Array.Clear(AnaState1);
        Array.Clear(AnaState2);
        Array.Clear(XnrgSubfr);
        HpState = 0;
        for (var b = 0; b < SilkEncoderDsp.VadNBands; b++)
        {
            NoiseLevelBias[b] = Math.Max(SilkEncoderDsp.VadNoiseLevelsBias / (b + 1), 1);
        }

        for (var b = 0; b < SilkEncoderDsp.VadNBands; b++)
        {
            Nl[b] = 100 * NoiseLevelBias[b];
            InvNl[b] = int.MaxValue / Nl[b];
        }

        Counter = 15;
        for (var b = 0; b < SilkEncoderDsp.VadNBands; b++)
        {
            NrgRatioSmthQ8[b] = 100 * 256;
        }
    }
}

/// <summary>Stereo encoder state (stereo_enc_state).</summary>
internal sealed class SilkStereoEncState
{
    public readonly short[] PredPrevQ13 = new short[2];
    public readonly short[] SMid = new short[2];
    public readonly short[] SSide = new short[2];
    public readonly int[] MidSideAmpQ0 = new int[4];
    public short SmthWidthQ14;
    public short WidthPrevQ14;
    public short SilentSideLen;
    public readonly sbyte[] PredIx = new sbyte[SilkEncoder.MaxFramesPerPacket * 2 * 3];
    public readonly sbyte[] MidOnlyFlags = new sbyte[SilkEncoder.MaxFramesPerPacket];

    public void Clear()
    {
        Array.Clear(PredPrevQ13);
        Array.Clear(SMid);
        Array.Clear(SSide);
        Array.Clear(MidSideAmpQ0);
        SmthWidthQ14 = 0;
        WidthPrevQ14 = 0;
        SilentSideLen = 0;
        Array.Clear(PredIx);
        Array.Clear(MidOnlyFlags);
    }
}

/// <summary>Fixed-point SILK encoder routines. Integer behaviour follows the C macros exactly.</summary>
internal static unsafe class SilkEncoderDsp
{
    public const int VadNBands = 4;
    public const int VadNoiseLevelsBias = 50;
    private const int VadInternalSubframesLog2 = 2;
    private const int VadInternalSubframes = 1 << VadInternalSubframesLog2;
    private const int VadNoiseLevelSmoothCoefQ16 = 1024;
    private const int VadNegativeOffsetQ5 = 128;
    private const int VadSnrFactorQ16 = 45000;
    private const int VadSnrSmoothCoefQ18 = 4096;

    private const int NlsfWQ = 2;
    private const int NlsfQuantMaxAmplitude = 4;
    private const int NlsfQuantMaxAmplitudeExt = 10;
    private const int NlsfQuantLevelAdjQ10 = (int)(0.1 * (1 << 10) + 0.5);
    private const int NlsfQuantDelDecStatesLog2 = 2;
    private const int NlsfQuantDelDecStates = 1 << NlsfQuantDelDecStatesLog2;
    private const int LsfCosTabSzFix = 128;
    private const int BinDivStepsA2NlsfFix = 3;
    private const int MaxIterationsA2NlsfFix = 16;

    private const int NLevelsQGain = 64;
    private const int MinQGainDb = 2;
    private const int MaxQGainDb = 88;
    private const int MaxDeltaGainQuant = 36;
    private const int MinDeltaGainQuant = -4;
    private const int GainOffset = (MinQGainDb * 128 / 6) + (16 * 128);
    private const int GainScaleQ16 = 65536 * (NLevelsQGain - 1) / ((MaxQGainDb - MinQGainDb) * 128 / 6);
    private const int GainInvScaleQ16 = 65536 * ((MaxQGainDb - MinQGainDb) * 128 / 6) / (NLevelsQGain - 1);

    private const int StereoQuantTabSize = 16;
    private const int StereoQuantSubSteps = 5;
    private const int StereoInterpLenMs = 8;

    private const int ShellCodecFrameLength = 16;
    private const int Log2ShellCodecFrameLength = 4;
    private const int NRateLevels = 10;
    private const int SilkMaxPulses = 16;

    private static int SubLshift32(int a, int b, int s) => a - LSHIFT(b, s);

    private static int AddLshift32(int a, int b, int s) => a + LSHIFT(b, s);

    // ---------------------------------------------------------------- A2NLSF

    private static void A2NlsfTransPoly(int* p, int dd)
    {
        for (var k = 2; k <= dd; k++)
        {
            for (var n = dd; n > k; n--)
            {
                p[n - 2] -= p[n];
            }

            p[k - 2] -= LSHIFT(p[k], 1);
        }
    }

    private static int A2NlsfEvalPoly(int* p, int x, int dd)
    {
        var y32 = p[dd];
        var xQ16 = LSHIFT(x, 4);
        for (var n = dd - 1; n >= 0; n--)
        {
            y32 = SMLAWW(p[n], y32, xQ16);
        }

        return y32;
    }

    private static void A2NlsfInit(int* aQ16, int* p, int* q, int dd)
    {
        p[dd] = 1 << 16;
        q[dd] = 1 << 16;
        for (var k = 0; k < dd; k++)
        {
            p[k] = -aQ16[dd - k - 1] - aQ16[dd + k];
            q[k] = -aQ16[dd - k - 1] + aQ16[dd + k];
        }

        for (var k = dd; k > 0; k--)
        {
            p[k - 1] -= p[k];
            q[k - 1] += q[k];
        }

        A2NlsfTransPoly(p, dd);
        A2NlsfTransPoly(q, dd);
    }

    /// <summary>silk_A2NLSF: LPC (Q16) to NLSF (Q15). Modifies aQ16 when bandwidth expansion is needed.</summary>
    public static void A2Nlsf(short* nlsf, int* aQ16, int d)
    {
        var cos = SilkTables.LsfCosTabFixQ12;
        var pBuf = stackalloc int[SilkEncoder.MaxLpcOrder / 2 + 1];
        var qBuf = stackalloc int[SilkEncoder.MaxLpcOrder / 2 + 1];
        var dd = d >> 1;
        A2NlsfInit(aQ16, pBuf, qBuf, dd);
        var p = pBuf;
        var xlo = (int)cos[0];
        var ylo = A2NlsfEvalPoly(p, xlo, dd);
        int rootIx;
        if (ylo < 0)
        {
            nlsf[0] = 0;
            p = qBuf;
            ylo = A2NlsfEvalPoly(p, xlo, dd);
            rootIx = 1;
        }
        else
        {
            rootIx = 0;
        }

        var k = 1;
        var i = 0;
        var thr = 0;
        while (true)
        {
            int xhi = cos[k];
            var yhi = A2NlsfEvalPoly(p, xhi, dd);
            if ((ylo <= 0 && yhi >= thr) || (ylo >= 0 && yhi <= -thr))
            {
                thr = yhi == 0 ? 1 : 0;
                var ffrac = -256;
                for (var m = 0; m < BinDivStepsA2NlsfFix; m++)
                {
                    var xmid = RSHIFT_ROUND(xlo + xhi, 1);
                    var ymid = A2NlsfEvalPoly(p, xmid, dd);
                    if ((ylo <= 0 && ymid >= 0) || (ylo >= 0 && ymid <= 0))
                    {
                        xhi = xmid;
                        yhi = ymid;
                    }
                    else
                    {
                        xlo = xmid;
                        ylo = ymid;
                        ffrac += 128 >> m;
                    }
                }

                if (Abs(ylo) < 65536)
                {
                    var den = ylo - yhi;
                    var nom = LSHIFT(ylo, 8 - BinDivStepsA2NlsfFix) + (den >> 1);
                    if (den != 0)
                    {
                        ffrac += nom / den;
                    }
                }
                else
                {
                    ffrac += ylo / ((ylo - yhi) >> (8 - BinDivStepsA2NlsfFix));
                }

                nlsf[rootIx] = (short)Math.Min(LSHIFT(k, 8) + ffrac, short.MaxValue);
                rootIx++;
                if (rootIx >= d)
                {
                    break;
                }

                p = (rootIx & 1) == 0 ? pBuf : qBuf;
                xlo = cos[k - 1];
                ylo = LSHIFT(1 - (rootIx & 2), 12);
            }
            else
            {
                k++;
                xlo = xhi;
                ylo = yhi;
                thr = 0;
                if (k > LsfCosTabSzFix)
                {
                    i++;
                    if (i > MaxIterationsA2NlsfFix)
                    {
                        nlsf[0] = (short)((1 << 15) / (d + 1));
                        for (k = 1; k < d; k++)
                        {
                            nlsf[k] = (short)(nlsf[k - 1] + nlsf[0]);
                        }

                        return;
                    }

                    SilkDsp.BwExpander32(new Span<int>(aQ16, d), d, 65536 - LSHIFT(1, i));
                    A2NlsfInit(aQ16, pBuf, qBuf, dd);
                    p = pBuf;
                    xlo = cos[0];
                    ylo = A2NlsfEvalPoly(p, xlo, dd);
                    if (ylo < 0)
                    {
                        nlsf[0] = 0;
                        p = qBuf;
                        ylo = A2NlsfEvalPoly(p, xlo, dd);
                        rootIx = 1;
                    }
                    else
                    {
                        rootIx = 0;
                    }

                    k = 1;
                }
            }
        }
    }

    // ---------------------------------------------------------------- NLSF quantization

    /// <summary>silk_insertion_sort_increasing.</summary>
    public static void InsertionSortIncreasing(int* a, int* idx, int l, int k)
    {
        int i, j, value;
        for (i = 0; i < k; i++)
        {
            idx[i] = i;
        }

        for (i = 1; i < k; i++)
        {
            value = a[i];
            for (j = i - 1; j >= 0 && value < a[j]; j--)
            {
                a[j + 1] = a[j];
                idx[j + 1] = idx[j];
            }

            a[j + 1] = value;
            idx[j + 1] = i;
        }

        for (i = k; i < l; i++)
        {
            value = a[i];
            if (value < a[k - 1])
            {
                for (j = k - 2; j >= 0 && value < a[j]; j--)
                {
                    a[j + 1] = a[j];
                    idx[j + 1] = idx[j];
                }

                a[j + 1] = value;
                idx[j + 1] = i;
            }
        }
    }

    /// <summary>silk_NLSF_VQ_weights_laroia.</summary>
    public static void NlsfVqWeightsLaroia(short* pNlsfwQOut, short* pNlsfQ15, int d)
    {
        var tmp1 = Math.Max((int)pNlsfQ15[0], 1);
        tmp1 = (1 << (15 + NlsfWQ)) / tmp1;
        var tmp2 = Math.Max(pNlsfQ15[1] - pNlsfQ15[0], 1);
        tmp2 = (1 << (15 + NlsfWQ)) / tmp2;
        pNlsfwQOut[0] = (short)Math.Min(tmp1 + tmp2, short.MaxValue);
        for (var k = 1; k < d - 1; k += 2)
        {
            tmp1 = Math.Max(pNlsfQ15[k + 1] - pNlsfQ15[k], 1);
            tmp1 = (1 << (15 + NlsfWQ)) / tmp1;
            pNlsfwQOut[k] = (short)Math.Min(tmp1 + tmp2, short.MaxValue);
            tmp2 = Math.Max(pNlsfQ15[k + 2] - pNlsfQ15[k + 1], 1);
            tmp2 = (1 << (15 + NlsfWQ)) / tmp2;
            pNlsfwQOut[k + 1] = (short)Math.Min(tmp1 + tmp2, short.MaxValue);
        }

        tmp1 = Math.Max((1 << 15) - pNlsfQ15[d - 1], 1);
        tmp1 = (1 << (15 + NlsfWQ)) / tmp1;
        pNlsfwQOut[d - 1] = (short)Math.Min(tmp1 + tmp2, short.MaxValue);
    }

    /// <summary>silk_interpolate.</summary>
    public static void Interpolate(short* xi, short* x0, short* x1, int ifactQ2, int d)
    {
        for (var i = 0; i < d; i++)
        {
            xi[i] = (short)(x0[i] + (SMULBB(x1[i] - x0[i], ifactQ2) >> 2));
        }
    }

    /// <summary>silk_NLSF_VQ.</summary>
    private static void NlsfVq(int* errQ24, short* inQ15, byte[] pCbQ8, short[] pWghtQ9, int k, int lpcOrder)
    {
        var cb = 0;
        for (var i = 0; i < k; i++)
        {
            var sumErrorQ24 = 0;
            var predQ24 = 0;
            for (var m = lpcOrder - 2; m >= 0; m -= 2)
            {
                var diffQ15 = SubLshift32(inQ15[m + 1], pCbQ8[cb + m + 1], 7);
                var diffwQ24 = SMULBB(diffQ15, pWghtQ9[cb + m + 1]);
                sumErrorQ24 += Abs(diffwQ24 - (predQ24 >> 1));
                predQ24 = diffwQ24;
                diffQ15 = SubLshift32(inQ15[m], pCbQ8[cb + m], 7);
                diffwQ24 = SMULBB(diffQ15, pWghtQ9[cb + m]);
                sumErrorQ24 += Abs(diffwQ24 - (predQ24 >> 1));
                predQ24 = diffwQ24;
            }

            errQ24[i] = sumErrorQ24;
            cb += lpcOrder;
        }
    }

    /// <summary>silk_NLSF_del_dec_quant.</summary>
    private static int NlsfDelDecQuant(sbyte* indices, short* xQ10, short* wQ5, byte* predCoefQ8, short* ecIx, byte[] ecRatesQ5,
        int quantStepSizeQ16, short invQuantStepSizeQ6, int muQ20, short order)
    {
        var indSort = stackalloc int[NlsfQuantDelDecStates];
        var ind = stackalloc sbyte[NlsfQuantDelDecStates * SilkEncoder.MaxLpcOrder];
        var prevOutQ10 = stackalloc short[2 * NlsfQuantDelDecStates];
        var rdQ25 = stackalloc int[2 * NlsfQuantDelDecStates];
        var rdMinQ25 = stackalloc int[NlsfQuantDelDecStates];
        var rdMaxQ25 = stackalloc int[NlsfQuantDelDecStates];
        var out0Table = stackalloc int[2 * NlsfQuantMaxAmplitudeExt];
        var out1Table = stackalloc int[2 * NlsfQuantMaxAmplitudeExt];
        short out0Q10, out1Q10;
        int i, j;

        for (i = -NlsfQuantMaxAmplitudeExt; i <= NlsfQuantMaxAmplitudeExt - 1; i++)
        {
            out0Q10 = (short)LSHIFT(i, 10);
            out1Q10 = (short)(out0Q10 + 1024);
            if (i > 0)
            {
                out0Q10 = (short)(out0Q10 - NlsfQuantLevelAdjQ10);
                out1Q10 = (short)(out1Q10 - NlsfQuantLevelAdjQ10);
            }
            else if (i == 0)
            {
                out1Q10 = (short)(out1Q10 - NlsfQuantLevelAdjQ10);
            }
            else if (i == -1)
            {
                out0Q10 = (short)(out0Q10 + NlsfQuantLevelAdjQ10);
            }
            else
            {
                out0Q10 = (short)(out0Q10 + NlsfQuantLevelAdjQ10);
                out1Q10 = (short)(out1Q10 + NlsfQuantLevelAdjQ10);
            }

            out0Table[i + NlsfQuantMaxAmplitudeExt] = SMULBB(out0Q10, quantStepSizeQ16) >> 16;
            out1Table[i + NlsfQuantMaxAmplitudeExt] = SMULBB(out1Q10, quantStepSizeQ16) >> 16;
        }

        var nStates = 1;
        rdQ25[0] = 0;
        prevOutQ10[0] = 0;
        for (i = order - 1; i >= 0; i--)
        {
            var rates = ecIx[i];
            int inQ10 = xQ10[i];
            for (j = 0; j < nStates; j++)
            {
                var predQ10 = SMULBB((short)predCoefQ8[i], prevOutQ10[j]) >> 8;
                int resQ10 = (short)(inQ10 - predQ10);
                var indTmp = SMULBB(invQuantStepSizeQ6, resQ10) >> 16;
                indTmp = LIMIT(indTmp, -NlsfQuantMaxAmplitudeExt, NlsfQuantMaxAmplitudeExt - 1);
                ind[(j * SilkEncoder.MaxLpcOrder) + i] = (sbyte)indTmp;
                out0Q10 = (short)out0Table[indTmp + NlsfQuantMaxAmplitudeExt];
                out1Q10 = (short)out1Table[indTmp + NlsfQuantMaxAmplitudeExt];
                out0Q10 = (short)(out0Q10 + predQ10);
                out1Q10 = (short)(out1Q10 + predQ10);
                prevOutQ10[j] = out0Q10;
                prevOutQ10[j + nStates] = out1Q10;
                int rate0Q5, rate1Q5;
                if (indTmp + 1 >= NlsfQuantMaxAmplitude)
                {
                    if (indTmp + 1 == NlsfQuantMaxAmplitude)
                    {
                        rate0Q5 = ecRatesQ5[rates + indTmp + NlsfQuantMaxAmplitude];
                        rate1Q5 = 280;
                    }
                    else
                    {
                        rate0Q5 = SMLABB(280 - (43 * NlsfQuantMaxAmplitude), 43, indTmp);
                        rate1Q5 = (short)(rate0Q5 + 43);
                    }
                }
                else if (indTmp <= -NlsfQuantMaxAmplitude)
                {
                    if (indTmp == -NlsfQuantMaxAmplitude)
                    {
                        rate0Q5 = 280;
                        rate1Q5 = ecRatesQ5[rates + indTmp + 1 + NlsfQuantMaxAmplitude];
                    }
                    else
                    {
                        rate0Q5 = SMLABB(280 - (43 * NlsfQuantMaxAmplitude), -43, indTmp);
                        rate1Q5 = (short)(rate0Q5 - 43);
                    }
                }
                else
                {
                    rate0Q5 = ecRatesQ5[rates + indTmp + NlsfQuantMaxAmplitude];
                    rate1Q5 = ecRatesQ5[rates + indTmp + 1 + NlsfQuantMaxAmplitude];
                }

                var rdTmpQ25 = rdQ25[j];
                int diffQ10 = (short)(inQ10 - out0Q10);
                rdQ25[j] = SMLABB(MLA(rdTmpQ25, SMULBB(diffQ10, diffQ10), wQ5[i]), muQ20, rate0Q5);
                diffQ10 = (short)(inQ10 - out1Q10);
                rdQ25[j + nStates] = SMLABB(MLA(rdTmpQ25, SMULBB(diffQ10, diffQ10), wQ5[i]), muQ20, rate1Q5);
            }

            if (nStates <= NlsfQuantDelDecStates / 2)
            {
                for (j = 0; j < nStates; j++)
                {
                    ind[((j + nStates) * SilkEncoder.MaxLpcOrder) + i] = (sbyte)(ind[(j * SilkEncoder.MaxLpcOrder) + i] + 1);
                }

                nStates <<= 1;
                for (j = nStates; j < NlsfQuantDelDecStates; j++)
                {
                    ind[(j * SilkEncoder.MaxLpcOrder) + i] = ind[((j - nStates) * SilkEncoder.MaxLpcOrder) + i];
                }
            }
            else
            {
                for (j = 0; j < NlsfQuantDelDecStates; j++)
                {
                    if (rdQ25[j] > rdQ25[j + NlsfQuantDelDecStates])
                    {
                        rdMaxQ25[j] = rdQ25[j];
                        rdMinQ25[j] = rdQ25[j + NlsfQuantDelDecStates];
                        rdQ25[j] = rdMinQ25[j];
                        rdQ25[j + NlsfQuantDelDecStates] = rdMaxQ25[j];
                        out0Q10 = prevOutQ10[j];
                        prevOutQ10[j] = prevOutQ10[j + NlsfQuantDelDecStates];
                        prevOutQ10[j + NlsfQuantDelDecStates] = out0Q10;
                        indSort[j] = j + NlsfQuantDelDecStates;
                    }
                    else
                    {
                        rdMinQ25[j] = rdQ25[j];
                        rdMaxQ25[j] = rdQ25[j + NlsfQuantDelDecStates];
                        indSort[j] = j;
                    }
                }

                while (true)
                {
                    var minMaxQ25 = int.MaxValue;
                    var maxMinQ25 = 0;
                    var indMinMax = 0;
                    var indMaxMin = 0;
                    for (j = 0; j < NlsfQuantDelDecStates; j++)
                    {
                        if (minMaxQ25 > rdMaxQ25[j])
                        {
                            minMaxQ25 = rdMaxQ25[j];
                            indMinMax = j;
                        }

                        if (maxMinQ25 < rdMinQ25[j])
                        {
                            maxMinQ25 = rdMinQ25[j];
                            indMaxMin = j;
                        }
                    }

                    if (minMaxQ25 >= maxMinQ25)
                    {
                        break;
                    }

                    indSort[indMaxMin] = indSort[indMinMax] ^ NlsfQuantDelDecStates;
                    rdQ25[indMaxMin] = rdQ25[indMinMax + NlsfQuantDelDecStates];
                    prevOutQ10[indMaxMin] = prevOutQ10[indMinMax + NlsfQuantDelDecStates];
                    rdMinQ25[indMaxMin] = 0;
                    rdMaxQ25[indMinMax] = int.MaxValue;
                    Buffer.MemoryCopy(ind + (indMinMax * SilkEncoder.MaxLpcOrder), ind + (indMaxMin * SilkEncoder.MaxLpcOrder), SilkEncoder.MaxLpcOrder, SilkEncoder.MaxLpcOrder);
                }

                for (j = 0; j < NlsfQuantDelDecStates; j++)
                {
                    ind[(j * SilkEncoder.MaxLpcOrder) + i] += (sbyte)(indSort[j] >> NlsfQuantDelDecStatesLog2);
                }
            }
        }

        var best = 0;
        var minQ25 = int.MaxValue;
        for (j = 0; j < 2 * NlsfQuantDelDecStates; j++)
        {
            if (minQ25 > rdQ25[j])
            {
                minQ25 = rdQ25[j];
                best = j;
            }
        }

        for (j = 0; j < order; j++)
        {
            indices[j] = ind[((best & (NlsfQuantDelDecStates - 1)) * SilkEncoder.MaxLpcOrder) + j];
        }

        indices[0] += (sbyte)(best >> NlsfQuantDelDecStatesLog2);
        return minQ25;
    }

    /// <summary>silk_NLSF_encode: quantizes pNlsfQ15 in place, writing the codebook indices.</summary>
    public static int NlsfEncode(sbyte* nlsfIndices, short* pNlsfQ15, SilkNlsfCodebook cb, short* pWQ2, int nlsfMuQ20, int nSurvivors, int signalType)
    {
        var order = cb.Order;
        SilkDsp.NlsfStabilize(new Span<short>(pNlsfQ15, order), cb.DeltaMinQ15, order);
        var errQ24 = stackalloc int[cb.NVectors];
        NlsfVq(errQ24, pNlsfQ15, cb.Cb1NlsfQ8, cb.Cb1WghtQ9, cb.NVectors, order);
        var tempIndices1 = stackalloc int[nSurvivors];
        InsertionSortIncreasing(errQ24, tempIndices1, cb.NVectors, nSurvivors);
        var rdQ25 = stackalloc int[nSurvivors];
        var tempIndices2 = stackalloc sbyte[nSurvivors * SilkEncoder.MaxLpcOrder];
        var resQ10 = stackalloc short[SilkEncoder.MaxLpcOrder];
        var wAdjQ5 = stackalloc short[SilkEncoder.MaxLpcOrder];
        var predQ8 = stackalloc byte[SilkEncoder.MaxLpcOrder];
        var ecIx = stackalloc short[SilkEncoder.MaxLpcOrder];
        var icdfBase = (signalType >> 1) * cb.NVectors;
        for (var s = 0; s < nSurvivors; s++)
        {
            var ind1 = tempIndices1[s];
            var cbBase = ind1 * order;
            for (var i = 0; i < order; i++)
            {
                var nlsfTmpQ15 = (short)(cb.Cb1NlsfQ8[cbBase + i] << 7);
                int wTmpQ9 = cb.Cb1WghtQ9[cbBase + i];
                resQ10[i] = (short)(SMULBB(pNlsfQ15[i] - nlsfTmpQ15, wTmpQ9) >> 14);
                wAdjQ5[i] = (short)DIV32_varQ(pWQ2[i], SMULBB(wTmpQ9, wTmpQ9), 21);
            }

            SilkDsp.NlsfUnpack(new Span<short>(ecIx, order), new Span<byte>(predQ8, order), cb, ind1);
            rdQ25[s] = NlsfDelDecQuant(tempIndices2 + (s * SilkEncoder.MaxLpcOrder), resQ10, wAdjQ5, predQ8, ecIx, cb.EcRatesQ5,
                cb.QuantStepSizeQ16, (short)cb.InvQuantStepSizeQ6, nlsfMuQ20, (short)order);
            int probQ8 = ind1 == 0 ? 256 - cb.Cb1Icdf[icdfBase + ind1] : cb.Cb1Icdf[icdfBase + ind1 - 1] - cb.Cb1Icdf[icdfBase + ind1];
            var bitsQ7 = (8 << 7) - Lin2Log(probQ8);
            rdQ25[s] = SMLABB(rdQ25[s], bitsQ7, nlsfMuQ20 >> 2);
        }

        int bestIndex;
        InsertionSortIncreasing(rdQ25, &bestIndex, nSurvivors, 1);
        nlsfIndices[0] = (sbyte)tempIndices1[bestIndex];
        for (var i = 0; i < order; i++)
        {
            nlsfIndices[1 + i] = tempIndices2[(bestIndex * SilkEncoder.MaxLpcOrder) + i];
        }

        SilkDsp.NlsfDecode(new Span<short>(pNlsfQ15, order), new ReadOnlySpan<sbyte>(nlsfIndices, order + 1), cb);
        return rdQ25[0];
    }

    // ---------------------------------------------------------------- LTP gains

    /// <summary>silk_VQ_WMat_EC_c.</summary>
    private static void VqWMatEc(sbyte* ind, int* resNrgQ15, int* rateDistQ8, int* gainQ7, int* xxQ17, int* xXQ17, sbyte[] cbQ7,
        byte[] cbGainQ7, byte[] clQ5, int subfrLen, int maxGainQ7, int l)
    {
        var negXxQ24 = stackalloc int[5];
        for (var i = 0; i < 5; i++)
        {
            negXxQ24[i] = -LSHIFT(xXQ17[i], 7);
        }

        *rateDistQ8 = int.MaxValue;
        *resNrgQ15 = int.MaxValue;
        *ind = 0;
        fixed (sbyte* cbBase = cbQ7)
        {
            var row = cbBase;
            for (var k = 0; k < l; k++)
            {
                int gainTmpQ7 = cbGainQ7[k];
                var sum1Q15 = (int)(1.001 * (1 << 15) + 0.5);
                var penalty = LSHIFT(Math.Max(gainTmpQ7 - maxGainQ7, 0), 11);

                var sum2Q24 = MLA(negXxQ24[0], xxQ17[1], row[1]);
                sum2Q24 = MLA(sum2Q24, xxQ17[2], row[2]);
                sum2Q24 = MLA(sum2Q24, xxQ17[3], row[3]);
                sum2Q24 = MLA(sum2Q24, xxQ17[4], row[4]);
                sum2Q24 = LSHIFT(sum2Q24, 1);
                sum2Q24 = MLA(sum2Q24, xxQ17[0], row[0]);
                sum1Q15 = SMLAWB(sum1Q15, sum2Q24, row[0]);

                sum2Q24 = MLA(negXxQ24[1], xxQ17[7], row[2]);
                sum2Q24 = MLA(sum2Q24, xxQ17[8], row[3]);
                sum2Q24 = MLA(sum2Q24, xxQ17[9], row[4]);
                sum2Q24 = LSHIFT(sum2Q24, 1);
                sum2Q24 = MLA(sum2Q24, xxQ17[6], row[1]);
                sum1Q15 = SMLAWB(sum1Q15, sum2Q24, row[1]);

                sum2Q24 = MLA(negXxQ24[2], xxQ17[13], row[3]);
                sum2Q24 = MLA(sum2Q24, xxQ17[14], row[4]);
                sum2Q24 = LSHIFT(sum2Q24, 1);
                sum2Q24 = MLA(sum2Q24, xxQ17[12], row[2]);
                sum1Q15 = SMLAWB(sum1Q15, sum2Q24, row[2]);

                sum2Q24 = MLA(negXxQ24[3], xxQ17[19], row[4]);
                sum2Q24 = LSHIFT(sum2Q24, 1);
                sum2Q24 = MLA(sum2Q24, xxQ17[18], row[3]);
                sum1Q15 = SMLAWB(sum1Q15, sum2Q24, row[3]);

                sum2Q24 = LSHIFT(negXxQ24[4], 1);
                sum2Q24 = MLA(sum2Q24, xxQ17[24], row[4]);
                sum1Q15 = SMLAWB(sum1Q15, sum2Q24, row[4]);

                if (sum1Q15 >= 0)
                {
                    var bitsResQ8 = SMULBB(subfrLen, Lin2Log(sum1Q15 + penalty) - (15 << 7));
                    var bitsTotQ8 = AddLshift32(bitsResQ8, clQ5[k], 3 - 1);
                    if (bitsTotQ8 <= *rateDistQ8)
                    {
                        *rateDistQ8 = bitsTotQ8;
                        *resNrgQ15 = sum1Q15 + penalty;
                        *ind = (sbyte)k;
                        *gainQ7 = gainTmpQ7;
                    }
                }

                row += 5;
            }
        }
    }

    /// <summary>silk_quant_LTP_gains.</summary>
    public static void QuantLtpGains(short* bQ14, sbyte* cbkIndex, sbyte* periodicityIndex, int* sumLogGainQ7, int* predGainDbQ7,
        int* xxQ17, int* xXQ17, int subfrLen, int nbSubfr)
    {
        var tempIdx = stackalloc sbyte[SilkEncoder.MaxNbSubfr];
        var minRateDistQ7 = int.MaxValue;
        var bestSumLogGainQ7 = 0;
        var resNrgQ15 = 0;
        const int gainSafety = (int)(0.4 * (1 << 7) + 0.5);
        const int maxLogGain = (int)((250.0f / 6.0) * (1 << 7) + 0.5);
        for (var k = 0; k < 3; k++)
        {
            var clPtrQ5 = SilkTables.LtpGainBitsQ5Ptrs[k];
            var cbkPtrQ7 = SilkTables.LtpVqPtrsQ7[k];
            var cbkGainPtrQ7 = SilkTables.LtpVqGainPtrsQ7[k];
            int cbkSize = SilkTables.LtpVqSizes[k];
            var xxPtr = xxQ17;
            var xXPtr = xXQ17;
            resNrgQ15 = 0;
            var rateDistQ7 = 0;
            var sumLogGainTmpQ7 = *sumLogGainQ7;
            for (var j = 0; j < nbSubfr; j++)
            {
                var maxGainQ7 = Log2Lin(maxLogGain - sumLogGainTmpQ7 + (7 << 7)) - gainSafety;
                int resNrgQ15Subfr, rateDistQ7Subfr, gainQ7;
                VqWMatEc(&tempIdx[j], &resNrgQ15Subfr, &rateDistQ7Subfr, &gainQ7, xxPtr, xXPtr, cbkPtrQ7, cbkGainPtrQ7, clPtrQ5, subfrLen, maxGainQ7, cbkSize);
                resNrgQ15 = ADD_POS_SAT32(resNrgQ15, resNrgQ15Subfr);
                rateDistQ7 = ADD_POS_SAT32(rateDistQ7, rateDistQ7Subfr);
                sumLogGainTmpQ7 = Math.Max(0, sumLogGainTmpQ7 + Lin2Log(gainSafety + gainQ7) - (7 << 7));
                xxPtr += 25;
                xXPtr += 5;
            }

            if (rateDistQ7 <= minRateDistQ7)
            {
                minRateDistQ7 = rateDistQ7;
                *periodicityIndex = (sbyte)k;
                for (var j = 0; j < nbSubfr; j++)
                {
                    cbkIndex[j] = tempIdx[j];
                }

                bestSumLogGainQ7 = sumLogGainTmpQ7;
            }
        }

        var cbk = SilkTables.LtpVqPtrsQ7[*periodicityIndex];
        for (var j = 0; j < nbSubfr; j++)
        {
            for (var k = 0; k < 5; k++)
            {
                bQ14[(j * 5) + k] = (short)LSHIFT(cbk[(cbkIndex[j] * 5) + k], 7);
            }
        }

        resNrgQ15 = nbSubfr == 2 ? resNrgQ15 >> 1 : resNrgQ15 >> 2;
        *sumLogGainQ7 = bestSumLogGainQ7;
        *predGainDbQ7 = SMULBB(-3, Lin2Log(resNrgQ15) - (15 << 7));
    }

    // ---------------------------------------------------------------- Gains

    /// <summary>silk_gains_quant.</summary>
    public static void GainsQuant(sbyte* ind, int* gainQ16, sbyte* prevInd, int conditional, int nbSubfr)
    {
        for (var k = 0; k < nbSubfr; k++)
        {
            ind[k] = (sbyte)SMULWB(GainScaleQ16, Lin2Log(gainQ16[k]) - GainOffset);
            if (ind[k] < *prevInd)
            {
                ind[k]++;
            }

            ind[k] = (sbyte)LIMIT(ind[k], 0, NLevelsQGain - 1);
            if (k == 0 && conditional == 0)
            {
                ind[k] = (sbyte)LIMIT(ind[k], *prevInd + MinDeltaGainQuant, NLevelsQGain - 1);
                *prevInd = ind[k];
            }
            else
            {
                ind[k] = (sbyte)(ind[k] - *prevInd);
                var doubleStepSizeThreshold = (2 * MaxDeltaGainQuant) - NLevelsQGain + *prevInd;
                if (ind[k] > doubleStepSizeThreshold)
                {
                    ind[k] = (sbyte)(doubleStepSizeThreshold + ((ind[k] - doubleStepSizeThreshold + 1) >> 1));
                }

                ind[k] = (sbyte)LIMIT(ind[k], MinDeltaGainQuant, MaxDeltaGainQuant);
                if (ind[k] > doubleStepSizeThreshold)
                {
                    *prevInd = (sbyte)(*prevInd + LSHIFT(ind[k], 1) - doubleStepSizeThreshold);
                    *prevInd = (sbyte)Math.Min((int)*prevInd, NLevelsQGain - 1);
                }
                else
                {
                    *prevInd = (sbyte)(*prevInd + ind[k]);
                }

                ind[k] = (sbyte)(ind[k] - MinDeltaGainQuant);
            }

            gainQ16[k] = Log2Lin(Math.Min(SMULWB(GainInvScaleQ16, *prevInd) + GainOffset, 3967));
        }
    }

    /// <summary>silk_gains_ID.</summary>
    public static int GainsId(sbyte* ind, int nbSubfr)
    {
        var gainsId = 0;
        for (var k = 0; k < nbSubfr; k++)
        {
            gainsId = ind[k] + LSHIFT(gainsId, 8);
        }

        return gainsId;
    }

    // ---------------------------------------------------------------- VAD

    private static readonly int[] SigmLutSlopeQ10 = [237, 153, 73, 30, 12, 7];
    private static readonly int[] SigmLutPosQ15 = [16384, 23955, 28861, 31213, 32178, 32548];
    private static readonly int[] SigmLutNegQ15 = [16384, 8812, 3906, 1554, 589, 219];
    private static readonly int[] TiltWeights = [30000, 6000, -12000, -12000];

    /// <summary>silk_sigm_Q15.</summary>
    public static int SigmQ15(int inQ5)
    {
        int ind;
        if (inQ5 < 0)
        {
            inQ5 = -inQ5;
            if (inQ5 >= 6 * 32)
            {
                return 0;
            }

            ind = inQ5 >> 5;
            return SigmLutNegQ15[ind] - SMULBB(SigmLutSlopeQ10[ind], inQ5 & 0x1F);
        }

        if (inQ5 >= 6 * 32)
        {
            return 32767;
        }

        ind = inQ5 >> 5;
        return SigmLutPosQ15[ind] + SMULBB(SigmLutSlopeQ10[ind], inQ5 & 0x1F);
    }

    /// <summary>silk_ana_filt_bank_1. Input and output may alias (in-place halves).</summary>
    private static void AnaFiltBank1(short* input, int[] s, short* outL, short* outH, int n)
    {
        const short aFb120 = 5394 << 1;
        const short aFb121 = -24290;
        var n2 = n >> 1;
        for (var k = 0; k < n2; k++)
        {
            var in32 = LSHIFT(input[2 * k], 10);
            var y = in32 - s[0];
            var x = SMLAWB(y, y, aFb121);
            var out1 = s[0] + x;
            s[0] = in32 + x;
            in32 = LSHIFT(input[(2 * k) + 1], 10);
            y = in32 - s[1];
            x = SMULWB(y, aFb120);
            var out2 = s[1] + x;
            s[1] = in32 + x;
            outL[k] = (short)SAT16(RSHIFT_ROUND(out2 + out1, 11));
            outH[k] = (short)SAT16(RSHIFT_ROUND(out2 - out1, 11));
        }
    }

    private static void VadGetNoiseLevels(int* pX, SilkVadState vad)
    {
        int minCoef;
        if (vad.Counter < 1000)
        {
            minCoef = short.MaxValue / ((vad.Counter >> 4) + 1);
            vad.Counter++;
        }
        else
        {
            minCoef = 0;
        }

        for (var k = 0; k < VadNBands; k++)
        {
            var nl = vad.Nl[k];
            var nrg = ADD_POS_SAT32(pX[k], vad.NoiseLevelBias[k]);
            var invNrg = int.MaxValue / nrg;
            int coef;
            if (nrg > LSHIFT(nl, 3))
            {
                coef = VadNoiseLevelSmoothCoefQ16 >> 3;
            }
            else if (nrg < nl)
            {
                coef = VadNoiseLevelSmoothCoefQ16;
            }
            else
            {
                coef = SMULWB(SMULWW(invNrg, nl), VadNoiseLevelSmoothCoefQ16 << 1);
            }

            coef = Math.Max(coef, minCoef);
            vad.InvNl[k] = SMLAWB(vad.InvNl[k], invNrg - vad.InvNl[k], coef);
            nl = int.MaxValue / vad.InvNl[k];
            nl = Math.Min(nl, 0x00FFFFFF);
            vad.Nl[k] = nl;
        }
    }

    /// <summary>silk_VAD_GetSA_Q8_c. Returns speech activity (Q8), input tilt (Q15) and the band qualities.</summary>
    public static void VadGetSaQ8(SilkVadState vad, short* pIn, int frameLength, int fsKhz, short[] scratch,
        out int speechActivityQ8, out int inputTiltQ15, int[] inputQualityBandsQ15)
    {
        var xnrg = stackalloc int[VadNBands];
        var nrgToNoiseRatioQ8 = stackalloc int[VadNBands];
        var xOffset = stackalloc int[VadNBands];
        var decimatedFramelength1 = frameLength >> 1;
        var decimatedFramelength2 = frameLength >> 2;
        var decimatedFramelength = frameLength >> 3;
        xOffset[0] = 0;
        xOffset[1] = decimatedFramelength + decimatedFramelength2;
        xOffset[2] = xOffset[1] + decimatedFramelength;
        xOffset[3] = xOffset[2] + decimatedFramelength2;
        int sumSquared;
        // X holds the four sub-band signals back to back: xOffset[3] + frameLength / 2 samples.
        if (scratch.Length < xOffset[3] + decimatedFramelength1)
        {
            throw new ArgumentException("VAD scratch too small.", nameof(scratch));
        }

        fixed (short* x = scratch)
        {
            AnaFiltBank1(pIn, vad.AnaState, x, x + xOffset[3], frameLength);
            AnaFiltBank1(x, vad.AnaState1, x, x + xOffset[2], decimatedFramelength1);
            AnaFiltBank1(x, vad.AnaState2, x, x + xOffset[1], decimatedFramelength2);

            x[decimatedFramelength - 1] = (short)(x[decimatedFramelength - 1] >> 1);
            var hpStateTmp = x[decimatedFramelength - 1];
            for (var i = decimatedFramelength - 1; i > 0; i--)
            {
                x[i - 1] = (short)(x[i - 1] >> 1);
                x[i] -= x[i - 1];
            }

            x[0] -= vad.HpState;
            vad.HpState = hpStateTmp;

            sumSquared = 0;
            for (var b = 0; b < VadNBands; b++)
            {
                decimatedFramelength = frameLength >> Math.Min(VadNBands - b, VadNBands - 1);
                var decSubframeLength = decimatedFramelength >> VadInternalSubframesLog2;
                var decSubframeOffset = 0;
                xnrg[b] = vad.XnrgSubfr[b];
                for (var s = 0; s < VadInternalSubframes; s++)
                {
                    sumSquared = 0;
                    for (var i = 0; i < decSubframeLength; i++)
                    {
                        var xTmp = x[xOffset[b] + i + decSubframeOffset] >> 3;
                        sumSquared = SMLABB(sumSquared, xTmp, xTmp);
                    }

                    xnrg[b] = s < VadInternalSubframes - 1 ? ADD_POS_SAT32(xnrg[b], sumSquared) : ADD_POS_SAT32(xnrg[b], sumSquared >> 1);
                    decSubframeOffset += decSubframeLength;
                }

                vad.XnrgSubfr[b] = sumSquared;
            }
        }

        VadGetNoiseLevels(xnrg, vad);

        sumSquared = 0;
        var inputTilt = 0;
        int snrQ7;
        int speechNrg;
        for (var b = 0; b < VadNBands; b++)
        {
            speechNrg = xnrg[b] - vad.Nl[b];
            if (speechNrg > 0)
            {
                if ((xnrg[b] & 0xFF800000) == 0)
                {
                    nrgToNoiseRatioQ8[b] = LSHIFT(xnrg[b], 8) / (vad.Nl[b] + 1);
                }
                else
                {
                    nrgToNoiseRatioQ8[b] = xnrg[b] / ((vad.Nl[b] >> 8) + 1);
                }

                snrQ7 = Lin2Log(nrgToNoiseRatioQ8[b]) - (8 * 128);
                sumSquared = SMLABB(sumSquared, snrQ7, snrQ7);
                if (speechNrg < (1 << 20))
                {
                    snrQ7 = SMULWB(LSHIFT(SQRT_APPROX(speechNrg), 6), snrQ7);
                }

                inputTilt = SMLAWB(inputTilt, TiltWeights[b], snrQ7);
            }
            else
            {
                nrgToNoiseRatioQ8[b] = 256;
            }
        }

        sumSquared /= VadNBands;
        int pSnrDbQ7 = (short)(3 * SQRT_APPROX(sumSquared));
        var saQ15 = SigmQ15(SMULWB(VadSnrFactorQ16, pSnrDbQ7) - VadNegativeOffsetQ5);
        inputTiltQ15 = LSHIFT(SigmQ15(inputTilt) - 16384, 1);

        speechNrg = 0;
        for (var b = 0; b < VadNBands; b++)
        {
            speechNrg += (b + 1) * ((xnrg[b] - vad.Nl[b]) >> 4);
        }

        if (frameLength == 20 * fsKhz)
        {
            speechNrg >>= 1;
        }

        if (speechNrg <= 0)
        {
            saQ15 >>= 1;
        }
        else if (speechNrg < 16384)
        {
            speechNrg = LSHIFT(speechNrg, 16);
            speechNrg = SQRT_APPROX(speechNrg);
            saQ15 = SMULWB(32768 + speechNrg, saQ15);
        }

        speechActivityQ8 = Math.Min(saQ15 >> 7, byte.MaxValue);

        var smoothCoefQ16 = SMULWB(VadSnrSmoothCoefQ18, SMULWB(saQ15, saQ15));
        if (frameLength == 10 * fsKhz)
        {
            smoothCoefQ16 >>= 1;
        }

        for (var b = 0; b < VadNBands; b++)
        {
            vad.NrgRatioSmthQ8[b] = SMLAWB(vad.NrgRatioSmthQ8[b], nrgToNoiseRatioQ8[b] - vad.NrgRatioSmthQ8[b], smoothCoefQ16);
            snrQ7 = 3 * (Lin2Log(vad.NrgRatioSmthQ8[b]) - (8 * 128));
            inputQualityBandsQ15[b] = SigmQ15((snrQ7 - (16 * 128)) >> 4);
        }
    }

    // ---------------------------------------------------------------- Stereo

    private static int InnerProdAlignedScale(short* inVec1, short* inVec2, int scale, int len)
    {
        var sum = 0;
        for (var i = 0; i < len; i++)
        {
            sum += SMULBB(inVec1[i], inVec2[i]) >> scale;
        }

        return sum;
    }

    /// <summary>silk_stereo_find_predictor.</summary>
    private static int StereoFindPredictor(int* ratioQ14, short* x, short* y, int[] midResAmpQ0, int ampOffset, int length, int smoothCoefQ16)
    {
        SilkDsp.SumSqrShift(out var nrgx, out var scale1, new ReadOnlySpan<short>(x, length), length);
        SilkDsp.SumSqrShift(out var nrgy, out var scale2, new ReadOnlySpan<short>(y, length), length);
        var scale = Math.Max(scale1, scale2);
        scale += scale & 1;
        nrgy >>= scale - scale2;
        nrgx >>= scale - scale1;
        nrgx = Math.Max(nrgx, 1);
        var corr = InnerProdAlignedScale(x, y, scale, length);
        var predQ13 = DIV32_varQ(corr, nrgx, 13);
        predQ13 = LIMIT(predQ13, -(1 << 14), 1 << 14);
        var pred2Q10 = SMULWB(predQ13, predQ13);
        smoothCoefQ16 = Math.Max(smoothCoefQ16, Abs(pred2Q10));
        scale >>= 1;
        midResAmpQ0[ampOffset] = SMLAWB(midResAmpQ0[ampOffset], LSHIFT(SQRT_APPROX(nrgx), scale) - midResAmpQ0[ampOffset], smoothCoefQ16);
        nrgy = SubLshift32(nrgy, SMULWB(corr, predQ13), 3 + 1);
        nrgy = AddLshift32(nrgy, SMULWB(nrgx, pred2Q10), 6);
        midResAmpQ0[ampOffset + 1] = SMLAWB(midResAmpQ0[ampOffset + 1], LSHIFT(SQRT_APPROX(nrgy), scale) - midResAmpQ0[ampOffset + 1], smoothCoefQ16);
        *ratioQ14 = DIV32_varQ(midResAmpQ0[ampOffset + 1], Math.Max(midResAmpQ0[ampOffset], 1), 14);
        *ratioQ14 = LIMIT(*ratioQ14, 0, 32767);
        return predQ13;
    }

    /// <summary>silk_stereo_quant_pred. ix is [2][3].</summary>
    private static void StereoQuantPred(int* predQ13, sbyte* ix)
    {
        var quantPredQ13 = 0;
        const int halfStepQ16 = (int)((0.5 / StereoQuantSubSteps) * (1 << 16) + 0.5);
        var tab = SilkTables.StereoPredQuantQ13;
        for (var n = 0; n < 2; n++)
        {
            var errMinQ13 = int.MaxValue;
            for (var i = 0; i < StereoQuantTabSize - 1; i++)
            {
                int lowQ13 = tab[i];
                var stepQ13 = SMULWB(tab[i + 1] - lowQ13, halfStepQ16);
                for (var j = 0; j < StereoQuantSubSteps; j++)
                {
                    var lvlQ13 = SMLABB(lowQ13, stepQ13, (2 * j) + 1);
                    var errQ13 = Abs(predQ13[n] - lvlQ13);
                    if (errQ13 < errMinQ13)
                    {
                        errMinQ13 = errQ13;
                        quantPredQ13 = lvlQ13;
                        ix[(n * 3) + 0] = (sbyte)i;
                        ix[(n * 3) + 1] = (sbyte)j;
                    }
                    else
                    {
                        goto Done;
                    }
                }
            }

        Done:
            ix[(n * 3) + 2] = (sbyte)(ix[(n * 3) + 0] / 3);
            ix[(n * 3) + 0] -= (sbyte)(ix[(n * 3) + 2] * 3);
            predQ13[n] = quantPredQ13;
        }

        predQ13[0] -= predQ13[1];
    }

    /// <summary>silk_stereo_LR_to_MS. x1 and x2 point at frame start; two history samples precede each.</summary>
    public static void StereoLrToMs(SilkStereoEncState state, short* x1, short* x2, sbyte* ix, sbyte* midOnlyFlag, int* midSideRatesBps,
        int totalRateBps, int prevSpeechActQ8, int toMono, int fsKhz, int frameLength)
    {
        var mid = x1 - 2;
        var side = stackalloc short[frameLength + 2];
        int n;
        for (n = 0; n < frameLength + 2; n++)
        {
            var sum = x1[n - 2] + x2[n - 2];
            var diff = x1[n - 2] - x2[n - 2];
            mid[n] = (short)RSHIFT_ROUND(sum, 1);
            side[n] = (short)SAT16(RSHIFT_ROUND(diff, 1));
        }

        mid[0] = state.SMid[0];
        mid[1] = state.SMid[1];
        side[0] = state.SSide[0];
        side[1] = state.SSide[1];
        state.SMid[0] = mid[frameLength];
        state.SMid[1] = mid[frameLength + 1];
        state.SSide[0] = side[frameLength];
        state.SSide[1] = side[frameLength + 1];

        var lpMid = stackalloc short[frameLength];
        var hpMid = stackalloc short[frameLength];
        for (n = 0; n < frameLength; n++)
        {
            var sum = RSHIFT_ROUND(AddLshift32(mid[n] + mid[n + 2], mid[n + 1], 1), 2);
            lpMid[n] = (short)sum;
            hpMid[n] = (short)(mid[n + 1] - sum);
        }

        var lpSide = stackalloc short[frameLength];
        var hpSide = stackalloc short[frameLength];
        for (n = 0; n < frameLength; n++)
        {
            var sum = RSHIFT_ROUND(AddLshift32(side[n] + side[n + 2], side[n + 1], 1), 2);
            lpSide[n] = (short)sum;
            hpSide[n] = (short)(side[n + 1] - sum);
        }

        var is10MsFrame = frameLength == 10 * fsKhz;
        var smoothCoefQ16 = is10MsFrame ? (int)((0.01 / 2) * (1 << 16) + 0.5) : (int)(0.01 * (1 << 16) + 0.5);
        smoothCoefQ16 = SMULWB(SMULBB(prevSpeechActQ8, prevSpeechActQ8), smoothCoefQ16);

        var predQ13 = stackalloc int[2];
        int lpRatioQ14, hpRatioQ14;
        predQ13[0] = StereoFindPredictor(&lpRatioQ14, lpMid, lpSide, state.MidSideAmpQ0, 0, frameLength, smoothCoefQ16);
        predQ13[1] = StereoFindPredictor(&hpRatioQ14, hpMid, hpSide, state.MidSideAmpQ0, 2, frameLength, smoothCoefQ16);
        var fracQ16 = SMLABB(hpRatioQ14, lpRatioQ14, 3);
        fracQ16 = Math.Min(fracQ16, 1 << 16);

        totalRateBps -= is10MsFrame ? 1200 : 600;
        if (totalRateBps < 1)
        {
            totalRateBps = 1;
        }

        var minMidRateBps = SMLABB(2000, fsKhz, 600);
        var frac3Q16 = 3 * fracQ16;
        midSideRatesBps[0] = DIV32_varQ(totalRateBps, ((8 + 5) << 16) + frac3Q16, 16 + 3);
        int widthQ14;
        if (midSideRatesBps[0] < minMidRateBps)
        {
            midSideRatesBps[0] = minMidRateBps;
            midSideRatesBps[1] = totalRateBps - midSideRatesBps[0];
            widthQ14 = DIV32_varQ(LSHIFT(midSideRatesBps[1], 1) - minMidRateBps, SMULWB((1 << 16) + frac3Q16, minMidRateBps), 14 + 2);
            widthQ14 = LIMIT(widthQ14, 0, 1 << 14);
        }
        else
        {
            midSideRatesBps[1] = totalRateBps - midSideRatesBps[0];
            widthQ14 = 1 << 14;
        }

        state.SmthWidthQ14 = (short)SMLAWB(state.SmthWidthQ14, widthQ14 - state.SmthWidthQ14, smoothCoefQ16);

        *midOnlyFlag = 0;
        if (toMono != 0)
        {
            widthQ14 = 0;
            predQ13[0] = 0;
            predQ13[1] = 0;
            StereoQuantPred(predQ13, ix);
        }
        else if (state.WidthPrevQ14 == 0 &&
                 ((8 * totalRateBps) < (13 * minMidRateBps) || SMULWB(fracQ16, state.SmthWidthQ14) < (int)(0.05 * (1 << 14) + 0.5)))
        {
            predQ13[0] = SMULBB(state.SmthWidthQ14, predQ13[0]) >> 14;
            predQ13[1] = SMULBB(state.SmthWidthQ14, predQ13[1]) >> 14;
            StereoQuantPred(predQ13, ix);
            widthQ14 = 0;
            predQ13[0] = 0;
            predQ13[1] = 0;
            midSideRatesBps[0] = totalRateBps;
            midSideRatesBps[1] = 0;
            *midOnlyFlag = 1;
        }
        else if (state.WidthPrevQ14 != 0 &&
                 ((8 * totalRateBps) < (11 * minMidRateBps) || SMULWB(fracQ16, state.SmthWidthQ14) < (int)(0.02 * (1 << 14) + 0.5)))
        {
            predQ13[0] = SMULBB(state.SmthWidthQ14, predQ13[0]) >> 14;
            predQ13[1] = SMULBB(state.SmthWidthQ14, predQ13[1]) >> 14;
            StereoQuantPred(predQ13, ix);
            widthQ14 = 0;
            predQ13[0] = 0;
            predQ13[1] = 0;
        }
        else if (state.SmthWidthQ14 > (int)(0.95 * (1 << 14) + 0.5))
        {
            StereoQuantPred(predQ13, ix);
            widthQ14 = 1 << 14;
        }
        else
        {
            predQ13[0] = SMULBB(state.SmthWidthQ14, predQ13[0]) >> 14;
            predQ13[1] = SMULBB(state.SmthWidthQ14, predQ13[1]) >> 14;
            StereoQuantPred(predQ13, ix);
            widthQ14 = state.SmthWidthQ14;
        }

        if (*midOnlyFlag == 1)
        {
            state.SilentSideLen = (short)(state.SilentSideLen + frameLength - (StereoInterpLenMs * fsKhz));
            if (state.SilentSideLen < SilkEncoder.LaShapeMs * fsKhz)
            {
                *midOnlyFlag = 0;
            }
            else
            {
                state.SilentSideLen = 10000;
            }
        }
        else
        {
            state.SilentSideLen = 0;
        }

        if (*midOnlyFlag == 0 && midSideRatesBps[1] < 1)
        {
            midSideRatesBps[1] = 1;
            midSideRatesBps[0] = Math.Max(1, totalRateBps - midSideRatesBps[1]);
        }

        var pred0Q13 = -state.PredPrevQ13[0];
        var pred1Q13 = -state.PredPrevQ13[1];
        var wQ24 = LSHIFT(state.WidthPrevQ14, 10);
        var denomQ16 = (1 << 16) / (StereoInterpLenMs * fsKhz);
        var delta0Q13 = -RSHIFT_ROUND(SMULBB(predQ13[0] - state.PredPrevQ13[0], denomQ16), 16);
        var delta1Q13 = -RSHIFT_ROUND(SMULBB(predQ13[1] - state.PredPrevQ13[1], denomQ16), 16);
        var deltawQ24 = LSHIFT(SMULWB(widthQ14 - state.WidthPrevQ14, denomQ16), 10);
        for (n = 0; n < StereoInterpLenMs * fsKhz; n++)
        {
            pred0Q13 += delta0Q13;
            pred1Q13 += delta1Q13;
            wQ24 += deltawQ24;
            var sum = LSHIFT(AddLshift32(mid[n] + mid[n + 2], mid[n + 1], 1), 9);
            sum = SMLAWB(SMULWB(wQ24, side[n + 1]), sum, pred0Q13);
            sum = SMLAWB(sum, LSHIFT(mid[n + 1], 11), pred1Q13);
            x2[n - 1] = (short)SAT16(RSHIFT_ROUND(sum, 8));
        }

        pred0Q13 = -predQ13[0];
        pred1Q13 = -predQ13[1];
        wQ24 = LSHIFT(widthQ14, 10);
        for (n = StereoInterpLenMs * fsKhz; n < frameLength; n++)
        {
            var sum = LSHIFT(AddLshift32(mid[n] + mid[n + 2], mid[n + 1], 1), 9);
            sum = SMLAWB(SMULWB(wQ24, side[n + 1]), sum, pred0Q13);
            sum = SMLAWB(sum, LSHIFT(mid[n + 1], 11), pred1Q13);
            x2[n - 1] = (short)SAT16(RSHIFT_ROUND(sum, 8));
        }

        state.PredPrevQ13[0] = (short)predQ13[0];
        state.PredPrevQ13[1] = (short)predQ13[1];
        state.WidthPrevQ14 = (short)widthQ14;
    }

    /// <summary>silk_stereo_encode_pred.</summary>
    public static void StereoEncodePred(RangeCoder enc, sbyte* ix)
    {
        var n = (5 * ix[2]) + ix[5];
        enc.EncodeIcdf(n, SilkTables.StereoPredJointIcdf, 8);
        for (n = 0; n < 2; n++)
        {
            enc.EncodeIcdf(ix[(n * 3) + 0], SilkTables.Uniform3Icdf, 8);
            enc.EncodeIcdf(ix[(n * 3) + 1], SilkTables.Uniform5Icdf, 8);
        }
    }

    /// <summary>silk_stereo_encode_mid_only.</summary>
    public static void StereoEncodeMidOnly(RangeCoder enc, int midOnlyFlag) => enc.EncodeIcdf(midOnlyFlag, SilkTables.StereoOnlyCodeMidIcdf, 8);

    // ---------------------------------------------------------------- Pulses

    private static int CombineAndCheck(int* pulsesComb, int* pulsesIn, int maxPulses, int len)
    {
        for (var k = 0; k < len; k++)
        {
            var sum = pulsesIn[2 * k] + pulsesIn[(2 * k) + 1];
            if (sum > maxPulses)
            {
                return 1;
            }

            pulsesComb[k] = sum;
        }

        return 0;
    }

    private static void CombinePulses(int* output, int* input, int len)
    {
        for (var k = 0; k < len; k++)
        {
            output[k] = input[2 * k] + input[(2 * k) + 1];
        }
    }

    private static void EncodeSplit(RangeCoder enc, int pChild1, int p, byte[] shellTable)
    {
        if (p > 0)
        {
            enc.EncodeIcdf(pChild1, shellTable.AsSpan(SilkTables.ShellCodeTableOffsets[p]), 8);
        }
    }

    /// <summary>silk_shell_encoder.</summary>
    private static void ShellEncoder(RangeCoder enc, int* pulses0)
    {
        var pulses1 = stackalloc int[8];
        var pulses2 = stackalloc int[4];
        var pulses3 = stackalloc int[2];
        var pulses4 = stackalloc int[1];
        CombinePulses(pulses1, pulses0, 8);
        CombinePulses(pulses2, pulses1, 4);
        CombinePulses(pulses3, pulses2, 2);
        CombinePulses(pulses4, pulses3, 1);
        EncodeSplit(enc, pulses3[0], pulses4[0], SilkTables.ShellCodeTable3);
        EncodeSplit(enc, pulses2[0], pulses3[0], SilkTables.ShellCodeTable2);
        EncodeSplit(enc, pulses1[0], pulses2[0], SilkTables.ShellCodeTable1);
        EncodeSplit(enc, pulses0[0], pulses1[0], SilkTables.ShellCodeTable0);
        EncodeSplit(enc, pulses0[2], pulses1[1], SilkTables.ShellCodeTable0);
        EncodeSplit(enc, pulses1[2], pulses2[1], SilkTables.ShellCodeTable1);
        EncodeSplit(enc, pulses0[4], pulses1[2], SilkTables.ShellCodeTable0);
        EncodeSplit(enc, pulses0[6], pulses1[3], SilkTables.ShellCodeTable0);
        EncodeSplit(enc, pulses2[2], pulses3[1], SilkTables.ShellCodeTable2);
        EncodeSplit(enc, pulses1[4], pulses2[2], SilkTables.ShellCodeTable1);
        EncodeSplit(enc, pulses0[8], pulses1[4], SilkTables.ShellCodeTable0);
        EncodeSplit(enc, pulses0[10], pulses1[5], SilkTables.ShellCodeTable0);
        EncodeSplit(enc, pulses1[6], pulses2[3], SilkTables.ShellCodeTable1);
        EncodeSplit(enc, pulses0[12], pulses1[6], SilkTables.ShellCodeTable0);
        EncodeSplit(enc, pulses0[14], pulses1[7], SilkTables.ShellCodeTable0);
    }

    /// <summary>silk_encode_signs.</summary>
    private static void EncodeSigns(RangeCoder enc, sbyte* pulses, int length, int signalType, int quantOffsetType, int* sumPulses)
    {
        Span<byte> icdf = stackalloc byte[2];
        icdf[1] = 0;
        var q = pulses;
        var icdfBase = SMULBB(7, quantOffsetType + (signalType << 1));
        length = (length + (ShellCodecFrameLength / 2)) >> Log2ShellCodecFrameLength;
        for (var i = 0; i < length; i++)
        {
            var p = sumPulses[i];
            if (p > 0)
            {
                icdf[0] = SilkTables.SignIcdf[icdfBase + Math.Min(p & 0x1F, 6)];
                for (var j = 0; j < ShellCodecFrameLength; j++)
                {
                    if (q[j] != 0)
                    {
                        enc.EncodeIcdf((q[j] >> 15) + 1, icdf, 8);
                    }
                }
            }

            q += ShellCodecFrameLength;
        }
    }

    /// <summary>silk_encode_pulses. pulses must have room for a trailing zero-padded shell block.</summary>
    public static void EncodePulses(RangeCoder enc, int signalType, int quantOffsetType, sbyte* pulses, int frameLength)
    {
        var pulsesComb = stackalloc int[8];
        var iter = frameLength >> Log2ShellCodecFrameLength;
        if (iter * ShellCodecFrameLength < frameLength)
        {
            iter++;
            new Span<sbyte>(pulses + frameLength, ShellCodecFrameLength).Clear();
        }

        var absPulses = stackalloc int[iter * ShellCodecFrameLength];
        for (var i = 0; i < iter * ShellCodecFrameLength; i++)
        {
            absPulses[i] = Math.Abs((int)pulses[i]);
        }

        var sumPulses = stackalloc int[iter];
        var nRshifts = stackalloc int[iter];
        var absPtr = absPulses;
        var maxPulses = SilkTables.MaxPulsesTable;
        for (var i = 0; i < iter; i++)
        {
            nRshifts[i] = 0;
            while (true)
            {
                var scaleDown = CombineAndCheck(pulsesComb, absPtr, maxPulses[0], 8);
                scaleDown += CombineAndCheck(pulsesComb, pulsesComb, maxPulses[1], 4);
                scaleDown += CombineAndCheck(pulsesComb, pulsesComb, maxPulses[2], 2);
                scaleDown += CombineAndCheck(&sumPulses[i], pulsesComb, maxPulses[3], 1);
                if (scaleDown != 0)
                {
                    nRshifts[i]++;
                    for (var k = 0; k < ShellCodecFrameLength; k++)
                    {
                        absPtr[k] >>= 1;
                    }
                }
                else
                {
                    break;
                }
            }

            absPtr += ShellCodecFrameLength;
        }

        var minSumBitsQ5 = int.MaxValue;
        var rateLevelIndex = 0;
        const int bitsStride = SilkMaxPulses + 2;
        for (var k = 0; k < NRateLevels - 1; k++)
        {
            var nBitsBase = k * bitsStride;
            int sumBitsQ5 = SilkTables.RateLevelsBitsQ5[((signalType >> 1) * (NRateLevels - 1)) + k];
            for (var i = 0; i < iter; i++)
            {
                sumBitsQ5 += nRshifts[i] > 0
                    ? SilkTables.PulsesPerBlockBitsQ5[nBitsBase + SilkMaxPulses + 1]
                    : SilkTables.PulsesPerBlockBitsQ5[nBitsBase + sumPulses[i]];
            }

            if (sumBitsQ5 < minSumBitsQ5)
            {
                minSumBitsQ5 = sumBitsQ5;
                rateLevelIndex = k;
            }
        }

        enc.EncodeIcdf(rateLevelIndex, SilkTables.RateLevelsIcdf.AsSpan((signalType >> 1) * (NRateLevels - 1)), 8);

        var cdf = SilkTables.PulsesPerBlockIcdf.AsSpan(rateLevelIndex * bitsStride, bitsStride);
        var cdfLast = SilkTables.PulsesPerBlockIcdf.AsSpan((NRateLevels - 1) * bitsStride, bitsStride);
        for (var i = 0; i < iter; i++)
        {
            if (nRshifts[i] == 0)
            {
                enc.EncodeIcdf(sumPulses[i], cdf, 8);
            }
            else
            {
                enc.EncodeIcdf(SilkMaxPulses + 1, cdf, 8);
                for (var k = 0; k < nRshifts[i] - 1; k++)
                {
                    enc.EncodeIcdf(SilkMaxPulses + 1, cdfLast, 8);
                }

                enc.EncodeIcdf(sumPulses[i], cdfLast, 8);
            }
        }

        for (var i = 0; i < iter; i++)
        {
            if (sumPulses[i] > 0)
            {
                ShellEncoder(enc, &absPulses[i * ShellCodecFrameLength]);
            }
        }

        for (var i = 0; i < iter; i++)
        {
            if (nRshifts[i] > 0)
            {
                var pp = pulses + (i * ShellCodecFrameLength);
                var nLs = nRshifts[i] - 1;
                for (var k = 0; k < ShellCodecFrameLength; k++)
                {
                    int absQ = (sbyte)Math.Abs((int)pp[k]);
                    for (var j = nLs; j > 0; j--)
                    {
                        enc.EncodeIcdf((absQ >> j) & 1, SilkTables.LsbIcdf, 8);
                    }

                    enc.EncodeIcdf(absQ & 1, SilkTables.LsbIcdf, 8);
                }
            }
        }

        EncodeSigns(enc, pulses, frameLength, signalType, quantOffsetType, sumPulses);
    }

    // ---------------------------------------------------------------- Filters / resamplers

    /// <summary>silk_biquad_alt_stride1.</summary>
    public static void BiquadAltStride1(short* input, int* bQ28, int* aQ28, int* s, short* output, int len)
    {
        var a0L = (-aQ28[0]) & 0x00003FFF;
        var a0U = (-aQ28[0]) >> 14;
        var a1L = (-aQ28[1]) & 0x00003FFF;
        var a1U = (-aQ28[1]) >> 14;
        for (var k = 0; k < len; k++)
        {
            int inval = input[k];
            var out32Q14 = LSHIFT(SMLAWB(s[0], bQ28[0], inval), 2);
            s[0] = s[1] + RSHIFT_ROUND(SMULWB(out32Q14, a0L), 14);
            s[0] = SMLAWB(s[0], out32Q14, a0U);
            s[0] = SMLAWB(s[0], bQ28[1], inval);
            s[1] = RSHIFT_ROUND(SMULWB(out32Q14, a1L), 14);
            s[1] = SMLAWB(s[1], out32Q14, a1U);
            s[1] = SMLAWB(s[1], bQ28[2], inval);
            output[k] = (short)SAT16((out32Q14 + (1 << 14) - 1) >> 14);
        }
    }

    /// <summary>silk_biquad_alt_stride2_c.</summary>
    public static void BiquadAltStride2(short* input, int* bQ28, int* aQ28, int* s, short* output, int len)
    {
        var a0L = (-aQ28[0]) & 0x00003FFF;
        var a0U = (-aQ28[0]) >> 14;
        var a1L = (-aQ28[1]) & 0x00003FFF;
        var a1U = (-aQ28[1]) >> 14;
        for (var k = 0; k < len; k++)
        {
            var o0 = LSHIFT(SMLAWB(s[0], bQ28[0], input[2 * k]), 2);
            var o1 = LSHIFT(SMLAWB(s[2], bQ28[0], input[(2 * k) + 1]), 2);
            s[0] = s[1] + RSHIFT_ROUND(SMULWB(o0, a0L), 14);
            s[2] = s[3] + RSHIFT_ROUND(SMULWB(o1, a0L), 14);
            s[0] = SMLAWB(s[0], o0, a0U);
            s[2] = SMLAWB(s[2], o1, a0U);
            s[0] = SMLAWB(s[0], bQ28[1], input[2 * k]);
            s[2] = SMLAWB(s[2], bQ28[1], input[(2 * k) + 1]);
            s[1] = RSHIFT_ROUND(SMULWB(o0, a1L), 14);
            s[3] = RSHIFT_ROUND(SMULWB(o1, a1L), 14);
            s[1] = SMLAWB(s[1], o0, a1U);
            s[3] = SMLAWB(s[3], o1, a1U);
            s[1] = SMLAWB(s[1], bQ28[2], input[2 * k]);
            s[3] = SMLAWB(s[3], bQ28[2], input[(2 * k) + 1]);
            output[2 * k] = (short)SAT16((o0 + (1 << 14) - 1) >> 14);
            output[(2 * k) + 1] = (short)SAT16((o1 + (1 << 14) - 1) >> 14);
        }
    }

    /// <summary>silk_resampler_down2.</summary>
    public static void ResamplerDown2(int* s, short* output, short* input, int inLen)
    {
        const short down20 = 9872;
        const short down21 = 39809 - 65536;
        var len2 = inLen >> 1;
        for (var k = 0; k < len2; k++)
        {
            var in32 = LSHIFT(input[2 * k], 10);
            var y = in32 - s[0];
            var x = SMLAWB(y, y, down21);
            var out32 = s[0] + x;
            s[0] = in32 + x;
            in32 = LSHIFT(input[(2 * k) + 1], 10);
            y = in32 - s[1];
            x = SMULWB(y, down20);
            out32 += s[1];
            out32 += x;
            s[1] = in32 + x;
            output[k] = (short)SAT16(RSHIFT_ROUND(out32, 11));
        }
    }

    /// <summary>silk_resampler_down2_3. s holds ORDER_FIR (4) FIR taps followed by the 2 AR2 states.</summary>
    public static void ResamplerDown2_3(int* s, short* output, short* input, int inLen)
    {
        const int orderFir = 4;
        const int maxBatchSizeIn = 10 * 48;
        var coefs = SilkTables.Resampler2_3CoefsLq;
        var buf = stackalloc int[maxBatchSizeIn + orderFir];
        for (var i = 0; i < orderFir; i++)
        {
            buf[i] = s[i];
        }

        int nSamplesIn;
        var a0 = coefs[0];
        var a1 = coefs[1];
        var coef2 = coefs[2];
        var coef3 = coefs[3];
        var coef4 = coefs[4];
        var coef5 = coefs[5];
        while (true)
        {
            nSamplesIn = Math.Min(inLen, maxBatchSizeIn);
            var ar = s + orderFir;
            for (var k = 0; k < nSamplesIn; k++)
            {
                var out32 = ar[0] + (input[k] << 8);
                buf[orderFir + k] = out32;
                out32 <<= 2;
                ar[0] = SMLAWB(ar[1], out32, a0);
                ar[1] = SMULWB(out32, a1);
            }

            var bufPtr = buf;
            var counter = nSamplesIn;
            while (counter > 2)
            {
                var resQ6 = SMULWB(bufPtr[0], coef2);
                resQ6 = SMLAWB(resQ6, bufPtr[1], coef3);
                resQ6 = SMLAWB(resQ6, bufPtr[2], coef5);
                resQ6 = SMLAWB(resQ6, bufPtr[3], coef4);
                *output++ = (short)SAT16(RSHIFT_ROUND(resQ6, 6));
                resQ6 = SMULWB(bufPtr[1], coef4);
                resQ6 = SMLAWB(resQ6, bufPtr[2], coef5);
                resQ6 = SMLAWB(resQ6, bufPtr[3], coef3);
                resQ6 = SMLAWB(resQ6, bufPtr[4], coef2);
                *output++ = (short)SAT16(RSHIFT_ROUND(resQ6, 6));
                bufPtr += 3;
                counter -= 3;
            }

            input += nSamplesIn;
            inLen -= nSamplesIn;
            if (inLen > 0)
            {
                for (var i = 0; i < orderFir; i++)
                {
                    buf[i] = buf[nSamplesIn + i];
                }
            }
            else
            {
                break;
            }
        }

        for (var i = 0; i < orderFir; i++)
        {
            s[i] = buf[nSamplesIn + i];
        }
    }
}
