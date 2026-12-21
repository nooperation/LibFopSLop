// Port of libopus 1.6.1 celt/quant_bands.c (encoder side) (see docs/opus-upstream.md).
// Copyright (c) 2007-2008 CSIRO, 2007-2009 Xiph.Org Foundation.
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE-Opus.txt)

namespace LibFopSLop.Opus;

internal static partial class CeltEnergy
{
    /// <summary>C's MAX32/MIN32 on floats (ternaries: keep the sign of zero and NaN behaviour of upstream).</summary>
    internal static float CMax(float a, float b) => a > b ? a : b;

    internal static float CMin(float a, float b) => a < b ? a : b;

    private static float LossDistortion(float[] eBands, float[] oldEBands, int start, int end, int len, int c)
    {
        var dist = 0f;
        var ch = 0;
        do
        {
            for (var i = start; i < end; i++)
            {
                var d = eBands[i + (ch * len)] - oldEBands[i + (ch * len)];
                dist += d * d;
            }
        }
        while (++ch < c);
        return 200 < dist ? 200 : dist;
    }

    private static int QuantCoarseEnergyImpl(CeltMode m, int start, int end, float[] eBands, float[] oldEBands, int budget, int tell,
        int probOffset, float[] error, RangeCoder enc, int c, int lm, bool intra, float maxDecay, bool lfe)
    {
        var badness = 0;
        Span<float> prev = stackalloc float[2];
        prev.Clear();
        float coef, beta;
        if (tell + 3 <= budget)
        {
            enc.EncodeBitLogp(intra, 3);
        }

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

        var nb = m.NbEBands;
        for (var i = start; i < end; i++)
        {
            var ch = 0;
            do
            {
                var x = eBands[i + (ch * nb)];
                var oldE = CMax(-9f, oldEBands[i + (ch * nb)]);
                var f = x - (coef * oldE) - prev[ch];
                // Rounding to nearest integer here is really important!
                var qi = (int)MathF.Floor(.5f + f);
                var decayBound = CMax(-28f, oldEBands[i + (ch * nb)]) - maxDecay;
                // Prevent the energy from going down too quickly (e.g. for bands that have just one bin).
                if (qi < 0 && x < decayBound)
                {
                    qi += (int)(decayBound - x);
                    if (qi > 0)
                    {
                        qi = 0;
                    }
                }

                var qi0 = qi;
                tell = enc.Tell();
                var bitsLeft = budget - tell - (3 * c * (end - i));
                if (i != start && bitsLeft < 30)
                {
                    if (bitsLeft < 24)
                    {
                        qi = Math.Min(1, qi);
                    }

                    if (bitsLeft < 16)
                    {
                        qi = Math.Max(-1, qi);
                    }
                }

                if (lfe && i >= 2)
                {
                    qi = Math.Min(qi, 0);
                }

                if (budget - tell >= 15)
                {
                    var pi = 2 * Math.Min(i, 20);
                    Laplace.Encode(enc, ref qi, (uint)EProbModel[probOffset + pi] << 7, EProbModel[probOffset + pi + 1] << 6);
                }
                else if (budget - tell >= 2)
                {
                    qi = Math.Max(-1, Math.Min(qi, 1));
                    enc.EncodeIcdf((2 * qi) ^ -(qi < 0 ? 1 : 0), SmallEnergyIcdf, 2);
                }
                else if (budget - tell >= 1)
                {
                    qi = Math.Min(0, qi);
                    enc.EncodeBitLogp(qi != 0, 1);
                }
                else
                {
                    qi = -1;
                }

                error[i + (ch * nb)] = f - qi;
                badness += Math.Abs(qi0 - qi);
                float q = qi;
                var tmp = (coef * oldE) + prev[ch] + q;
                oldEBands[i + (ch * nb)] = tmp;
                prev[ch] = prev[ch] + q - (beta * q);
            }
            while (++ch < c);
        }

        return lfe ? 0 : badness;
    }

