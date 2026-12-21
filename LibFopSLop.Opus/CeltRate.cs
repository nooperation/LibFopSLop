// Port of libopus 1.6.1 celt/rate.h and celt/rate.c (decoder and encoder allocation) (see docs/opus-upstream.md).
// Copyright (c) 2007-2008 CSIRO, 2007-2009 Xiph.Org Foundation.
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE-Opus.txt)

namespace LibFopSLop.Opus;

internal static class CeltRate
{
    public const int MaxPseudo = 40;
    public const int LogMaxPseudo = 6;
    public const int MaxFineBits = 8;
    public const int FineOffset = 21;
    public const int QthetaOffset = 4;
    public const int QthetaOffsetTwophase = 16;
    private const int BitRes = RangeCoder.BitRes;
    private const int AllocSteps = 6;

    private static readonly byte[] Log2FracTable =
    [
        0,
        8, 13,
        16, 19, 21, 23,
        24, 26, 27, 28, 29, 30, 31, 32,
        32, 33, 34, 34, 35, 36, 36, 37, 37,
    ];

    public static int GetPulses(int i) => i < 8 ? i : (8 + (i & 7)) << ((i >> 3) - 1);

    public static int Bits2Pulses(CeltMode m, int band, int lm, int bits)
    {
        lm++;
        var cache = m.CacheIndex[(lm * m.NbEBands) + band];
        var table = m.CacheBits;
        var lo = 0;
        int hi = table[cache];
        bits--;
        for (var i = 0; i < LogMaxPseudo; i++)
        {
            var mid = (lo + hi + 1) >> 1;
            if (table[cache + mid] >= bits)
            {
                hi = mid;
            }
            else
            {
                lo = mid;
            }
        }

        return bits - (lo == 0 ? -1 : table[cache + lo]) <= table[cache + hi] - bits ? lo : hi;
    }

    public static int Pulses2Bits(CeltMode m, int band, int lm, int pulses)
    {
        lm++;
        var cache = m.CacheIndex[(lm * m.NbEBands) + band];
        return pulses == 0 ? 0 : m.CacheBits[cache + pulses] + 1;
    }

