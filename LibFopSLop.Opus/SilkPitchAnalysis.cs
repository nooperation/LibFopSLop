// Port of libopus 1.6.1 silk/float/pitch_analysis_core_FLP.c and silk/pitch_est_defines.h (see docs/opus-upstream.md).
// Copyright (c) 2006-2011 Skype Limited.
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE-Opus.txt)

namespace LibFopSLop.Opus;

/// <summary>silk_pitch_analysis_core_FLP. Operand types follow the C expressions exactly.</summary>
internal static unsafe class SilkPitchAnalysis
{
    public const int PeMaxNbSubfr = 4;
    private const int PeSubfrLengthMs = 5;
    private const int PeLtpMemLengthMs = 20;
    private const int PeMaxFrameLengthMs = PeLtpMemLengthMs + (PeMaxNbSubfr * PeSubfrLengthMs);
    private const int PeMaxLagMs = 18;
    private const int PeMinLagMs = 2;
    private const int PeMaxLag = PeMaxLagMs * 16;
    private const int PeDSrchLength = 24;
    private const int PeNbStage3Lags = 5;
    private const int PeNbCbksStage2 = 3;
    private const int PeNbCbksStage2Ext = 11;
    private const int PeNbCbksStage3Max = 34;
    private const int PeNbCbksStage3_10Ms = 12;
    private const int PeNbCbksStage2_10Ms = 3;
    private const float PeShortlagBias = 0.2f;
    private const float PePrevlagBias = 0.2f;
    private const float PeFlatcontourBias = 0.05f;
    private const int SilkPeMinComplex = 0;
    private const int ScratchSize = 22;
    private const int CStride = (PeMaxLag >> 1) + 5;

