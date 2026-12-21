// Port of libopus 1.6.1 celt/mathops.h, celt/mathops.c, celt/float_cast.h (float build with FLOAT_APPROX, the autotools
// default on x86/ARM) (see docs/opus-upstream.md).
// Copyright (c) 2002-2008 Jean-Marc Valin, 2007-2008 CSIRO, 2007-2009 Xiph.Org Foundation.
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE-Opus.txt)

using System.Runtime.CompilerServices;

namespace LibFopSLop.Opus;

internal static class MathOps
{
    public const double Pi = 3.1415926535897931;
    public const float CeltSigScale = 32768f;
    public const float Epsilon = 1e-15f;
    public const float VerySmall = 1e-30f;

    private static readonly float[] Log2XNormCoeff =
    [
        1.000000000000000000000000000f, 8.88888895511627197265625e-01f,
        8.00000000000000000000000e-01f, 7.27272748947143554687500e-01f,
        6.66666686534881591796875e-01f, 6.15384638309478759765625e-01f,
        5.71428596973419189453125e-01f, 5.33333361148834228515625e-01f,
    ];

    private static readonly float[] Log2YNormCoeff =
    [
        0.0000000000000000000000000000f, 1.699250042438507080078125e-01f,
        3.219280838966369628906250e-01f, 4.594316184520721435546875e-01f,
        5.849624872207641601562500e-01f, 7.004396915435791015625000e-01f,
        8.073549270629882812500000e-01f, 9.068905711174011230468750e-01f,
    ];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Log2(float x)
    {
        var bits = BitConverter.SingleToUInt32Bits(x);
        var integer = (int)(bits >> 23) - 127;
        bits = (uint)((int)bits - (int)((uint)integer << 23));
        var rangeIdx = (int)((bits >> 20) & 0x7);
        var f = (BitConverter.UInt32BitsToSingle(bits) * Log2XNormCoeff[rangeIdx]) - 1.0625f;
        f = 8.74628424644470214843750000e-02f + (f * (1.357829570770263671875000000000f
            + (f * (-6.3897705078125000000000000e-01f
            + (f * (4.01971250772476196289062500e-01f
            + (f * -2.8415444493293762207031250e-01f)))))));
        return integer + f + Log2YNormCoeff[rangeIdx];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Exp2(float x)
    {
        var integer = (int)Math.Floor(x);
        if (integer < -50)
        {
            return 0;
        }

        var frac = x - integer;
        var f = 9.999999403953552246093750000000e-01f + (frac * (6.931530833244323730468750000000e-01f
            + (frac * (2.401536107063293457031250000000e-01f
            + (frac * (5.582631751894950866699218750000e-02f
            + (frac * (8.989339694380760192871093750000e-03f
            + (frac * 1.877576694823801517486572265625e-03f)))))))));
        var bits = (uint)((int)BitConverter.SingleToUInt32Bits(f) + (int)((uint)integer << 23)) & 0x7fffffff;
        return BitConverter.UInt32BitsToSingle(bits);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Sqrt(float x) => (float)Math.Sqrt(x);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Rsqrt(float x) => 1f / (float)Math.Sqrt(x);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float CosNorm(float x) => (float)Math.Cos(0.5f * Pi * x);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Rcp(float x) => 1f / x;

    /// <summary>isqrt32: integer square root of a value greater than 0.</summary>
    public static uint Isqrt32(uint value)
    {
        uint g = 0;
        var bshift = (RangeCoder.Ilog(value) - 1) >> 1;
        var b = 1u << bshift;
        do
        {
            var t = ((g << 1) + b) << bshift;
            if (t <= value)
            {
                g += b;
                value -= t;
            }

            b >>= 1;
            bshift--;
        }
        while (bshift >= 0);
        return g;
    }

    /// <summary>fast_atan2f from mathops.h.</summary>
    public static float FastAtan2(float y, float x)
    {
        const float cA = 0.43157974f;
        const float cB = 0.67848403f;
        const float cC = 0.08595542f;
        const float cE = (float)Pi / 2;
        var x2 = x * x;
        var y2 = y * y;
        if (x2 + y2 < 1e-18f)
        {
            return 0;
        }

        if (x2 < y2)
        {
            var den = (y2 + (cB * x2)) * (y2 + (cC * x2));
            return (-x * y * (y2 + (cA * x2)) / den) + (y < 0 ? -cE : cE);
        }
        else
        {
            var den = (x2 + (cB * y2)) * (x2 + (cC * y2));
            return (x * y * (x2 + (cA * y2)) / den) + (y < 0 ? -cE : cE) - (x * y < 0 ? -cE : cE);
        }
    }

    /// <summary>float2int (float_cast.h): round to nearest even, as lrintf.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Float2Int(float x) => (int)MathF.Round(x, MidpointRounding.ToEven);

    /// <summary>FLOAT2INT16: scale by 32768, clamp and round.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static short Float2Int16(float x)
    {
        x *= CeltSigScale;
        x = Math.Max(x, -32768f);
        x = Math.Min(x, 32767f);
        return (short)Float2Int(x);
    }

    public static bool IsNaN(float x) => float.IsNaN(x);
}