    private static int InterpBits2Pulses(CeltMode m, int start, int end, int skipStart, Span<int> bits1, Span<int> bits2, Span<int> thresh, int[] cap,
        int total, out int balanceOut, int skipRsv, ref int intensity, int intensityRsv, ref int dualStereo, int dualStereoRsv, int[] bits,
        int[] ebits, int[] finePriority, int c, int lm, RangeCoder ec, bool encode, int prev, int signalBandwidth)
    {
        var allocFloor = c << BitRes;
        var stereo = c > 1 ? 1 : 0;
        var logM = lm << BitRes;
        var lo = 0;
        var hi = 1 << AllocSteps;
        int psum;
        bool done;
        for (var i = 0; i < AllocSteps; i++)
        {
            var mid = (lo + hi) >> 1;
            psum = 0;
            done = false;
            for (var j = end; j-- > start;)
            {
                var tmp = bits1[j] + ((mid * bits2[j]) >> AllocSteps);
                if (tmp >= thresh[j] || done)
                {
                    done = true;
                    psum += Math.Min(tmp, cap[j]);
                }
                else if (tmp >= allocFloor)
                {
                    psum += allocFloor;
                }
            }

            if (psum > total)
            {
                hi = mid;
            }
            else
            {
                lo = mid;
            }
        }

        psum = 0;
        done = false;
        for (var j = end; j-- > start;)
        {
            var tmp = bits1[j] + ((lo * bits2[j]) >> AllocSteps);
            if (tmp < thresh[j] && !done)
            {
                tmp = tmp >= allocFloor ? allocFloor : 0;
            }
            else
            {
                done = true;
            }

            tmp = Math.Min(tmp, cap[j]);
            bits[j] = tmp;
            psum += tmp;
        }

        int codedBands;
        int left, percoeff;
        for (codedBands = end; ; codedBands--)
        {
            var j = codedBands - 1;
            if (j <= skipStart)
            {
                total += skipRsv;
                break;
            }

            left = total - psum;
            percoeff = (int)((uint)left / (uint)(m.EBands[codedBands] - m.EBands[start]));
            left -= (m.EBands[codedBands] - m.EBands[start]) * percoeff;
            var rem = Math.Max(left - (m.EBands[j] - m.EBands[start]), 0);
            var bandWidth = m.EBands[codedBands] - m.EBands[j];
            var bandBits = bits[j] + (percoeff * bandWidth) + rem;
            if (bandBits >= Math.Max(thresh[j], allocFloor + (1 << BitRes)))
            {
                if (encode)
                {
                    int depthThreshold;
                    if (codedBands > 17)
                    {
                        depthThreshold = j < prev ? 7 : 9;
                    }
                    else
                    {
                        depthThreshold = 0;
                    }

                    if (codedBands <= start + 2 || (bandBits > (((depthThreshold * bandWidth) << lm << BitRes) >> 4) && j <= signalBandwidth))
                    {
                        ec.EncodeBitLogp(true, 1);
                        break;
                    }

                    ec.EncodeBitLogp(false, 1);
                }
                else if (ec.DecodeBitLogp(1))
                {
                    break;
                }

                psum += 1 << BitRes;
                bandBits -= 1 << BitRes;
            }

            psum -= bits[j] + intensityRsv;
            if (intensityRsv > 0)
            {
                intensityRsv = Log2FracTable[j - start];
            }

            psum += intensityRsv;
            if (bandBits >= allocFloor)
            {
                psum += allocFloor;
                bits[j] = allocFloor;
            }
            else
            {
                bits[j] = 0;
            }
        }

        if (intensityRsv > 0)
        {
            if (encode)
            {
                intensity = Math.Min(intensity, codedBands);
                ec.EncodeUInt((uint)(intensity - start), (uint)(codedBands + 1 - start));
            }
            else
            {
                intensity = start + (int)ec.DecodeUInt((uint)(codedBands + 1 - start));
            }
        }
        else
        {
            intensity = 0;
        }

        if (intensity <= start)
        {
            total += dualStereoRsv;
            dualStereoRsv = 0;
        }

        if (dualStereoRsv > 0)
        {
            if (encode)
            {
                ec.EncodeBitLogp(dualStereo != 0, 1);
            }
            else
            {
                dualStereo = ec.DecodeBitLogp(1) ? 1 : 0;
            }
        }
        else
        {
            dualStereo = 0;
        }

        left = total - psum;
        percoeff = (int)((uint)left / (uint)(m.EBands[codedBands] - m.EBands[start]));
        left -= (m.EBands[codedBands] - m.EBands[start]) * percoeff;
        for (var j = start; j < codedBands; j++)
        {
            bits[j] += percoeff * (m.EBands[j + 1] - m.EBands[j]);
        }

        for (var j = start; j < codedBands; j++)
        {
            var tmp = Math.Min(left, m.EBands[j + 1] - m.EBands[j]);
            bits[j] += tmp;
            left -= tmp;
        }

        var balance = 0;
        int jj;
        for (jj = start; jj < codedBands; jj++)
        {
            var n0 = m.EBands[jj + 1] - m.EBands[jj];
            var n = n0 << lm;
            var bit = bits[jj] + balance;
            int excess;
            if (n > 1)
            {
                excess = Math.Max(bit - cap[jj], 0);
                bits[jj] = bit - excess;
                var den = (c * n) + ((c == 2 && n > 2 && dualStereo == 0 && jj < intensity) ? 1 : 0);
                var nclogn = den * (m.LogN[jj] + logM);
                var offset = (nclogn >> 1) - (den * FineOffset);
                if (n == 2)
                {
                    offset += (den << BitRes) >> 2;
                }

                if (bits[jj] + offset < (den * 2) << BitRes)
                {
                    offset += nclogn >> 2;
                }
                else if (bits[jj] + offset < (den * 3) << BitRes)
                {
                    offset += nclogn >> 3;
                }

                ebits[jj] = Math.Max(0, bits[jj] + offset + (den << (BitRes - 1)));
                ebits[jj] = (int)((uint)ebits[jj] / (uint)den) >> BitRes;
                if (c * ebits[jj] > (bits[jj] >> BitRes))
                {
                    ebits[jj] = bits[jj] >> stereo >> BitRes;
                }

                ebits[jj] = Math.Min(ebits[jj], MaxFineBits);
                finePriority[jj] = ebits[jj] * (den << BitRes) >= bits[jj] + offset ? 1 : 0;
                bits[jj] -= (c * ebits[jj]) << BitRes;
            }
            else
            {
                excess = Math.Max(0, bit - (c << BitRes));
                bits[jj] = bit - excess;
                ebits[jj] = 0;
                finePriority[jj] = 1;
            }

            if (excess > 0)
            {
                var extraFine = Math.Min(excess >> (stereo + BitRes), MaxFineBits - ebits[jj]);
                ebits[jj] += extraFine;
                var extraBits = (extraFine * c) << BitRes;
                finePriority[jj] = extraBits >= excess - balance ? 1 : 0;
                excess -= extraBits;
            }

            balance = excess;
        }

        balanceOut = balance;
        for (; jj < end; jj++)
        {
            ebits[jj] = bits[jj] >> stereo >> BitRes;
            bits[jj] = 0;
            finePriority[jj] = ebits[jj] < 1 ? 1 : 0;
        }

        return codedBands;
    }