    /// <summary>Returns 0 for voiced, 1 for unvoiced.</summary>
    public static int Analyze(float* frame, int* pitchOut, short* lagIndex, sbyte* contourIndex, float* ltpCorr, int prevLag,
        float searchThres1, float searchThres2, int fsKhz, int complexity, int nbSubfr)
    {
        var frame8kHz = stackalloc float[PeMaxFrameLengthMs * 8];
        var frame4kHz = stackalloc float[PeMaxFrameLengthMs * 4];
        var frame8Fix = stackalloc short[PeMaxFrameLengthMs * 8];
        var frame4Fix = stackalloc short[PeMaxFrameLengthMs * 4];
        var filtState = stackalloc int[6];
        var c = stackalloc float[PeMaxNbSubfr * CStride];
        var xcorr = stackalloc float[(PeMaxLagMs * 4) - (PeMinLagMs * 4) + 1];
        var cc = stackalloc float[PeNbCbksStage2Ext];
        var dSrch = stackalloc int[PeDSrchLength];
        var dComp = stackalloc short[CStride];
        var energiesSt3 = stackalloc float[PeMaxNbSubfr * PeNbCbksStage3Max * PeNbStage3Lags];
        var crossCorrSt3 = stackalloc float[PeMaxNbSubfr * PeNbCbksStage3Max * PeNbStage3Lags];
        int i, k, d, j;
        float* targetPtr;
        float* basisPtr;
        double crossCorr, normalizer, energy, energyTmp;

        var frameLength = (PeLtpMemLengthMs + (nbSubfr * PeSubfrLengthMs)) * fsKhz;
        var frameLength4kHz = (PeLtpMemLengthMs + (nbSubfr * PeSubfrLengthMs)) * 4;
        var frameLength8kHz = (PeLtpMemLengthMs + (nbSubfr * PeSubfrLengthMs)) * 8;
        var sfLength = PeSubfrLengthMs * fsKhz;
        var sfLength4kHz = PeSubfrLengthMs * 4;
        var sfLength8kHz = PeSubfrLengthMs * 8;
        var minLag = PeMinLagMs * fsKhz;
        var minLag4kHz = PeMinLagMs * 4;
        var minLag8kHz = PeMinLagMs * 8;
        var maxLag = (PeMaxLagMs * fsKhz) - 1;
        var maxLag4kHz = PeMaxLagMs * 4;
        var maxLag8kHz = (PeMaxLagMs * 8) - 1;

        if (fsKhz == 16)
        {
            var frame16Fix = stackalloc short[16 * PeMaxFrameLengthMs];
            SilkEncoderFlp.Float2ShortArray(frame16Fix, frame, frameLength);
            filtState[0] = 0;
            filtState[1] = 0;
            SilkEncoderDsp.ResamplerDown2(filtState, frame8Fix, frame16Fix, frameLength);
            SilkEncoderFlp.Short2FloatArray(frame8kHz, frame8Fix, frameLength8kHz);
        }
        else if (fsKhz == 12)
        {
            var frame12Fix = stackalloc short[12 * PeMaxFrameLengthMs];
            SilkEncoderFlp.Float2ShortArray(frame12Fix, frame, frameLength);
            for (i = 0; i < 6; i++)
            {
                filtState[i] = 0;
            }

            SilkEncoderDsp.ResamplerDown2_3(filtState, frame8Fix, frame12Fix, frameLength);
            SilkEncoderFlp.Short2FloatArray(frame8kHz, frame8Fix, frameLength8kHz);
        }
        else
        {
            SilkEncoderFlp.Float2ShortArray(frame8Fix, frame, frameLength8kHz);
        }

        filtState[0] = 0;
        filtState[1] = 0;
        SilkEncoderDsp.ResamplerDown2(filtState, frame4Fix, frame8Fix, frameLength8kHz);
        SilkEncoderFlp.Short2FloatArray(frame4kHz, frame4Fix, frameLength4kHz);

        for (i = frameLength4kHz - 1; i > 0; i--)
        {
            frame4kHz[i] = (short)SilkMath.SAT16((int)frame4kHz[i] + (int)frame4kHz[i - 1]);
        }

        new Span<float>(c, nbSubfr * CStride).Clear();
        targetPtr = frame4kHz + (sfLength4kHz << 2);
        for (k = 0; k < nbSubfr >> 1; k++)
        {
            basisPtr = targetPtr - minLag4kHz;
            Pitch.PitchXcorr(targetPtr, targetPtr - maxLag4kHz, xcorr, sfLength8kHz, maxLag4kHz - minLag4kHz + 1);
            crossCorr = xcorr[maxLag4kHz - minLag4kHz];
            normalizer = SilkEncoderFlp.Energy(targetPtr, sfLength8kHz) + SilkEncoderFlp.Energy(basisPtr, sfLength8kHz) + (sfLength8kHz * 4000.0f);
            c[minLag4kHz] += (float)(2 * crossCorr / normalizer);
            for (d = minLag4kHz + 1; d <= maxLag4kHz; d++)
            {
                basisPtr--;
                crossCorr = xcorr[maxLag4kHz - d];
                normalizer += (basisPtr[0] * (double)basisPtr[0]) - (basisPtr[sfLength8kHz] * (double)basisPtr[sfLength8kHz]);
                c[d] += (float)(2 * crossCorr / normalizer);
            }

            targetPtr += sfLength8kHz;
        }

        for (i = maxLag4kHz; i >= minLag4kHz; i--)
        {
            c[i] -= c[i] * i / 4096.0f;
        }

        var lengthDSrch = 4 + (2 * complexity);
        SilkEncoderFlp.InsertionSortDecreasing(c + minLag4kHz, dSrch, maxLag4kHz - minLag4kHz + 1, lengthDSrch);

        var cmax = c[minLag4kHz];
        if (cmax < 0.2f)
        {
            new Span<int>(pitchOut, nbSubfr).Clear();
            *ltpCorr = 0.0f;
            *lagIndex = 0;
            *contourIndex = 0;
            return 1;
        }

        var threshold = searchThres1 * cmax;
        for (i = 0; i < lengthDSrch; i++)
        {
            if (c[minLag4kHz + i] > threshold)
            {
                dSrch[i] = SilkMath.LSHIFT(dSrch[i] + minLag4kHz, 1);
            }
            else
            {
                lengthDSrch = i;
                break;
            }
        }

        for (i = minLag8kHz - 5; i < maxLag8kHz + 5; i++)
        {
            dComp[i] = 0;
        }

        for (i = 0; i < lengthDSrch; i++)
        {
            dComp[dSrch[i]] = 1;
        }

        for (i = maxLag8kHz + 3; i >= minLag8kHz; i--)
        {
            dComp[i] += (short)(dComp[i - 1] + dComp[i - 2]);
        }

        lengthDSrch = 0;
        for (i = minLag8kHz; i < maxLag8kHz + 1; i++)
        {
            if (dComp[i + 1] > 0)
            {
                dSrch[lengthDSrch] = i;
                lengthDSrch++;
            }
        }

        for (i = maxLag8kHz + 3; i >= minLag8kHz; i--)
        {
            dComp[i] += (short)(dComp[i - 1] + dComp[i - 2] + dComp[i - 3]);
        }

        var lengthDComp = 0;
        for (i = minLag8kHz; i < maxLag8kHz + 4; i++)
        {
            if (dComp[i] > 0)
            {
                dComp[lengthDComp] = (short)(i - 2);
                lengthDComp++;
            }
        }

        new Span<float>(c, PeMaxNbSubfr * CStride).Clear();
        targetPtr = fsKhz == 8 ? frame + (PeLtpMemLengthMs * 8) : frame8kHz + (PeLtpMemLengthMs * 8);
        for (k = 0; k < nbSubfr; k++)
        {
            energyTmp = SilkEncoderFlp.Energy(targetPtr, sfLength8kHz) + 1.0;
            for (j = 0; j < lengthDComp; j++)
            {
                d = dComp[j];
                basisPtr = targetPtr - d;
                crossCorr = SilkEncoderFlp.InnerProduct(basisPtr, targetPtr, sfLength8kHz);
                if (crossCorr > 0.0f)
                {
                    energy = SilkEncoderFlp.Energy(basisPtr, sfLength8kHz);
                    c[(k * CStride) + d] = (float)(2 * crossCorr / (energy + energyTmp));
                }
                else
                {
                    c[(k * CStride) + d] = 0.0f;
                }
            }

            targetPtr += sfLength8kHz;
        }

        var ccmax = 0.0f;
        var ccmaxB = -1000.0f;
        var cbimax = 0;
        var lag = -1;
        float prevLagLog2;
        if (prevLag > 0)
        {
            if (fsKhz == 12)
            {
                prevLag = SilkMath.LSHIFT(prevLag, 1) / 3;
            }
            else if (fsKhz == 16)
            {
                prevLag >>= 1;
            }

            prevLagLog2 = SilkEncoderFlp.Log2((float)prevLag);
        }
        else
        {
            prevLagLog2 = 0;
        }

        int cbkSize, nbCbkSearch;
        sbyte[] lagCb;
        if (nbSubfr == PeMaxNbSubfr)
        {
            cbkSize = PeNbCbksStage2Ext;
            lagCb = SilkTables.CbLagsStage2;
            nbCbkSearch = fsKhz == 8 && complexity > SilkPeMinComplex ? PeNbCbksStage2Ext : PeNbCbksStage2;
        }
        else
        {
            cbkSize = PeNbCbksStage2_10Ms;
            lagCb = SilkTables.CbLagsStage2_10Ms;
            nbCbkSearch = PeNbCbksStage2_10Ms;
        }

        for (k = 0; k < lengthDSrch; k++)
        {
            d = dSrch[k];
            for (j = 0; j < nbCbkSearch; j++)
            {
                cc[j] = 0.0f;
                for (i = 0; i < nbSubfr; i++)
                {
                    cc[j] += c[(i * CStride) + d + lagCb[(i * cbkSize) + j]];
                }
            }

            var ccmaxNew = -1000.0f;
            var cbimaxNew = 0;
            for (i = 0; i < nbCbkSearch; i++)
            {
                if (cc[i] > ccmaxNew)
                {
                    ccmaxNew = cc[i];
                    cbimaxNew = i;
                }
            }

            var lagLog2 = SilkEncoderFlp.Log2((float)d);
            var ccmaxNewB = ccmaxNew - (PeShortlagBias * nbSubfr * lagLog2);
            if (prevLag > 0)
            {
                var deltaLagLog2Sqr = lagLog2 - prevLagLog2;
                deltaLagLog2Sqr *= deltaLagLog2Sqr;
                ccmaxNewB -= PePrevlagBias * nbSubfr * (*ltpCorr) * deltaLagLog2Sqr / (deltaLagLog2Sqr + 0.5f);
            }

            if (ccmaxNewB > ccmaxB && ccmaxNew > nbSubfr * searchThres2)
            {
                ccmaxB = ccmaxNewB;
                ccmax = ccmaxNew;
                lag = d;
                cbimax = cbimaxNew;
            }
        }

        if (lag == -1)
        {
            new Span<int>(pitchOut, PeMaxNbSubfr).Clear();
            *ltpCorr = 0.0f;
            *lagIndex = 0;
            *contourIndex = 0;
            return 1;
        }

        *ltpCorr = ccmax / nbSubfr;

        if (fsKhz > 8)
        {
            lag = fsKhz == 12 ? SilkMath.RSHIFT_ROUND(SilkMath.SMULBB(lag, 3), 1) : SilkMath.LSHIFT(lag, 1);
            lag = SilkMath.LIMIT(lag, minLag, maxLag);
            var startLag = Math.Max(lag - 2, minLag);
            var endLag = Math.Min(lag + 2, maxLag);
            var lagNew = lag;
            cbimax = 0;
            ccmax = -1000.0f;

            CalcCorrSt3(crossCorrSt3, frame, startLag, sfLength, nbSubfr, complexity);
            CalcEnergySt3(energiesSt3, frame, startLag, sfLength, nbSubfr, complexity);

            var lagCounter = 0;
            var contourBias = PeFlatcontourBias / lag;
            if (nbSubfr == PeMaxNbSubfr)
            {
                nbCbkSearch = SilkTables.NbCbkSearchsStage3[complexity];
                cbkSize = PeNbCbksStage3Max;
                lagCb = SilkTables.CbLagsStage3;
            }
            else
            {
                nbCbkSearch = PeNbCbksStage3_10Ms;
                cbkSize = PeNbCbksStage3_10Ms;
                lagCb = SilkTables.CbLagsStage3_10Ms;
            }

            targetPtr = frame + (PeLtpMemLengthMs * fsKhz);
            energyTmp = SilkEncoderFlp.Energy(targetPtr, nbSubfr * sfLength) + 1.0;
            for (d = startLag; d <= endLag; d++)
            {
                for (j = 0; j < nbCbkSearch; j++)
                {
                    crossCorr = 0.0;
                    energy = energyTmp;
                    for (k = 0; k < nbSubfr; k++)
                    {
                        var idx = (((k * PeNbCbksStage3Max) + j) * PeNbStage3Lags) + lagCounter;
                        crossCorr += crossCorrSt3[idx];
                        energy += energiesSt3[idx];
                    }

                    float ccmaxNew;
                    if (crossCorr > 0.0)
                    {
                        ccmaxNew = (float)(2 * crossCorr / energy);
                        ccmaxNew *= 1.0f - (contourBias * j);
                    }
                    else
                    {
                        ccmaxNew = 0.0f;
                    }

                    if (ccmaxNew > ccmax && d + SilkTables.CbLagsStage3[j] <= maxLag)
                    {
                        ccmax = ccmaxNew;
                        lagNew = d;
                        cbimax = j;
                    }
                }

                lagCounter++;
            }

            for (k = 0; k < nbSubfr; k++)
            {
                pitchOut[k] = lagNew + lagCb[(k * cbkSize) + cbimax];
                pitchOut[k] = SilkMath.LIMIT(pitchOut[k], minLag, PeMaxLagMs * fsKhz);
            }

            *lagIndex = (short)(lagNew - minLag);
            *contourIndex = (sbyte)cbimax;
        }
        else
        {
            for (k = 0; k < nbSubfr; k++)
            {
                pitchOut[k] = lag + lagCb[(k * cbkSize) + cbimax];
                pitchOut[k] = SilkMath.LIMIT(pitchOut[k], minLag8kHz, PeMaxLagMs * 8);
            }

            *lagIndex = (short)(lag - minLag8kHz);
            *contourIndex = (sbyte)cbimax;
        }

        return 0;
    }

