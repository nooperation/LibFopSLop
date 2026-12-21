// Port of libopus 1.6.1 silk/float/*.c analysis helpers (see docs/opus-upstream.md).
// Copyright (c) 2006-2011 Skype Limited.
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE-Opus.txt)

namespace LibFopSLop.Opus;

/// <summary>Floating-point SILK encoder DSP (silk/float). Operand types follow the C expressions exactly.</summary>
internal static unsafe class SilkEncoderFlp
{
    public const float Pi = 3.1415926536f;
    public const int MaxOrderLpc = 24;
    public const float MaxPredictionPowerGain = 1e4f;
    public const float FindLpcCondFac = 1e-5f;

    /// <summary>silk_float2int (float2int: round to nearest, ties to even).</summary>
    public static int Float2Int(float x) => (int)MathF.Round(x);

    public static float Sigmoid(float x) => (float)(1.0 / (1.0 + Math.Exp(-x)));

    /// <summary>silk_log2(double).</summary>
    public static float Log2(double x) => (float)(3.32192809488736 * Math.Log10(x));

    public static void Float2ShortArray(short* output, float* input, int length)
    {
        for (var k = length - 1; k >= 0; k--)
        {
            var v = Float2Int(input[k]);
            output[k] = (short)(v > short.MaxValue ? short.MaxValue : v < short.MinValue ? short.MinValue : v);
        }
    }

    public static void Short2FloatArray(float* output, short* input, int length)
    {
        for (var k = length - 1; k >= 0; k--)
        {
            output[k] = input[k];
        }
    }

    public static double Energy(float* data, int dataSize)
    {
        double result = 0;
        int i;
        for (i = 0; i < dataSize - 3; i += 4)
        {
            result += (data[i] * (double)data[i]) + (data[i + 1] * (double)data[i + 1]) + (data[i + 2] * (double)data[i + 2]) + (data[i + 3] * (double)data[i + 3]);
        }

        for (; i < dataSize; i++)
        {
            result += data[i] * (double)data[i];
        }

        return result;
    }

    public static double InnerProduct(float* data1, float* data2, int dataSize)
    {
        double result = 0;
        int i;
        for (i = 0; i < dataSize - 3; i += 4)
        {
            result += (data1[i] * (double)data2[i]) + (data1[i + 1] * (double)data2[i + 1]) + (data1[i + 2] * (double)data2[i + 2]) + (data1[i + 3] * (double)data2[i + 3]);
        }

        for (; i < dataSize; i++)
        {
            result += data1[i] * (double)data2[i];
        }

        return result;
    }

    public static void Autocorrelation(float* results, float* inputData, int inputDataSize, int correlationCount)
    {
        if (correlationCount > inputDataSize)
        {
            correlationCount = inputDataSize;
        }

        for (var i = 0; i < correlationCount; i++)
        {
            results[i] = (float)InnerProduct(inputData, inputData + i, inputDataSize - i);
        }
    }

    public static float Schur(float* reflCoef, float* autoCorr, int order)
    {
        var c = stackalloc double[(MaxOrderLpc + 1) * 2];
        var k = 0;
        do
        {
            c[k * 2] = c[(k * 2) + 1] = autoCorr[k];
        }
        while (++k <= order);
        for (k = 0; k < order; k++)
        {
            var c01 = c[1];
            var rcTmp = -c[(k + 1) * 2] / (c01 > 1e-9f ? c01 : 1e-9f);
            reflCoef[k] = (float)rcTmp;
            for (var n = 0; n < order - k; n++)
            {
                var ctmp1 = c[(n + k + 1) * 2];
                var ctmp2 = c[(n * 2) + 1];
                c[(n + k + 1) * 2] = ctmp1 + (ctmp2 * rcTmp);
                c[(n * 2) + 1] = ctmp2 + (ctmp1 * rcTmp);
            }
        }

        return (float)c[1];
    }

    public static void K2A(float* a, float* rc, int order)
    {
        for (var k = 0; k < order; k++)
        {
            var rck = rc[k];
            for (var n = 0; n < (k + 1) >> 1; n++)
            {
                var tmp1 = a[n];
                var tmp2 = a[k - n - 1];
                a[n] = tmp1 + (tmp2 * rck);
                a[k - n - 1] = tmp2 + (tmp1 * rck);
            }

            a[k] = -rck;
        }
    }

    public static void BwExpander(float* ar, int d, float chirp)
    {
        var cfac = chirp;
        for (var i = 0; i < d - 1; i++)
        {
            ar[i] *= cfac;
            cfac *= chirp;
        }

        ar[d - 1] *= cfac;
    }