    /// <summary>clt_compute_allocation.</summary>
    public static int ComputeAllocation(CeltMode m, int start, int end, int[] offsets, int[] cap, int allocTrim, ref int intensity, ref int dualStereo,
        int total, out int balance, int[] pulses, int[] ebits, int[] finePriority, int c, int lm, RangeCoder ec, bool encode, int prev, int signalBandwidth)
    {
        total = Math.Max(total, 0);
        var len = m.NbEBands;
        var skipStart = start;
        var skipRsv = total >= 1 << BitRes ? 1 << BitRes : 0;
        total -= skipRsv;
        int intensityRsv = 0, dualStereoRsv = 0;
        if (c == 2)
        {
            intensityRsv = Log2FracTable[end - start];
            if (intensityRsv > total)
            {
                intensityRsv = 0;
            }
            else
            {
                total -= intensityRsv;
                dualStereoRsv = total >= 1 << BitRes ? 1 << BitRes : 0;
                total -= dualStereoRsv;
            }
        }

        // len is the mode's band count (21), so these always fit on the stack.
        Span<int> bits1 = stackalloc int[len];
        Span<int> bits2 = stackalloc int[len];
        Span<int> thresh = stackalloc int[len];
        Span<int> trimOffset = stackalloc int[len];
        for (var j = start; j < end; j++)
        {
            thresh[j] = Math.Max(c << BitRes, ((3 * (m.EBands[j + 1] - m.EBands[j])) << lm << BitRes) >> 4);
            trimOffset[j] = (c * (m.EBands[j + 1] - m.EBands[j]) * (allocTrim - 5 - lm) * (end - j - 1) * (1 << (lm + BitRes))) >> 6;
            if ((m.EBands[j + 1] - m.EBands[j]) << lm == 1)
            {
                trimOffset[j] -= c << BitRes;
            }
        }

        var lo = 1;
        var hi = m.NbAllocVectors - 1;
        do
        {
            var done = false;
            var psum = 0;
            var mid = (lo + hi) >> 1;
            for (var j = end; j-- > start;)
            {
                var n = m.EBands[j + 1] - m.EBands[j];
                var bitsj = (c * n * m.AllocVectors[(mid * len) + j]) << lm >> 2;
                if (bitsj > 0)
                {
                    bitsj = Math.Max(0, bitsj + trimOffset[j]);
                }

                bitsj += offsets[j];
                if (bitsj >= thresh[j] || done)
                {
                    done = true;
                    psum += Math.Min(bitsj, cap[j]);
                }
                else if (bitsj >= c << BitRes)
                {
                    psum += c << BitRes;
                }
            }

            if (psum > total)
            {
                hi = mid - 1;
            }
            else
            {
                lo = mid + 1;
            }
        }
        while (lo <= hi);

        hi = lo--;
        for (var j = start; j < end; j++)
        {
            var n = m.EBands[j + 1] - m.EBands[j];
            var bits1j = (c * n * m.AllocVectors[(lo * len) + j]) << lm >> 2;
            var bits2j = hi >= m.NbAllocVectors ? cap[j] : (c * n * m.AllocVectors[(hi * len) + j]) << lm >> 2;
            if (bits1j > 0)
            {
                bits1j = Math.Max(0, bits1j + trimOffset[j]);
            }

            if (bits2j > 0)
            {
                bits2j = Math.Max(0, bits2j + trimOffset[j]);
            }

            if (lo > 0)
            {
                bits1j += offsets[j];
            }

            bits2j += offsets[j];
            if (offsets[j] > 0)
            {
                skipStart = j;
            }

            bits2j = Math.Max(0, bits2j - bits1j);
            bits1[j] = bits1j;
            bits2[j] = bits2j;
        }

        return InterpBits2Pulses(m, start, end, skipStart, bits1, bits2, thresh, cap, total, out balance, skipRsv, ref intensity, intensityRsv,
            ref dualStereo, dualStereoRsv, pulses, ebits, finePriority, c, lm, ec, encode, prev, signalBandwidth);
    }
}
