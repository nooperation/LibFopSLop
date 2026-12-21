// Port of libopus 1.6.1 celt/modes.h and the static mode48000_960_120 of celt/static_modes_float.h (see docs/opus-upstream.md).
// Copyright (c) 2007-2008 CSIRO, 2007-2009 Xiph.Org Foundation, 2008 Gregory Maxwell.
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE-Opus.txt)

namespace LibFopSLop.Opus;

/// <summary>The one CELT mode Opus uses: 48 kHz, 960-sample frames, 120-sample overlap, 21 bands.</summary>
internal sealed class CeltMode
{
    public static readonly CeltMode Mode48000 = new();

    private CeltMode()
    {
        var twiddles = CeltTables.FftTwiddles48000_960;
        KissFftState[] kfft =
        [
            new(480, 0.0020833334f, -1, [5, 96, 3, 32, 4, 8, 2, 4, 4, 1, 0, 0, 0, 0, 0, 0], CeltTables.FftBitrev480, twiddles),
            new(240, 0.0041666669f, 1, [5, 48, 3, 16, 4, 4, 4, 1, 0, 0, 0, 0, 0, 0, 0, 0], CeltTables.FftBitrev240, twiddles),
            new(120, 0.0083333338f, 2, [5, 24, 3, 8, 2, 4, 4, 1, 0, 0, 0, 0, 0, 0, 0, 0], CeltTables.FftBitrev120, twiddles),
            new(60, 0.016666668f, 3, [5, 12, 3, 4, 4, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], CeltTables.FftBitrev60, twiddles),
        ];
        Mdct = new Mdct(1920, 3, kfft, CeltTables.MdctTwiddles960);
    }

    public int Fs => 48000;
    public int Overlap => 120;
    public int NbEBands => 21;
    public int EffEBands => 21;
    public float[] Preemph { get; } = [0.85000610f, 0.0f, 1.0f, 1.0f];
    public short[] EBands => CeltTables.EBand5ms;
    public int MaxLM => 3;
    public int NbShortMdcts => 8;
    public int ShortMdctSize => 120;
    public int NbAllocVectors => 11;
    public byte[] AllocVectors => CeltTables.BandAllocation;
    public short[] LogN => CeltTables.LogN400;
    public float[] Window => CeltTables.Window120;
    public Mdct Mdct { get; }
    public int CacheSize => 392;
    public short[] CacheIndex => CeltTables.CacheIndex50;
    public byte[] CacheBits => CeltTables.CacheBits50;
    public byte[] CacheCaps => CeltTables.CacheCaps50;
}
