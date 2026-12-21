// Port of libopus 1.6.1 celt/quant_bands.c (decoder) and celt/laplace.c (see docs/opus-upstream.md).
// Copyright (c) 2007-2008 CSIRO, 2007-2009 Xiph.Org Foundation.
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE-Opus.txt)

namespace LibFopSLop.Opus;

internal static partial class CeltEnergy
{
    /// <summary>Mean energy in each band quantized in Q4 and converted back to float.</summary>
    public static readonly float[] EMeans =
    [
        6.437500f, 6.250000f, 5.750000f, 5.312500f, 5.062500f,
        4.812500f, 4.500000f, 4.375000f, 4.875000f, 4.687500f,
        4.562500f, 4.437500f, 4.875000f, 4.625000f, 4.312500f,
        4.500000f, 4.375000f, 4.625000f, 4.750000f, 4.437500f,
        3.750000f, 3.750000f, 3.750000f, 3.750000f, 3.750000f,
    ];

    internal static readonly float[] PredCoef = [(float)(29440 / 32768.0), (float)(26112 / 32768.0), (float)(21248 / 32768.0), (float)(16384 / 32768.0)];
    internal static readonly float[] BetaCoef = [(float)(30147 / 32768.0), (float)(22282 / 32768.0), (float)(12124 / 32768.0), (float)(6554 / 32768.0)];
    internal const float BetaIntra = (float)(4915 / 32768.0);

    /// <summary>e_prob_model[LM][intra][42]: Laplace probability of 0 and decay, Q8, per band pair.</summary>
    internal static readonly byte[] EProbModel =
    [
        72, 127, 65, 129, 66, 128, 65, 128, 64, 128, 62, 128, 64, 128,
        64, 128, 92, 78, 92, 79, 92, 78, 90, 79, 116, 41, 115, 40,
        114, 40, 132, 26, 132, 26, 145, 17, 161, 12, 176, 10, 177, 11,
        24, 179, 48, 138, 54, 135, 54, 132, 53, 134, 56, 133, 55, 132,
        55, 132, 61, 114, 70, 96, 74, 88, 75, 88, 87, 74, 89, 66,
        91, 67, 100, 59, 108, 50, 120, 40, 122, 37, 97, 43, 78, 50,
        83, 78, 84, 81, 88, 75, 86, 74, 87, 71, 90, 73, 93, 74,
        93, 74, 109, 40, 114, 36, 117, 34, 117, 34, 143, 17, 145, 18,
        146, 19, 162, 12, 165, 10, 178, 7, 189, 6, 190, 8, 177, 9,
        23, 178, 54, 115, 63, 102, 66, 98, 69, 99, 74, 89, 71, 91,
        73, 91, 78, 89, 86, 80, 92, 66, 93, 64, 102, 59, 103, 60,
        104, 60, 117, 52, 123, 44, 138, 35, 133, 31, 97, 38, 77, 45,
        61, 90, 93, 60, 105, 42, 107, 41, 110, 45, 116, 38, 113, 38,
        112, 38, 124, 26, 132, 27, 136, 19, 140, 20, 155, 14, 159, 16,
        158, 18, 170, 13, 177, 10, 187, 8, 192, 6, 175, 9, 159, 10,
        21, 178, 59, 110, 71, 86, 75, 85, 84, 83, 91, 66, 88, 73,
        87, 72, 92, 75, 98, 72, 105, 58, 107, 54, 115, 52, 114, 55,
        112, 56, 129, 51, 132, 40, 150, 33, 140, 29, 98, 35, 77, 42,
        42, 121, 96, 66, 108, 43, 111, 40, 117, 44, 123, 32, 120, 36,
        119, 33, 127, 33, 134, 34, 139, 21, 147, 23, 152, 20, 158, 25,
        154, 26, 166, 21, 173, 16, 184, 13, 184, 10, 150, 13, 139, 15,
        22, 178, 63, 114, 74, 82, 84, 83, 92, 82, 103, 62, 96, 72,
        96, 67, 101, 73, 107, 72, 113, 55, 118, 52, 125, 52, 118, 52,
        117, 55, 135, 49, 137, 39, 157, 32, 145, 29, 97, 33, 77, 40,
    ];

    internal static readonly byte[] SmallEnergyIcdf = [2, 1, 0];

    public static void UnquantCoarseEnergy(CeltMode m, int start, int end, float[] oldEBands, bool intra, RangeCoder dec, int c, int lm)
    {
        var probOffset = ((lm * 2) + (intra ? 1 : 0)) * 42;
        Span<float> prev = stackalloc float[2];
        prev.Clear();
        float coef, beta;
        if (intra)
        {
            coef = 0;
            beta = BetaIntra;
        }
        else
        {
            beta = BetaCoef[lm];
            coef = PredCoef[lm];
        }

        var budget = (int)dec.Storage * 8;
        for (var i = start; i < end; i++)
        {
            var ch = 0;
            do
            {
                int qi;
                var tell = dec.Tell();
                if (budget - tell >= 15)
                {
                    var pi = 2 * Math.Min(i, 20);
                    qi = Laplace.Decode(dec, (uint)EProbModel[probOffset + pi] << 7, EProbModel[probOffset + pi + 1] << 6);
                }
                else if (budget - tell >= 2)
                {
                    qi = dec.DecodeIcdf(SmallEnergyIcdf, 2);
                    qi = (qi >> 1) ^ -(qi & 1);
                }
                else if (budget - tell >= 1)
                {
                    qi = dec.DecodeBitLogp(1) ? -1 : 0;
                }
                else
                {
                    qi = -1;
                }

                float q = qi;
                var index = i + (ch * m.NbEBands);
                oldEBands[index] = Math.Max(-9f, oldEBands[index]);
                var tmp = (coef * oldEBands[index]) + prev[ch] + q;
                oldEBands[index] = tmp;
                prev[ch] = prev[ch] + q - (beta * q);
            }
            while (++ch < c);
        }
    }