    private static void Stage3Tables(int nbSubfr, int complexity, out sbyte[] lagRange, out int lagRangeBase, out sbyte[] lagCb, out int nbCbkSearch, out int cbkSize)
    {
        if (nbSubfr == PeMaxNbSubfr)
        {
            lagRange = SilkTables.LagRangeStage3;
            lagRangeBase = complexity * PeMaxNbSubfr * 2;
            lagCb = SilkTables.CbLagsStage3;
            nbCbkSearch = SilkTables.NbCbkSearchsStage3[complexity];
            cbkSize = PeNbCbksStage3Max;
        }
        else
        {
            lagRange = SilkTables.LagRangeStage3_10Ms;
            lagRangeBase = 0;
            lagCb = SilkTables.CbLagsStage3_10Ms;
            nbCbkSearch = PeNbCbksStage3_10Ms;
            cbkSize = PeNbCbksStage3_10Ms;
        }
    }

    private static void CalcCorrSt3(float* crossCorrSt3, float* frame, int startLag, int sfLength, int nbSubfr, int complexity)
    {
        var scratchMem = stackalloc float[ScratchSize];
        var xcorr = stackalloc float[ScratchSize];
        Stage3Tables(nbSubfr, complexity, out var lagRange, out var lrBase, out var lagCb, out var nbCbkSearch, out var cbkSize);
        var targetPtr = frame + (sfLength << 2);
        for (var k = 0; k < nbSubfr; k++)
        {
            var lagCounter = 0;
            int lagLow = lagRange[lrBase + (k * 2)];
            int lagHigh = lagRange[lrBase + (k * 2) + 1];
            Pitch.PitchXcorr(targetPtr, targetPtr - startLag - lagHigh, xcorr, sfLength, lagHigh - lagLow + 1);
            for (var j = lagLow; j <= lagHigh; j++)
            {
                scratchMem[lagCounter] = xcorr[lagHigh - j];
                lagCounter++;
            }

            var delta = lagLow;
            for (var i = 0; i < nbCbkSearch; i++)
            {
                var idx = lagCb[(k * cbkSize) + i] - delta;
                for (var j = 0; j < PeNbStage3Lags; j++)
                {
                    crossCorrSt3[(((k * PeNbCbksStage3Max) + i) * PeNbStage3Lags) + j] = scratchMem[idx + j];
                }
            }

            targetPtr += sfLength;
        }
    }