    public static void ApplySineWindow(float* pxWin, float* px, int winType, int length)
    {
        var freq = Pi / (length + 1);
        var c = 2.0f - (freq * freq);
        float s0, s1;
        if (winType < 2)
        {
            s0 = 0.0f;
            s1 = freq;
        }
        else
        {
            s0 = 1.0f;
            s1 = 0.5f * c;
        }

        for (var k = 0; k < length; k += 4)
        {
            pxWin[k] = px[k] * 0.5f * (s0 + s1);
            pxWin[k + 1] = px[k + 1] * s1;
            s0 = (c * s1) - s0;
            pxWin[k + 2] = px[k + 2] * 0.5f * (s1 + s0);
            pxWin[k + 3] = px[k + 3] * s0;
            s1 = (c * s0) - s1;
        }
    }

    public static void InsertionSortDecreasing(float* a, int* idx, int l, int k)
    {
        int i, j;
        for (i = 0; i < k; i++)
        {
            idx[i] = i;
        }

        for (i = 1; i < k; i++)
        {
            var value = a[i];
            for (j = i - 1; j >= 0 && value > a[j]; j--)
            {
                a[j + 1] = a[j];
                idx[j + 1] = idx[j];
            }

            a[j + 1] = value;
            idx[j + 1] = i;
        }

        for (i = k; i < l; i++)
        {
            var value = a[i];
            if (value > a[k - 1])
            {
                for (j = k - 2; j >= 0 && value > a[j]; j--)
                {
                    a[j + 1] = a[j];
                    idx[j + 1] = idx[j];
                }

                a[j + 1] = value;
                idx[j + 1] = i;
            }
        }
    }

    public static void ScaleCopyVector(float* dataOut, float* dataIn, float gain, int dataSize)
    {
        for (var i = 0; i < dataSize; i++)
        {
            dataOut[i] = gain * dataIn[i];
        }
    }

    public static void ScaleVector(float* data1, float gain, int dataSize)
    {
        for (var i = 0; i < dataSize; i++)
        {
            data1[i] *= gain;
        }
    }

    /// <summary>silk_LPC_analysis_filter_FLP (orders 6, 8, 10, 12, 16; sums evaluated left to right like the unrolled C).</summary>
    public static void LpcAnalysisFilter(float* rLpc, float* predCoef, float* s, int length, int order)
    {
        for (var ix = order; ix < length; ix++)
        {
            var sPtr = s + ix - 1;
            var lpcPred = sPtr[0] * predCoef[0];
            for (var j = 1; j < order; j++)
            {
                lpcPred += sPtr[-j] * predCoef[j];
            }

            rLpc[ix] = sPtr[1] - lpcPred;
        }

        new Span<float>(rLpc, order).Clear();
    }

    public static void WarpedAutocorrelation(float* corr, float* input, float warping, int length, int order)
    {
        var state = stackalloc double[SilkEncoder.MaxShapeLpcOrder + 1];
        var c = stackalloc double[SilkEncoder.MaxShapeLpcOrder + 1];
        new Span<double>(state, SilkEncoder.MaxShapeLpcOrder + 1).Clear();
        new Span<double>(c, SilkEncoder.MaxShapeLpcOrder + 1).Clear();
        for (var n = 0; n < length; n++)
        {
            double tmp1 = input[n];
            for (var i = 0; i < order; i += 2)
            {
                var tmp2 = state[i] + (warping * state[i + 1]) - (warping * tmp1);
                state[i] = tmp1;
                c[i] += state[0] * tmp1;
                tmp1 = state[i + 1] + (warping * state[i + 2]) - (warping * tmp2);
                state[i + 1] = tmp2;
                c[i + 1] += state[0] * tmp2;
            }

            state[order] = tmp1;
            c[order] += state[0] * tmp1;
        }

        for (var i = 0; i < order + 1; i++)
        {
            corr[i] = (float)c[i];
        }
    }