    public static void UnquantFineEnergy(CeltMode m, int start, int end, float[] oldEBands, int[]? prevQuant, int[] extraQuant, RangeCoder dec, int c)
    {
        for (var i = start; i < end; i++)
        {
            var extra = extraQuant[i];
            if (extra <= 0)
            {
                continue;
            }

            if (dec.Tell() + (c * extra) > (int)dec.Storage * 8)
            {
                continue;
            }

            var prev = prevQuant is not null ? prevQuant[i] : 0;
            var ch = 0;
            do
            {
                var q2 = (int)dec.DecodeBits(extra);
                var offset = ((q2 + .5f) * (1 << (14 - extra)) * (1f / 16384)) - .5f;
                offset *= (1 << (14 - prev)) * (1f / 16384);
                oldEBands[i + (ch * m.NbEBands)] += offset;
            }
            while (++ch < c);
        }
    }

    public static void UnquantEnergyFinalise(CeltMode m, int start, int end, float[]? oldEBands, int[] fineQuant, int[] finePriority, int bitsLeft, RangeCoder dec, int c)
    {
        for (var prio = 0; prio < 2; prio++)
        {
            for (var i = start; i < end && bitsLeft >= c; i++)
            {
                if (fineQuant[i] >= CeltRate.MaxFineBits || finePriority[i] != prio)
                {
                    continue;
                }

                var ch = 0;
                do
                {
                    var q2 = (int)dec.DecodeBits(1);
                    var offset = (q2 - .5f) * (1 << (14 - fineQuant[i] - 1)) * (1f / 16384);
                    if (oldEBands is not null)
                    {
                        oldEBands[i + (ch * m.NbEBands)] += offset;
                    }

                    bitsLeft--;
                }
                while (++ch < c);
            }
        }
    }

    public static void Amp2Log2(CeltMode m, int effEnd, int end, float[] bandE, float[] bandLogE, int c)
    {
        var ch = 0;
        do
        {
            for (var i = 0; i < effEnd; i++)
            {
                bandLogE[i + (ch * m.NbEBands)] = MathOps.Log2(bandE[i + (ch * m.NbEBands)]) - EMeans[i];
            }

            for (var i = effEnd; i < end; i++)
            {
                bandLogE[(ch * m.NbEBands) + i] = -14f;
            }
        }
        while (++ch < c);
    }
}

internal static class Laplace
{
    private const int LogMinP = 0;
    private const uint MinP = 1 << LogMinP;
    private const int NMin = 16;

    private static uint GetFreq1(uint fs0, int decay)
    {
        var ft = 32768 - (MinP * (2 * NMin)) - fs0;
        return (uint)((int)ft * (16384 - decay)) >> 15;
    }

    public static void Encode(RangeCoder enc, ref int value, uint fs, int decay)
    {
        uint fl = 0;
        var val = value;
        if (val != 0)
        {
            var s = -(val < 0 ? 1 : 0);
            val = (val + s) ^ s;
            fl = fs;
            fs = GetFreq1(fs, decay);
            int i;
            for (i = 1; fs > 0 && i < val; i++)
            {
                fs *= 2;
                fl += fs + (2 * MinP);
                fs = (uint)((int)fs * decay) >> 15;
            }

            if (fs == 0)
            {
                var ndiMax = (int)((32768 - fl + MinP - 1) >> LogMinP);
                ndiMax = (ndiMax - s) >> 1;
                var di = Math.Min(val - i, ndiMax - 1);
                fl += (uint)(((2 * di) + 1 + s) * (int)MinP);
                fs = Math.Min(MinP, 32768 - fl);
                value = (i + di + s) ^ s;
            }
            else
            {
                fs += MinP;
                fl += fs & (uint)~s;
            }
        }

        enc.EncodeBin(fl, fl + fs, 15);
    }

    public static int Decode(RangeCoder dec, uint fs, int decay)
    {
        var val = 0;
        var fm = dec.DecodeBin(15);
        uint fl = 0;
        if (fm >= fs)
        {
            val++;
            fl = fs;
            fs = GetFreq1(fs, decay) + MinP;
            while (fs > MinP && fm >= fl + (2 * fs))
            {
                fs *= 2;
                fl += fs;
                fs = (uint)((int)(fs - (2 * MinP)) * decay) >> 15;
                fs += MinP;
                val++;
            }

            if (fs <= MinP)
            {
                var di = (int)((fm - fl) >> (LogMinP + 1));
                val += di;
                fl += (uint)(2 * di * (int)MinP);
            }

            if (fm < fl + fs)
            {
                val = -val;
            }
            else
            {
                fl += fs;
            }
        }

        dec.Update(fl, Math.Min(fl + fs, 32768u), 32768);
        return val;
    }
}
