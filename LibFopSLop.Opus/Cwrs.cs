// Port of libopus 1.6.1 celt/cwrs.c (non-custom-mode tables, SMALL_FOOTPRINT off) (see docs/opus-upstream.md).
// Copyright (c) 2007-2008 CSIRO, 2007-2009 Xiph.Org Foundation, 2007-2009 Timothy B. Terriberry.
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE-Opus.txt)

namespace LibFopSLop.Opus;

/// <summary>Enumeration of PVQ codewords: U(N,K) table lookups, index encode/decode.</summary>
internal static class Cwrs
{
    private static readonly int[] RowOffsets = [0, 176, 351, 525, 698, 870, 1041, 1131, 1178, 1207, 1226, 1240, 1248, 1254, 1257];

    private static uint Row(int row, int column) => CeltTables.PvqUData[RowOffsets[row] + column];

    /// <summary>CELT_PVQ_U(n, k).</summary>
    public static uint U(int n, int k) => Row(Math.Min(n, k), Math.Max(n, k));

    /// <summary>CELT_PVQ_V(n, k): the number of PVQ codewords for N dimensions and K pulses.</summary>
    public static uint V(int n, int k) => U(n, k) + U(n, k + 1);

    private static uint Icwrs(int n, ReadOnlySpan<int> y)
    {
        var j = n - 1;
        var i = y[j] < 0 ? 1u : 0u;
        var k = Math.Abs(y[j]);
        do
        {
            j--;
            i += U(n - j, k);
            k += Math.Abs(y[j]);
            if (y[j] < 0)
            {
                i += U(n - j, k + 1);
            }
        }
        while (j > 0);
        return i;
    }

    public static void EncodePulses(ReadOnlySpan<int> y, int n, int k, RangeCoder enc)
    {
        enc.EncodeUInt(Icwrs(n, y), V(n, k));
    }

    private static float Cwrsi(int n, int k, uint i, Span<int> y)
    {
        uint p;
        int s;
        int k0;
        int val;
        float yy = 0;
        var index = 0;
        while (n > 2)
        {
            uint q;
            if (k >= n)
            {
                var rowOffset = RowOffsets[n];
                p = CeltTables.PvqUData[rowOffset + k + 1];
                s = -(i >= p ? 1 : 0);
                i -= p & (uint)s;
                k0 = k;
                q = CeltTables.PvqUData[rowOffset + n];
                if (q > i)
                {
                    k = n;
                    do
                    {
                        p = Row(--k, n);
                    }
                    while (p > i);
                }
                else
                {
                    for (p = CeltTables.PvqUData[rowOffset + k]; p > i; p = CeltTables.PvqUData[rowOffset + k])
                    {
                        k--;
                    }
                }

                i -= p;
                val = (k0 - k + s) ^ s;
                y[index++] = val;
                yy += (float)val * val;
            }
            else
            {
                p = Row(k, n);
                q = Row(k + 1, n);
                if (p <= i && i < q)
                {
                    i -= p;
                    y[index++] = 0;
                }
                else
                {
                    s = -(i >= q ? 1 : 0);
                    i -= q & (uint)s;
                    k0 = k;
                    do
                    {
                        p = Row(--k, n);
                    }
                    while (p > i);
                    i -= p;
                    val = (k0 - k + s) ^ s;
                    y[index++] = val;
                    yy += (float)val * val;
                }
            }

            n--;
        }

        p = (uint)((2 * k) + 1);
        s = -(i >= p ? 1 : 0);
        i -= p & (uint)s;
        k0 = k;
        k = (int)((i + 1) >> 1);
        if (k != 0)
        {
            i -= (uint)((2 * k) - 1);
        }

        val = (k0 - k + s) ^ s;
        y[index++] = val;
        yy += (float)val * val;
        s = -(int)i;
        val = (k + s) ^ s;
        y[index] = val;
        yy += (float)val * val;
        return yy;
    }

    public static float DecodePulses(Span<int> y, int n, int k, RangeCoder dec)
    {
        return Cwrsi(n, k, dec.DecodeUInt(V(n, k)), y);
    }
}