    public static float BurgModified(float* a, float* x, float minInvGain, int subfrLength, int nbSubfr, int d)
    {
        var cFirstRow = stackalloc double[MaxOrderLpc];
        var cLastRow = stackalloc double[MaxOrderLpc];
        var caf = stackalloc double[MaxOrderLpc + 1];
        var cab = stackalloc double[MaxOrderLpc + 1];
        var af = stackalloc double[MaxOrderLpc];
        var c0 = Energy(x, nbSubfr * subfrLength);
        new Span<double>(cFirstRow, MaxOrderLpc).Clear();
        for (var s = 0; s < nbSubfr; s++)
        {
            var xPtr = x + (s * subfrLength);
            for (var n = 1; n < d + 1; n++)
            {
                cFirstRow[n - 1] += InnerProduct(xPtr, xPtr + n, subfrLength - n);
            }
        }

        new Span<double>(cFirstRow, MaxOrderLpc).CopyTo(new Span<double>(cLastRow, MaxOrderLpc));
        cab[0] = caf[0] = c0 + (FindLpcCondFac * c0) + 1e-9f;
        double invGain = 1.0f;
        var reachedMaxGain = false;
        double tmp1, tmp2, atmp;
        for (var n = 0; n < d; n++)
        {
            for (var s = 0; s < nbSubfr; s++)
            {
                var xPtr = x + (s * subfrLength);
                tmp1 = xPtr[n];
                tmp2 = xPtr[subfrLength - n - 1];
                for (var k = 0; k < n; k++)
                {
                    cFirstRow[k] -= xPtr[n] * xPtr[n - k - 1];
                    cLastRow[k] -= xPtr[subfrLength - n - 1] * xPtr[subfrLength - n + k];
                    atmp = af[k];
                    tmp1 += xPtr[n - k - 1] * atmp;
                    tmp2 += xPtr[subfrLength - n + k] * atmp;
                }

                for (var k = 0; k <= n; k++)
                {
                    caf[k] -= tmp1 * xPtr[n - k];
                    cab[k] -= tmp2 * xPtr[subfrLength - n + k - 1];
                }
            }

            tmp1 = cFirstRow[n];
            tmp2 = cLastRow[n];
            for (var k = 0; k < n; k++)
            {
                atmp = af[k];
                tmp1 += cLastRow[n - k - 1] * atmp;
                tmp2 += cFirstRow[n - k - 1] * atmp;
            }

            caf[n + 1] = tmp1;
            cab[n + 1] = tmp2;
            var num = cab[n + 1];
            var nrgB = cab[0];
            var nrgF = caf[0];
            for (var k = 0; k < n; k++)
            {
                atmp = af[k];
                num += cab[n - k] * atmp;
                nrgB += cab[k + 1] * atmp;
                nrgF += caf[k + 1] * atmp;
            }

            var rc = -2.0 * num / (nrgF + nrgB);
            tmp1 = invGain * (1.0 - (rc * rc));
            if (tmp1 <= minInvGain)
            {
                rc = Math.Sqrt(1.0 - (minInvGain / invGain));
                if (num > 0)
                {
                    rc = -rc;
                }

                invGain = minInvGain;
                reachedMaxGain = true;
            }
            else
            {
                invGain = tmp1;
            }

            for (var k = 0; k < (n + 1) >> 1; k++)
            {
                tmp1 = af[k];
                tmp2 = af[n - k - 1];
                af[k] = tmp1 + (rc * tmp2);
                af[n - k - 1] = tmp2 + (rc * tmp1);
            }

            af[n] = rc;
            if (reachedMaxGain)
            {
                for (var k = n + 1; k < d; k++)
                {
                    af[k] = 0.0;
                }

                break;
            }

            for (var k = 0; k <= n + 1; k++)
            {
                tmp1 = caf[k];
                caf[k] += rc * cab[n - k + 1];
                cab[n - k + 1] += rc * tmp1;
            }
        }

        double nrgFOut;
        if (reachedMaxGain)
        {
            for (var k = 0; k < d; k++)
            {
                a[k] = (float)-af[k];
            }

            for (var s = 0; s < nbSubfr; s++)
            {
                c0 -= Energy(x + (s * subfrLength), d);
            }

            nrgFOut = c0 * invGain;
        }
        else
        {
            nrgFOut = caf[0];
            tmp1 = 1.0;
            for (var k = 0; k < d; k++)
            {
                atmp = af[k];
                nrgFOut += caf[k + 1] * atmp;
                tmp1 += atmp * atmp;
                a[k] = (float)-atmp;
            }

            nrgFOut -= FindLpcCondFac * c0 * tmp1;
        }

        return (float)nrgFOut;
    }

    public static void CorrVector(float* x, float* t, int l, int order, float* xt)
    {
        var ptr1 = x + order - 1;
        for (var lag = 0; lag < order; lag++)
        {
            xt[lag] = (float)InnerProduct(ptr1, t, l);
            ptr1--;
        }
    }

    public static void CorrMatrix(float* x, int l, int order, float* xx)
    {
        var ptr1 = x + order - 1;
        var energy = Energy(ptr1, l);
        xx[0] = (float)energy;
        for (var j = 1; j < order; j++)
        {
            energy += (ptr1[-j] * ptr1[-j]) - (ptr1[l - j] * ptr1[l - j]);
            xx[(j * order) + j] = (float)energy;
        }

        var ptr2 = x + order - 2;
        for (var lag = 1; lag < order; lag++)
        {
            energy = InnerProduct(ptr1, ptr2, l);
            xx[lag * order] = (float)energy;
            xx[lag] = (float)energy;
            for (var j = 1; j < order - lag; j++)
            {
                energy += (ptr1[-j] * ptr2[-j]) - (ptr1[l - j] * ptr2[l - j]);
                xx[((lag + j) * order) + j] = (float)energy;
                xx[(j * order) + lag + j] = (float)energy;
            }

            ptr2--;
        }
    }

