// Port of libopus 1.6.1 silk/macros.h, silk/SigProc_FIX.h (macros) and silk/Inlines.h (see docs/opus-upstream.md).
// Copyright (c) 2006-2011 Skype Limited.
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE-Opus.txt)

using System.Runtime.CompilerServices;

namespace LibFopSLop.Opus;

/// <summary>SILK fixed-point arithmetic. Integer overflow wraps as the C reference relies on (C# is unchecked by default).</summary>
internal static class SilkMath
{
    public const int Int32Max = int.MaxValue;
    public const int Int32Min = int.MinValue;
    public const int Int16Max = short.MaxValue;
    public const int Int16Min = short.MinValue;
    public const int RandMultiplier = 196314165;
    public const int RandIncrement = 907633515;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int SMULWB(int a32, int b32) => ((a32 >> 16) * (short)b32) + (((a32 & 0x0000FFFF) * (short)b32) >> 16);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int SMLAWB(int a32, int b32, int c32) => a32 + ((b32 >> 16) * (short)c32) + (((b32 & 0x0000FFFF) * (short)c32) >> 16);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int SMULWT(int a32, int b32) => ((a32 >> 16) * (b32 >> 16)) + (((a32 & 0x0000FFFF) * (b32 >> 16)) >> 16);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int SMLAWT(int a32, int b32, int c32) => a32 + ((b32 >> 16) * (c32 >> 16)) + (((b32 & 0x0000FFFF) * (c32 >> 16)) >> 16);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int SMULBB(int a32, int b32) => (short)a32 * (short)b32;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int SMLABB(int a32, int b32, int c32) => a32 + ((short)b32 * (short)c32);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int SMULBT(int a32, int b32) => (short)a32 * (b32 >> 16);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int SMLABT(int a32, int b32, int c32) => a32 + ((short)b32 * (c32 >> 16));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long SMLAL(long a64, int b32, int c32) => a64 + ((long)b32 * c32);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int SMULWW(int a32, int b32) => (int)(((long)a32 * b32) >> 16);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int SMLAWW(int a32, int b32, int c32) => (int)(a32 + (((long)b32 * c32) >> 16));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int SMULTT(int a32, int b32) => (a32 >> 16) * (b32 >> 16);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long SMULL(int a32, int b32) => (long)a32 * b32;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int SMMUL(int a32, int b32) => (int)(((long)a32 * b32) >> 32);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int MLA(int a32, int b32, int c32) => a32 + (b32 * c32);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ADD_SAT32(int a, int b)
    {
        var sum = (uint)a + (uint)b;
        if ((sum & 0x80000000) == 0)
        {
            return ((a & b) & 0x80000000) != 0 ? Int32Min : (int)sum;
        }

        return ((a | b) & 0x80000000) == 0 ? Int32Max : (int)sum;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int SUB_SAT32(int a, int b)
    {
        var diff = (uint)a - (uint)b;
        if ((diff & 0x80000000) == 0)
        {
            return (a & (b ^ 0x80000000) & 0x80000000) != 0 ? Int32Min : (int)diff;
        }

        return ((a ^ 0x80000000) & b & 0x80000000) != 0 ? Int32Max : (int)diff;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int CLZ16(short in16) => 32 - RangeCoder.Ilog((uint)((in16 << 16) | 0x8000));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int CLZ32(int in32) => in32 != 0 ? 32 - RangeCoder.Ilog((uint)in32) : 32;

    public static int CLZ64(long value)
    {
        var upper = (int)(value >> 32);
        return upper == 0 ? 32 + CLZ32((int)value) : CLZ32(upper);
    }

    public static int ROR32(int a32, int rot)
    {
        var x = (uint)a32;
        var r = (uint)rot;
        var m = (uint)-rot;
        if (rot == 0)
        {
            return a32;
        }

        return rot < 0 ? (int)((x << (int)m) | (x >> (int)(32 - m))) : (int)((x << (int)(32 - r)) | (x >> (int)r));
    }

    public static void CLZ_FRAC(int value, out int lz, out int fracQ7)
    {
        var lzeros = CLZ32(value);
        lz = lzeros;
        fracQ7 = ROR32(value, 24 - lzeros) & 0x7f;
    }

    public static int SQRT_APPROX(int x)
    {
        if (x <= 0)
        {
            return 0;
        }

        CLZ_FRAC(x, out var lz, out var fracQ7);
        var y = (lz & 1) != 0 ? 32768 : 46214;
        y >>= lz >> 1;
        y = SMLAWB(y, y, SMULBB(213, fracQ7));
        return y;
    }

    public static int DIV32_varQ(int a32, int b32, int qres)
    {
        var aHeadrm = CLZ32(Math.Abs(a32)) - 1;
        var a32Nrm = LSHIFT(a32, aHeadrm);
        var bHeadrm = CLZ32(Math.Abs(b32)) - 1;
        var b32Nrm = LSHIFT(b32, bHeadrm);
        var b32Inv = (Int32Max >> 2) / (short)(b32Nrm >> 16);
        var result = SMULWB(a32Nrm, b32Inv);
        a32Nrm = a32Nrm - (int)((uint)SMMUL(b32Nrm, result) << 3);
        result = SMLAWB(result, a32Nrm, b32Inv);
        var lshift = 29 + aHeadrm - bHeadrm - qres;
        if (lshift < 0)
        {
            return LSHIFT_SAT32(result, -lshift);
        }

        return lshift < 32 ? result >> lshift : 0;
    }

    public static int INVERSE32_varQ(int b32, int qres)
    {
        var bHeadrm = CLZ32(Math.Abs(b32)) - 1;
        var b32Nrm = LSHIFT(b32, bHeadrm);
        var b32Inv = (Int32Max >> 2) / (short)(b32Nrm >> 16);
        var result = LSHIFT(b32Inv, 16);
        var errQ32 = LSHIFT((1 << 29) - SMULWB(b32Nrm, b32Inv), 3);
        result = SMLAWW(result, errQ32, b32Inv);
        var lshift = 61 - bHeadrm - qres;
        if (lshift <= 0)
        {
            return LSHIFT_SAT32(result, -lshift);
        }

        return lshift < 32 ? result >> lshift : 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int SAT16(int a) => a > Int16Max ? Int16Max : a < Int16Min ? Int16Min : a;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static short ADD_SAT16(int a, int b) => (short)SAT16(a + b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int LSHIFT(int a, int shift) => (int)((uint)a << shift);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long LSHIFT64(long a, int shift) => (long)((ulong)a << shift);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int RSHIFT_ROUND(int a, int shift) => shift == 1 ? (a >> 1) + (a & 1) : ((a >> (shift - 1)) + 1) >> 1;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long RSHIFT_ROUND64(long a, int shift) => shift == 1 ? (a >> 1) + (a & 1) : ((a >> (shift - 1)) + 1) >> 1;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int LIMIT(int a, int limit1, int limit2) =>
        limit1 > limit2 ? (a > limit1 ? limit1 : a < limit2 ? limit2 : a) : (a > limit2 ? limit2 : a < limit1 ? limit1 : a);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int LSHIFT_SAT32(int a, int shift) => LSHIFT(LIMIT(a, Int32Min >> shift, Int32Max >> shift), shift);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ADD_POS_SAT32(int a, int b) => (((uint)a + (uint)b) & 0x80000000) != 0 ? Int32Max : a + b;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int RAND(int seed) => (int)((uint)RandIncrement + ((uint)seed * RandMultiplier));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Abs(int a) => a > 0 ? a : -a;

    /// <summary>silk_lin2log: approximation of 128 * log2(inLin).</summary>
    public static int Lin2Log(int inLin)
    {
        CLZ_FRAC(inLin, out var lz, out var fracQ7);
        return SMLAWB(fracQ7, fracQ7 * (128 - fracQ7), 179) + LSHIFT(31 - lz, 7);
    }

    /// <summary>silk_log2lin: approximation of 2^(inLog_Q7/128).</summary>
    public static int Log2Lin(int inLogQ7)
    {
        if (inLogQ7 < 0)
        {
            return 0;
        }

        if (inLogQ7 >= 3967)
        {
            return Int32Max;
        }

        var output = 1 << (inLogQ7 >> 7);
        var fracQ7 = inLogQ7 & 0x7F;
        if (inLogQ7 < 2048)
        {
            output = output + ((output * SMLAWB(fracQ7, SMULBB(fracQ7, 128 - fracQ7), -174)) >> 7);
        }
        else
        {
            output = MLA(output, output >> 7, SMLAWB(fracQ7, SMULBB(fracQ7, 128 - fracQ7), -174));
        }

        return output;
    }
}
