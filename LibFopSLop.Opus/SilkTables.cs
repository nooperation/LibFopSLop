// Port of libopus 1.6.1 silk/tables_*.c and silk/structs.h codebook structures (see docs/opus-upstream.md).
// Copyright (c) 2006-2011 Skype Limited.
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE-Opus.txt)

namespace LibFopSLop.Opus;

/// <summary>silk_NLSF_CB_struct.</summary>
internal sealed class SilkNlsfCodebook
{
    public required int NVectors { get; init; }
    public required int Order { get; init; }
    public required int QuantStepSizeQ16 { get; init; }
    public required int InvQuantStepSizeQ6 { get; init; }
    public required byte[] Cb1NlsfQ8 { get; init; }
    public required short[] Cb1WghtQ9 { get; init; }
    public required byte[] Cb1Icdf { get; init; }
    public required byte[] PredQ8 { get; init; }
    public required byte[] EcSel { get; init; }
    public required byte[] EcIcdf { get; init; }
    public required byte[] EcRatesQ5 { get; init; }
    public required short[] DeltaMinQ15 { get; init; }
}

/// <summary>SILK constant tables; the numeric arrays are generated into SilkTables.Data.cs by tools/opus-tables.py.</summary>
internal static partial class SilkTables
{
    // Partial-class field initializers in different files run in unspecified order, so everything that
    // references the generated arrays is assigned in the static constructor (which runs after all of them).
    public static readonly SilkNlsfCodebook NlsfCbNbMb;
    public static readonly SilkNlsfCodebook NlsfCbWb;
    public static readonly byte[][] LtpGainIcdfPtrs;
    public static readonly byte[][] LtpGainBitsQ5Ptrs;
    public static readonly sbyte[][] LtpVqPtrsQ7;
    public static readonly byte[][] LtpVqGainPtrsQ7;
    public static readonly byte[][] LbrrFlagsIcdfPtr;

    static SilkTables()
    {
        // SILK_FIX_CONST values computed exactly as the C macro does.
        NlsfCbNbMb = new()
        {
            NVectors = 32,
            Order = 10,
            QuantStepSizeQ16 = 11796, // SILK_FIX_CONST(0.18, 16)
            InvQuantStepSizeQ6 = 356, // SILK_FIX_CONST(1.0 / 0.18, 6)
            Cb1NlsfQ8 = NlsfCb1NbMbQ8,
            Cb1WghtQ9 = NlsfCb1WghtQ9,
            Cb1Icdf = NlsfCb1IcdfNbMb,
            PredQ8 = NlsfPredNbMbQ8,
            EcSel = NlsfCb2SelectNbMb,
            EcIcdf = NlsfCb2IcdfNbMb,
            EcRatesQ5 = NlsfCb2BitsNbMbQ5,
            DeltaMinQ15 = NlsfDeltaMinNbMbQ15,
        };

        NlsfCbWb = new()
        {
            NVectors = 32,
            Order = 16,
            QuantStepSizeQ16 = 9830, // SILK_FIX_CONST(0.15, 16)
            InvQuantStepSizeQ6 = 427, // SILK_FIX_CONST(1.0 / 0.15, 6)
            Cb1NlsfQ8 = NlsfCb1WbQ8,
            Cb1WghtQ9 = NlsfCb1WbWghtQ9,
            Cb1Icdf = NlsfCb1IcdfWb,
            PredQ8 = NlsfPredWbQ8,
            EcSel = NlsfCb2SelectWb,
            EcIcdf = NlsfCb2IcdfWb,
            EcRatesQ5 = NlsfCb2BitsWbQ5,
            DeltaMinQ15 = NlsfDeltaMinWbQ15,
        };

        LtpGainIcdfPtrs = [LtpGainIcdf0, LtpGainIcdf1, LtpGainIcdf2];
        LtpGainBitsQ5Ptrs = [LtpGainBitsQ5_0, LtpGainBitsQ5_1, LtpGainBitsQ5_2];
        LtpVqPtrsQ7 = [LtpGainVq0, LtpGainVq1, LtpGainVq2];
        LtpVqGainPtrsQ7 = [LtpGainVq0Gain, LtpGainVq1Gain, LtpGainVq2Gain];
        LbrrFlagsIcdfPtr = [LbrrFlags2Icdf, LbrrFlags3Icdf];
    }

    /// <summary>silk_resampler_up2_hq_0/1 (resampler_rom.h).</summary>
    public static readonly short[] ResamplerUp2Hq0 = [1746, 14986, 39083 - 65536];
    public static readonly short[] ResamplerUp2Hq1 = [6854, 25769, 55542 - 65536];
}