    public static void ResidualEnergy(float* nrgs, float* x, float* a0, float* a1, float* gains, int subfrLength, int nbSubfr, int lpcOrder)
    {
        var lpcRes = stackalloc float[(SilkEncoder.MaxFrameLength + (SilkEncoder.MaxNbSubfr * SilkEncoder.MaxLpcOrder)) / 2];
        var lpcResPtr = lpcRes + lpcOrder;
        var shift = lpcOrder + subfrLength;
        LpcAnalysisFilter(lpcRes, a0, x, 2 * shift, lpcOrder);
        nrgs[0] = (float)(gains[0] * gains[0] * Energy(lpcResPtr, subfrLength));
        nrgs[1] = (float)(gains[1] * gains[1] * Energy(lpcResPtr + shift, subfrLength));
        if (nbSubfr == SilkEncoder.MaxNbSubfr)
        {
            LpcAnalysisFilter(lpcRes, a1, x + (2 * shift), 2 * shift, lpcOrder);
            nrgs[2] = (float)(gains[2] * gains[2] * Energy(lpcResPtr, subfrLength));
            nrgs[3] = (float)(gains[3] * gains[3] * Energy(lpcResPtr + shift, subfrLength));
        }
    }

    public static void LtpAnalysisFilter(float* ltpRes, float* x, float* b, int* pitchL, float* invGains, int subfrLength, int nbSubfr, int preLength)
    {
        var btmp = stackalloc float[SilkEncoder.LtpOrder];
        var xPtr = x;
        var ltpResPtr = ltpRes;
        for (var k = 0; k < nbSubfr; k++)
        {
            var xLagPtr = xPtr - pitchL[k];
            var invGain = invGains[k];
            for (var i = 0; i < SilkEncoder.LtpOrder; i++)
            {
                btmp[i] = b[(k * SilkEncoder.LtpOrder) + i];
            }

            for (var i = 0; i < subfrLength + preLength; i++)
            {
                ltpResPtr[i] = xPtr[i];
                for (var j = 0; j < SilkEncoder.LtpOrder; j++)
                {
                    ltpResPtr[i] -= btmp[j] * xLagPtr[(SilkEncoder.LtpOrder / 2) - j];
                }

                ltpResPtr[i] *= invGain;
                xLagPtr++;
            }

            ltpResPtr += subfrLength + preLength;
            xPtr += subfrLength;
        }
    }

    public static void FindLtp(float* xx, float* xX, float* rPtr, int* lag, int subfrLength, int nbSubfr)
    {
        var xXPtr = xX;
        var xxPtr = xx;
        const int o = SilkEncoder.LtpOrder;
        for (var k = 0; k < nbSubfr; k++)
        {
            var lagPtr = rPtr - (lag[k] + (o / 2));
            CorrMatrix(lagPtr, subfrLength, o, xxPtr);
            CorrVector(lagPtr, rPtr, subfrLength, o, xXPtr);
            var xxe = (float)Energy(rPtr, subfrLength + o);
            var bound = (0.03f * 0.5f * (xxPtr[0] + xxPtr[24])) + 1.0f;
            var temp = 1.0f / (xxe > bound ? xxe : bound);
            ScaleVector(xxPtr, temp, o * o);
            ScaleVector(xXPtr, temp, o);
            rPtr += subfrLength;
            xxPtr += o * o;
            xXPtr += o;
        }
    }

    public static void A2NlsfFlp(short* nlsfQ15, float* pAr, int lpcOrder)
    {
        var aFixQ16 = stackalloc int[SilkEncoder.MaxLpcOrder];
        for (var i = 0; i < lpcOrder; i++)
        {
            aFixQ16[i] = Float2Int(pAr[i] * 65536.0f);
        }

        SilkEncoderDsp.A2Nlsf(nlsfQ15, aFixQ16, lpcOrder);
    }

    public static void Nlsf2AFlp(float* pAr, short* nlsfQ15, int lpcOrder)
    {
        Span<short> aFixQ12 = stackalloc short[SilkEncoder.MaxLpcOrder];
        SilkDsp.Nlsf2A(aFixQ12, new ReadOnlySpan<short>(nlsfQ15, lpcOrder), lpcOrder);
        for (var i = 0; i < lpcOrder; i++)
        {
            pAr[i] = aFixQ12[i] * (1.0f / 4096.0f);
        }
    }
}