    private static void CalcEnergySt3(float* energiesSt3, float* frame, int startLag, int sfLength, int nbSubfr, int complexity)
    {
        var scratchMem = stackalloc float[ScratchSize];
        Stage3Tables(nbSubfr, complexity, out var lagRange, out var lrBase, out var lagCb, out var nbCbkSearch, out var cbkSize);
        var targetPtr = frame + (sfLength << 2);
        for (var k = 0; k < nbSubfr; k++)
        {
            var lagCounter = 0;
            int lagLow = lagRange[lrBase + (k * 2)];
            int lagHigh = lagRange[lrBase + (k * 2) + 1];
            var basisPtr = targetPtr - (startLag + lagLow);
            var energy = SilkEncoderFlp.Energy(basisPtr, sfLength) + 1e-3;
            scratchMem[lagCounter] = (float)energy;
            lagCounter++;
            var lagDiff = lagHigh - lagLow + 1;
            for (var i = 1; i < lagDiff; i++)
            {
                energy -= basisPtr[sfLength - i] * (double)basisPtr[sfLength - i];
                energy += basisPtr[-i] * (double)basisPtr[-i];
                scratchMem[lagCounter] = (float)energy;
                lagCounter++;
            }

            var delta = lagLow;
            for (var i = 0; i < nbCbkSearch; i++)
            {
                var idx = lagCb[(k * cbkSize) + i] - delta;
                for (var j = 0; j < PeNbStage3Lags; j++)
                {
                    energiesSt3[(((k * PeNbCbksStage3Max) + i) * PeNbStage3Lags) + j] = scratchMem[idx + j];
                }
            }

            targetPtr += sfLength;
        }
    }
}