    /// <summary>quant_coarse_energy: one- or two-pass (intra vs inter) coarse energy with the cheaper result kept.</summary>
    public static void QuantCoarseEnergy(CeltMode m, int start, int end, int effEnd, float[] eBands, float[] oldEBands, uint budget,
        float[] error, RangeCoder enc, int c, int lm, int nbAvailableBytes, bool forceIntra, ref float delayedIntra, bool twoPass,
        int lossRate, bool lfe, EnergyScratch scratch)
    {
        var nb = m.NbEBands;
        var intra = forceIntra || (!twoPass && delayedIntra > 2 * c * (end - start) && nbAvailableBytes > (end - start) * c);
        var intraBias = (int)(budget * delayedIntra * lossRate / (c * 512));
        var newDistortion = LossDistortion(eBands, oldEBands, start, effEnd, nb, c);
        var tell = (uint)enc.Tell();
        if (tell + 3 > budget)
        {
            twoPass = intra = false;
        }

        var maxDecay = 16f;
        if (end - start > 10)
        {
            maxDecay = CMin(maxDecay, .125f * nbAvailableBytes);
        }

        if (lfe)
        {
            maxDecay = 3f;
        }

        var encStartState = scratch.StartState;
        encStartState.CopyFrom(enc);
        var oldEBandsIntra = scratch.OldEBandsIntra;
        var errorIntra = scratch.ErrorIntra;
        Array.Copy(oldEBands, oldEBandsIntra, c * nb);
        var badness1 = 0;
        if (twoPass || intra)
        {
            badness1 = QuantCoarseEnergyImpl(m, start, end, eBands, oldEBandsIntra, (int)budget, (int)tell, ((lm * 2) + 1) * 42, errorIntra, enc, c, lm, true, maxDecay, lfe);
        }

        if (!intra)
        {
            var tellIntra = (int)enc.TellFrac();
            var encIntraState = scratch.IntraState;
            encIntraState.CopyFrom(enc);
            var nstartBytes = (int)encStartState.Offset;
            var nintraBytes = (int)encIntraState.Offset;
            var buffer = encIntraState.Buffer;
            var intraBufOffset = encIntraState.BufferOffset + nstartBytes;
            var saveBytes = nintraBytes - nstartBytes;
            if (scratch.IntraBits.Length < saveBytes)
            {
                scratch.IntraBits = new byte[saveBytes];
            }

            Array.Copy(buffer, intraBufOffset, scratch.IntraBits, 0, saveBytes);
            enc.CopyFrom(encStartState);
            var badness2 = QuantCoarseEnergyImpl(m, start, end, eBands, oldEBands, (int)budget, (int)tell, ((lm * 2) + 0) * 42, error, enc, c, lm, false, maxDecay, lfe);
            if (twoPass && (badness1 < badness2 || (badness1 == badness2 && (int)enc.TellFrac() + intraBias > tellIntra)))
            {
                enc.CopyFrom(encIntraState);
                Array.Copy(scratch.IntraBits, 0, buffer, intraBufOffset, saveBytes);
                Array.Copy(oldEBandsIntra, oldEBands, c * nb);
                Array.Copy(errorIntra, error, c * nb);
                intra = true;
            }
        }
        else
        {
            Array.Copy(oldEBandsIntra, oldEBands, c * nb);
            Array.Copy(errorIntra, error, c * nb);
        }

        if (intra)
        {
            delayedIntra = newDistortion;
        }
        else
        {
            delayedIntra = (PredCoef[lm] * PredCoef[lm] * delayedIntra) + newDistortion;
        }
    }

    public static void QuantFineEnergy(CeltMode m, int start, int end, float[] oldEBands, float[] error, int[]? prevQuant, int[] extraQuant, RangeCoder enc, int c)
    {
        var nb = m.NbEBands;
        for (var i = start; i < end; i++)
        {
            var extra = (short)(1 << extraQuant[i]);
            if (extraQuant[i] <= 0)
            {
                continue;
            }

            if (enc.Tell() + (c * extraQuant[i]) > (int)enc.Storage * 8)
            {
                continue;
            }

            var prev = prevQuant is not null ? prevQuant[i] : 0;
            var ch = 0;
            do
            {
                var q2 = (int)MathF.Floor(((error[i + (ch * nb)] * (1 << prev)) + .5f) * extra);
                if (q2 > extra - 1)
                {
                    q2 = extra - 1;
                }

                if (q2 < 0)
                {
                    q2 = 0;
                }

                enc.EncodeBits((uint)q2, extraQuant[i]);
                var offset = ((q2 + .5f) * (1 << (14 - extraQuant[i])) * (1f / 16384)) - .5f;
                offset *= (1 << (14 - prev)) * (1f / 16384);
                oldEBands[i + (ch * nb)] += offset;
                error[i + (ch * nb)] -= offset;
            }
            while (++ch < c);
        }
    }

    public static void QuantEnergyFinalise(CeltMode m, int start, int end, float[]? oldEBands, float[] error, int[] fineQuant, int[] finePriority, int bitsLeft, RangeCoder enc, int c)
    {
        var nb = m.NbEBands;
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
                    var q2 = error[i + (ch * nb)] < 0 ? 0 : 1;
                    enc.EncodeBits((uint)q2, 1);
                    var offset = (q2 - .5f) * (1 << (14 - fineQuant[i] - 1)) * (1f / 16384);
                    if (oldEBands is not null)
                    {
                        oldEBands[i + (ch * nb)] += offset;
                    }

                    error[i + (ch * nb)] -= offset;
                    bitsLeft--;
                }
                while (++ch < c);
            }
        }
    }

    /// <summary>Preallocated per-encoder scratch for <see cref="QuantCoarseEnergy"/>.</summary>
    internal sealed class EnergyScratch(int size)
    {
        public RangeCoder StartState { get; } = new();
        public RangeCoder IntraState { get; } = new();
        public float[] OldEBandsIntra { get; } = new float[size];
        public float[] ErrorIntra { get; } = new float[size];
        public byte[] IntraBits { get; set; } = new byte[64];
    }
}
