// Port of libopus 1.6.1 silk_decoder_state and its frame functions (see docs/opus-upstream.md):
// silk/init_decoder.c, decoder_set_fs.c, decode_frame.c, decode_indices.c, decode_pulses.c, shell_coder.c (decoder),
// code_signs.c (decoder), decode_parameters.c, decode_core.c, PLC.c and CNG.c.
// Copyright (c) 2006-2011 Skype Limited.
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE-Opus.txt)

using static LibFopSLop.Opus.SilkMath;

namespace LibFopSLop.Opus;

/// <summary>One SILK channel decoder (silk_decoder_state), fixed point and bit exact.</summary>
internal sealed class SilkChannelDecoder
{
    public const int MaxFrameLength = 320;
    public const int MaxSubFrameLength = 80;
    public const int MaxFramesPerPacket = 3;
    public const int TypeNoVoiceActivity = 0;
    public const int TypeUnvoiced = 1;
    public const int TypeVoiced = 2;
    public const int CodeIndependently = 0;
    public const int CodeIndependentlyNoLtpScaling = 1;
    public const int CodeConditionally = 2;
    public const int FlagDecodeNormal = 0;
    public const int FlagPacketLost = 1;
    public const int FlagDecodeLbrr = 2;

    private const int MaxLpcOrder = SilkDsp.MaxLpcOrder;
    private const int LtpOrder = SilkDsp.LtpOrder;
    private const int MaxNbSubfr = SilkDsp.MaxNbSubfr;
    private const int ShellCodecFrameLength = 16;
    private const int Log2ShellCodecFrameLength = 4;
    private const int SilkMaxPulses = 16;
    private const int NRateLevels = 10;
    private const int QuantLevelAdjustQ10 = 80;
    private const int BweAfterLossQ16 = 63570;
    private const int CngBufMaskMax = 255;
    private const int CngGainSmthQ16 = 4634;
    private const int CngGainSmthThresholdQ16 = 46396;
    private const int CngNlsfSmthQ16 = 16348;
    private const int PlcBweCoefQ16 = 64881; // SILK_FIX_CONST(0.99, 16)
    private const int VPitchGainStartMinQ14 = 11469;
    private const int VPitchGainStartMaxQ14 = 15565;
    private const int MaxPitchLagMs = 18;
    private const int RandBufSize = 128;
    private const int RandBufMask = RandBufSize - 1;
    private const int Log2InvLpcGainHighThres = 3;
    private const int Log2InvLpcGainLowThres = 8;
    private const int PitchDriftFacQ16 = 655;

    private static readonly short[] HarmAttQ15 = [32440, 31130];
    private static readonly short[] PlcRandAttenuateVQ15 = [31130, 26214];
    private static readonly short[] PlcRandAttenuateUvQ15 = [32440, 29491];

    // ---- silk_decoder_state ----
    public int PrevGainQ16;
    public readonly int[] ExcQ14 = new int[MaxFrameLength];
    public readonly int[] SLpcQ14Buf = new int[MaxLpcOrder];
    public readonly short[] OutBuf = new short[MaxFrameLength + (2 * MaxSubFrameLength)];
    public int LagPrev;
    public sbyte LastGainIndex;
    public int FsKhz;
    public int FsApiHz;
    public int NbSubfr;
    public int FrameLength;
    public int SubfrLength;
    public int LtpMemLength;
    public int LpcOrder;
    public readonly short[] PrevNlsfQ15 = new short[MaxLpcOrder];
    public bool FirstFrameAfterReset;
    private byte[] _pitchLagLowBitsIcdf = [];
    private byte[] _pitchContourIcdf = [];
    public int NFramesDecoded;
    public int NFramesPerPacket;
    private int _ecPrevSignalType;
    private short _ecPrevLagIndex;
    public readonly int[] VadFlags = new int[MaxFramesPerPacket];
    public int LbrrFlag;
    public readonly int[] LbrrFlags = new int[MaxFramesPerPacket];
    public readonly SilkResampler Resampler = new();
    private SilkNlsfCodebook? _nlsfCb;
    public int LossCnt;
    public int PrevSignalType;

    // SideInfoIndices
    private readonly sbyte[] _gainsIndices = new sbyte[MaxNbSubfr];
    private readonly sbyte[] _ltpIndex = new sbyte[MaxNbSubfr];
    private readonly sbyte[] _nlsfIndices = new sbyte[MaxLpcOrder + 1];
    private short _lagIndex;
    private sbyte _contourIndex;
    public sbyte SignalType;
    public sbyte QuantOffsetType;
    private sbyte _nlsfInterpCoefQ2;
    private sbyte _perIndex;
    private sbyte _ltpScaleIndex;
    private sbyte _seed;

    // silk_CNG_struct
    private readonly int[] _cngExcBufQ14 = new int[MaxFrameLength];
    private readonly short[] _cngSmthNlsfQ15 = new short[MaxLpcOrder];
    private readonly int[] _cngSynthState = new int[MaxLpcOrder];
    private int _cngSmthGainQ16;
    private int _cngRandSeed;
    private int _cngFsKhz;

    // silk_PLC_struct
    private int _plcPitchLQ8;
    private readonly short[] _plcLtpCoefQ14 = new short[LtpOrder];
    private readonly short[] _plcPrevLpcQ12 = new short[MaxLpcOrder];
    private bool _plcLastFrameLost;
    private int _plcRandSeed;
    private short _plcRandScaleQ14;
    private int _plcConcEnergy;
    private int _plcConcEnergyShift;
    private short _plcPrevLtpScaleQ14;
    private readonly int[] _plcPrevGainQ16 = new int[2];
    private int _plcFsKhz;
    private int _plcNbSubfr;
    private int _plcSubfrLength;

    // silk_decoder_control (one per frame; kept to avoid per-frame allocation)
    private readonly int[] _ctrlPitchL = new int[MaxNbSubfr];
    private readonly int[] _ctrlGainsQ16 = new int[MaxNbSubfr];
    private readonly short[] _ctrlPredCoefQ12 = new short[2 * MaxLpcOrder];
    private readonly short[] _ctrlLtpCoefQ14 = new short[LtpOrder * MaxNbSubfr];
    private int _ctrlLtpScaleQ14;

    // Scratch buffers
    private readonly short[] _pulses = new short[MaxFrameLength];
    private readonly short[] _sLtp = new short[MaxFrameLength];
    private readonly int[] _sLtpQ15 = new int[2 * MaxFrameLength];
    private readonly int[] _resQ14 = new int[MaxSubFrameLength];
    private readonly int[] _sLpcQ14 = new int[MaxSubFrameLength + MaxLpcOrder];
    private readonly int[] _cngSigQ14 = new int[MaxFrameLength + MaxLpcOrder];

    public SilkChannelDecoder() => Init();

    /// <summary>silk_init_decoder (everything cleared, then reset).</summary>
    public void Init()
    {
        Reset();
    }

    /// <summary>silk_reset_decoder: clears the whole channel state (the reset region starts at its first field).</summary>
    public void Reset()
    {
        PrevGainQ16 = 0;
        Array.Clear(ExcQ14);
        Array.Clear(SLpcQ14Buf);
        Array.Clear(OutBuf);
        LagPrev = 0;
        LastGainIndex = 0;
        FsKhz = 0;
        FsApiHz = 0;
        NbSubfr = 0;
        FrameLength = 0;
        SubfrLength = 0;
        LtpMemLength = 0;
        LpcOrder = 0;
        Array.Clear(PrevNlsfQ15);
        _pitchLagLowBitsIcdf = [];
        _pitchContourIcdf = [];
        NFramesDecoded = 0;
        NFramesPerPacket = 0;
        _ecPrevSignalType = 0;
        _ecPrevLagIndex = 0;
        Array.Clear(VadFlags);
        LbrrFlag = 0;
        Array.Clear(LbrrFlags);
        Resampler.Clear();
        _nlsfCb = null;
        Array.Clear(_gainsIndices);
        Array.Clear(_ltpIndex);
        Array.Clear(_nlsfIndices);
        _lagIndex = 0;
        _contourIndex = 0;
        SignalType = 0;
        QuantOffsetType = 0;
        _nlsfInterpCoefQ2 = 0;
        _perIndex = 0;
        _ltpScaleIndex = 0;
        _seed = 0;
        Array.Clear(_cngExcBufQ14);
        Array.Clear(_cngSmthNlsfQ15);
        Array.Clear(_cngSynthState);
        _cngSmthGainQ16 = 0;
        _cngRandSeed = 0;
        _cngFsKhz = 0;
        LossCnt = 0;
        PrevSignalType = 0;
        _plcPitchLQ8 = 0;
        Array.Clear(_plcLtpCoefQ14);
        Array.Clear(_plcPrevLpcQ12);
        _plcLastFrameLost = false;
        _plcRandSeed = 0;
        _plcRandScaleQ14 = 0;
        _plcConcEnergy = 0;
        _plcConcEnergyShift = 0;
        _plcPrevLtpScaleQ14 = 0;
        Array.Clear(_plcPrevGainQ16);
        _plcFsKhz = 0;
        _plcNbSubfr = 0;
        _plcSubfrLength = 0;

        FirstFrameAfterReset = true;
        PrevGainQ16 = 65536;
        CngReset();
        PlcReset();
    }

    /// <summary>silk_decoder_set_fs.</summary>
    public int SetFs(int fsKhz, int fsApiHz)
    {
        var ret = 0;
        SubfrLength = 5 * fsKhz;
        var frameLength = NbSubfr * SubfrLength;
        if (FsKhz != fsKhz || FsApiHz != fsApiHz)
        {
            ret += Resampler.Init(fsKhz * 1000, fsApiHz, false);
            FsApiHz = fsApiHz;
        }

        if (FsKhz != fsKhz || frameLength != FrameLength)
        {
            if (fsKhz == 8)
            {
                _pitchContourIcdf = NbSubfr == MaxNbSubfr ? SilkTables.PitchContourNbIcdf : SilkTables.PitchContour10MsNbIcdf;
            }
            else
            {
                _pitchContourIcdf = NbSubfr == MaxNbSubfr ? SilkTables.PitchContourIcdf : SilkTables.PitchContour10MsIcdf;
            }

            if (FsKhz != fsKhz)
            {
                LtpMemLength = 20 * fsKhz;
                if (fsKhz == 8 || fsKhz == 12)
                {
                    LpcOrder = 10;
                    _nlsfCb = SilkTables.NlsfCbNbMb;
                }
                else
                {
                    LpcOrder = MaxLpcOrder;
                    _nlsfCb = SilkTables.NlsfCbWb;
                }

                _pitchLagLowBitsIcdf = fsKhz switch
                {
                    16 => SilkTables.Uniform8Icdf,
                    12 => SilkTables.Uniform6Icdf,
                    _ => SilkTables.Uniform4Icdf,
                };
                FirstFrameAfterReset = true;
                LagPrev = 100;
                LastGainIndex = 10;
                PrevSignalType = TypeNoVoiceActivity;
                Array.Clear(OutBuf);
                Array.Clear(SLpcQ14Buf);
            }

            FsKhz = fsKhz;
            FrameLength = frameLength;
        }

        return ret;
    }

    /// <summary>silk_decode_frame: decodes (or conceals) one frame into output[0..FrameLength).</summary>
    public void DecodeFrame(RangeCoder dec, Span<short> output, out int frameSize, int lostFlag, int condCoding)
    {
        var l = FrameLength;
        _ctrlLtpScaleQ14 = 0;
        if (lostFlag == FlagDecodeNormal || (lostFlag == FlagDecodeLbrr && LbrrFlags[NFramesDecoded] == 1))
        {
            DecodeIndices(dec, NFramesDecoded, lostFlag != 0, condCoding);
            DecodePulses(dec, _pulses, SignalType, QuantOffsetType, FrameLength);
            DecodeParameters(condCoding);
            DecodeCore(output, _pulses);
            var mvLen = LtpMemLength - FrameLength;
            Array.Copy(OutBuf, FrameLength, OutBuf, 0, mvLen);
            output[..FrameLength].CopyTo(OutBuf.AsSpan(mvLen));
            Plc(output, false);
            LossCnt = 0;
            PrevSignalType = SignalType;
            FirstFrameAfterReset = false;
        }
        else
        {
            Plc(output, true);
            var mvLen = LtpMemLength - FrameLength;
            Array.Copy(OutBuf, FrameLength, OutBuf, 0, mvLen);
            output[..FrameLength].CopyTo(OutBuf.AsSpan(mvLen));
        }

        Cng(output, l);
        PlcGlueFrames(output, l);
        LagPrev = _ctrlPitchL[NbSubfr - 1];
        frameSize = l;
    }

    /// <summary>silk_decode_indices.</summary>
    public void DecodeIndices(RangeCoder dec, int frameIndex, bool decodeLbrr, int condCoding)
    {
        Span<short> ecIx = stackalloc short[MaxLpcOrder];
        Span<byte> predQ8 = stackalloc byte[MaxLpcOrder];
        int ix;
        if (decodeLbrr || VadFlags[frameIndex] != 0)
        {
            ix = dec.DecodeIcdf(SilkTables.TypeOffsetVadIcdf, 8) + 2;
        }
        else
        {
            ix = dec.DecodeIcdf(SilkTables.TypeOffsetNoVadIcdf, 8);
        }

        SignalType = (sbyte)(ix >> 1);
        QuantOffsetType = (sbyte)(ix & 1);

        if (condCoding == CodeConditionally)
        {
            _gainsIndices[0] = (sbyte)dec.DecodeIcdf(SilkTables.DeltaGainIcdf, 8);
        }
        else
        {
            _gainsIndices[0] = (sbyte)(dec.DecodeIcdf(SilkTables.GainIcdf.AsSpan(SignalType * 8, 8), 8) << 3);
            _gainsIndices[0] += (sbyte)dec.DecodeIcdf(SilkTables.Uniform8Icdf, 8);
        }

        for (var i = 1; i < NbSubfr; i++)
        {
            _gainsIndices[i] = (sbyte)dec.DecodeIcdf(SilkTables.DeltaGainIcdf, 8);
        }

        var cb = _nlsfCb!;
        _nlsfIndices[0] = (sbyte)dec.DecodeIcdf(cb.Cb1Icdf.AsSpan((SignalType >> 1) * cb.NVectors), 8);
        SilkDsp.NlsfUnpack(ecIx, predQ8, cb, _nlsfIndices[0]);
        for (var i = 0; i < cb.Order; i++)
        {
            ix = dec.DecodeIcdf(cb.EcIcdf.AsSpan(ecIx[i]), 8);
            if (ix == 0)
            {
                ix -= dec.DecodeIcdf(SilkTables.NlsfExtIcdf, 8);
            }
            else if (ix == 2 * SilkDsp.NlsfQuantMaxAmplitude)
            {
                ix += dec.DecodeIcdf(SilkTables.NlsfExtIcdf, 8);
            }

            _nlsfIndices[i + 1] = (sbyte)(ix - SilkDsp.NlsfQuantMaxAmplitude);
        }

        _nlsfInterpCoefQ2 = NbSubfr == MaxNbSubfr ? (sbyte)dec.DecodeIcdf(SilkTables.NlsfInterpolationFactorIcdf, 8) : (sbyte)4;

        if (SignalType == TypeVoiced)
        {
            var decodeAbsoluteLagIndex = true;
            if (condCoding == CodeConditionally && _ecPrevSignalType == TypeVoiced)
            {
                int deltaLagIndex = (short)dec.DecodeIcdf(SilkTables.PitchDeltaIcdf, 8);
                if (deltaLagIndex > 0)
                {
                    deltaLagIndex -= 9;
                    _lagIndex = (short)(_ecPrevLagIndex + deltaLagIndex);
                    decodeAbsoluteLagIndex = false;
                }
            }

            if (decodeAbsoluteLagIndex)
            {
                _lagIndex = (short)(dec.DecodeIcdf(SilkTables.PitchLagIcdf, 8) * (FsKhz >> 1));
                _lagIndex += (short)dec.DecodeIcdf(_pitchLagLowBitsIcdf, 8);
            }

            _ecPrevLagIndex = _lagIndex;
            _contourIndex = (sbyte)dec.DecodeIcdf(_pitchContourIcdf, 8);
            _perIndex = (sbyte)dec.DecodeIcdf(SilkTables.LtpPerIndexIcdf, 8);
            for (var k = 0; k < NbSubfr; k++)
            {
                _ltpIndex[k] = (sbyte)dec.DecodeIcdf(SilkTables.LtpGainIcdfPtrs[_perIndex], 8);
            }

            _ltpScaleIndex = condCoding == CodeIndependently ? (sbyte)dec.DecodeIcdf(SilkTables.LtpScaleIcdf, 8) : (sbyte)0;
        }

        _ecPrevSignalType = SignalType;
        _seed = (sbyte)dec.DecodeIcdf(SilkTables.Uniform4Icdf, 8);
    }

    /// <summary>silk_decode_pulses (with silk_shell_decoder and silk_decode_signs).</summary>
    public static void DecodePulses(RangeCoder dec, Span<short> pulses, int signalType, int quantOffsetType, int frameLength)
    {
        const int maxShellBlocks = MaxFrameLength / ShellCodecFrameLength;
        Span<int> sumPulses = stackalloc int[maxShellBlocks];
        Span<int> nLshifts = stackalloc int[maxShellBlocks];
        var rateLevelIndex = dec.DecodeIcdf(SilkTables.RateLevelsIcdf.AsSpan((signalType >> 1) * 9, 9), 8);
        var iter = frameLength >> Log2ShellCodecFrameLength;
        if (iter * ShellCodecFrameLength < frameLength)
        {
            iter++;
        }

        var ppb = SilkTables.PulsesPerBlockIcdf;
        for (var i = 0; i < iter; i++)
        {
            nLshifts[i] = 0;
            sumPulses[i] = dec.DecodeIcdf(ppb.AsSpan(rateLevelIndex * 18, 18), 8);
            while (sumPulses[i] == SilkMaxPulses + 1)
            {
                nLshifts[i]++;
                sumPulses[i] = dec.DecodeIcdf(ppb.AsSpan(((NRateLevels - 1) * 18) + (nLshifts[i] == 10 ? 1 : 0)), 8);
            }
        }

        for (var i = 0; i < iter; i++)
        {
            var block = pulses.Slice(i * ShellCodecFrameLength, ShellCodecFrameLength);
            if (sumPulses[i] > 0)
            {
                ShellDecoder(block, dec, sumPulses[i]);
            }
            else
            {
                block.Clear();
            }
        }

        for (var i = 0; i < iter; i++)
        {
            if (nLshifts[i] > 0)
            {
                var nLs = nLshifts[i];
                var block = pulses.Slice(i * ShellCodecFrameLength, ShellCodecFrameLength);
                for (var k = 0; k < ShellCodecFrameLength; k++)
                {
                    int absQ = block[k];
                    for (var j = 0; j < nLs; j++)
                    {
                        absQ <<= 1;
                        absQ += dec.DecodeIcdf(SilkTables.LsbIcdf, 8);
                    }

                    block[k] = (short)absQ;
                }

                sumPulses[i] |= nLs << 5;
            }
        }

        // silk_decode_signs
        Span<byte> icdf = stackalloc byte[2];
        icdf[1] = 0;
        var signBase = 7 * (quantOffsetType + (signalType << 1));
        var length = (frameLength + (ShellCodecFrameLength / 2)) >> Log2ShellCodecFrameLength;
        for (var i = 0; i < length; i++)
        {
            var p = sumPulses[i];
            if (p > 0)
            {
                icdf[0] = SilkTables.SignIcdf[signBase + Math.Min(p & 0x1F, 6)];
                var q = i * ShellCodecFrameLength;
                for (var j = 0; j < ShellCodecFrameLength; j++)
                {
                    if (pulses[q + j] > 0)
                    {
                        pulses[q + j] *= (short)((dec.DecodeIcdf(icdf, 8) << 1) - 1);
                    }
                }
            }
        }
    }

    private static void DecodeSplit(Span<short> child, int index, RangeCoder dec, int p, byte[] shellTable)
    {
        if (p > 0)
        {
            child[index] = (short)dec.DecodeIcdf(shellTable.AsSpan(SilkTables.ShellCodeTableOffsets[p]), 8);
            child[index + 1] = (short)(p - child[index]);
        }
        else
        {
            child[index] = 0;
            child[index + 1] = 0;
        }
    }

    /// <summary>silk_shell_decoder.</summary>
    private static void ShellDecoder(Span<short> pulses0, RangeCoder dec, int pulses4)
    {
        Span<short> pulses3 = stackalloc short[2];
        Span<short> pulses2 = stackalloc short[4];
        Span<short> pulses1 = stackalloc short[8];
        var t0 = SilkTables.ShellCodeTable0;
        var t1 = SilkTables.ShellCodeTable1;
        var t2 = SilkTables.ShellCodeTable2;
        var t3 = SilkTables.ShellCodeTable3;
        DecodeSplit(pulses3, 0, dec, pulses4, t3);
        DecodeSplit(pulses2, 0, dec, pulses3[0], t2);
        DecodeSplit(pulses1, 0, dec, pulses2[0], t1);
        DecodeSplit(pulses0, 0, dec, pulses1[0], t0);
        DecodeSplit(pulses0, 2, dec, pulses1[1], t0);
        DecodeSplit(pulses1, 2, dec, pulses2[1], t1);
        DecodeSplit(pulses0, 4, dec, pulses1[2], t0);
        DecodeSplit(pulses0, 6, dec, pulses1[3], t0);
        DecodeSplit(pulses2, 2, dec, pulses3[1], t2);
        DecodeSplit(pulses1, 4, dec, pulses2[2], t1);
        DecodeSplit(pulses0, 8, dec, pulses1[4], t0);
        DecodeSplit(pulses0, 10, dec, pulses1[5], t0);
        DecodeSplit(pulses1, 6, dec, pulses2[3], t1);
        DecodeSplit(pulses0, 12, dec, pulses1[6], t0);
        DecodeSplit(pulses0, 14, dec, pulses1[7], t0);
    }

    /// <summary>silk_decode_parameters.</summary>
    private void DecodeParameters(int condCoding)
    {
        Span<short> nlsfQ15 = stackalloc short[MaxLpcOrder];
        Span<short> nlsf0Q15 = stackalloc short[MaxLpcOrder];
        SilkDsp.GainsDequant(_ctrlGainsQ16, _gainsIndices, ref LastGainIndex, condCoding == CodeConditionally, NbSubfr);

        SilkDsp.NlsfDecode(nlsfQ15, _nlsfIndices, _nlsfCb!);
        var predCoef1 = _ctrlPredCoefQ12.AsSpan(MaxLpcOrder, MaxLpcOrder);
        var predCoef0 = _ctrlPredCoefQ12.AsSpan(0, MaxLpcOrder);
        SilkDsp.Nlsf2A(predCoef1, nlsfQ15, LpcOrder);
        if (FirstFrameAfterReset)
        {
            _nlsfInterpCoefQ2 = 4;
        }

        if (_nlsfInterpCoefQ2 < 4)
        {
            for (var i = 0; i < LpcOrder; i++)
            {
                nlsf0Q15[i] = (short)(PrevNlsfQ15[i] + ((_nlsfInterpCoefQ2 * (nlsfQ15[i] - PrevNlsfQ15[i])) >> 2));
            }

            SilkDsp.Nlsf2A(predCoef0, nlsf0Q15, LpcOrder);
        }
        else
        {
            predCoef1[..LpcOrder].CopyTo(predCoef0);
        }

        nlsfQ15[..LpcOrder].CopyTo(PrevNlsfQ15);
        if (LossCnt != 0)
        {
            SilkDsp.BwExpander(predCoef0, LpcOrder, BweAfterLossQ16);
            SilkDsp.BwExpander(predCoef1, LpcOrder, BweAfterLossQ16);
        }

        if (SignalType == TypeVoiced)
        {
            SilkDsp.DecodePitch(_lagIndex, _contourIndex, _ctrlPitchL, FsKhz, NbSubfr);
            var cbk = SilkTables.LtpVqPtrsQ7[_perIndex];
            for (var k = 0; k < NbSubfr; k++)
            {
                var ix = _ltpIndex[k];
                for (var i = 0; i < LtpOrder; i++)
                {
                    _ctrlLtpCoefQ14[(k * LtpOrder) + i] = (short)(cbk[(ix * LtpOrder) + i] << 7);
                }
            }

            _ctrlLtpScaleQ14 = SilkTables.LtpScalesTableQ14[_ltpScaleIndex];
        }
        else
        {
            Array.Clear(_ctrlPitchL, 0, NbSubfr);
            Array.Clear(_ctrlLtpCoefQ14, 0, LtpOrder * NbSubfr);
            _perIndex = 0;
            _ctrlLtpScaleQ14 = 0;
        }
    }

    /// <summary>silk_decode_core: inverse NSQ.</summary>
    private void DecodeCore(Span<short> xq, ReadOnlySpan<short> pulses)
    {
        Span<short> aQ12Tmp = stackalloc short[MaxLpcOrder];
        var sLtp = _sLtp;
        var sLtpQ15 = _sLtpQ15;
        var resQ14 = _resQ14;
        var sLpcQ14 = _sLpcQ14;
        var lag = 0;
        int offsetQ10 = SilkTables.QuantizationOffsetsQ10[((SignalType >> 1) * 2) + QuantOffsetType];
        var nlsfInterpolationFlag = _nlsfInterpCoefQ2 < (1 << 2);

        var randSeed = (int)_seed;
        for (var i = 0; i < FrameLength; i++)
        {
            randSeed = RAND(randSeed);
            ExcQ14[i] = pulses[i] << 14;
            if (ExcQ14[i] > 0)
            {
                ExcQ14[i] -= QuantLevelAdjustQ10 << 4;
            }
            else if (ExcQ14[i] < 0)
            {
                ExcQ14[i] += QuantLevelAdjustQ10 << 4;
            }

            ExcQ14[i] += offsetQ10 << 4;
            if (randSeed < 0)
            {
                ExcQ14[i] = -ExcQ14[i];
            }

            randSeed += pulses[i];
        }

        Array.Copy(SLpcQ14Buf, sLpcQ14, MaxLpcOrder);
        var pexc = 0;
        var pxq = 0;
        var sLtpBufIdx = LtpMemLength;
        for (var k = 0; k < NbSubfr; k++)
        {
            var presIsExc = false;
            var aQ12 = _ctrlPredCoefQ12.AsSpan((k >> 1) * MaxLpcOrder, MaxLpcOrder);
            aQ12[..LpcOrder].CopyTo(aQ12Tmp);
            var bOffset = k * LtpOrder;
            int signalType = SignalType;
            var gainQ10 = _ctrlGainsQ16[k] >> 6;
            var invGainQ31 = INVERSE32_varQ(_ctrlGainsQ16[k], 47);
            int gainAdjQ16;
            if (_ctrlGainsQ16[k] != PrevGainQ16)
            {
                gainAdjQ16 = DIV32_varQ(PrevGainQ16, _ctrlGainsQ16[k], 16);
                for (var i = 0; i < MaxLpcOrder; i++)
                {
                    sLpcQ14[i] = SMULWW(gainAdjQ16, sLpcQ14[i]);
                }
            }
            else
            {
                gainAdjQ16 = 1 << 16;
            }

            PrevGainQ16 = _ctrlGainsQ16[k];

            if (LossCnt != 0 && PrevSignalType == TypeVoiced && SignalType != TypeVoiced && k < MaxNbSubfr / 2)
            {
                Array.Clear(_ctrlLtpCoefQ14, bOffset, LtpOrder);
                _ctrlLtpCoefQ14[bOffset + (LtpOrder / 2)] = 4096; // SILK_FIX_CONST(0.25, 14)
                signalType = TypeVoiced;
                _ctrlPitchL[k] = LagPrev;
            }

            if (signalType == TypeVoiced)
            {
                lag = _ctrlPitchL[k];
                if (k == 0 || (k == 2 && nlsfInterpolationFlag))
                {
                    var startIdx = LtpMemLength - lag - LpcOrder - (LtpOrder / 2);
                    if (k == 2)
                    {
                        xq[..(2 * SubfrLength)].CopyTo(OutBuf.AsSpan(LtpMemLength));
                    }

                    SilkDsp.LpcAnalysisFilter(sLtp.AsSpan(startIdx), OutBuf.AsSpan(startIdx + (k * SubfrLength)), aQ12, LtpMemLength - startIdx, LpcOrder);
                    if (k == 0)
                    {
                        invGainQ31 = SMULWB(invGainQ31, _ctrlLtpScaleQ14) << 2;
                    }

                    for (var i = 0; i < lag + (LtpOrder / 2); i++)
                    {
                        sLtpQ15[sLtpBufIdx - i - 1] = SMULWB(invGainQ31, sLtp[LtpMemLength - i - 1]);
                    }
                }
                else if (gainAdjQ16 != 1 << 16)
                {
                    for (var i = 0; i < lag + (LtpOrder / 2); i++)
                    {
                        sLtpQ15[sLtpBufIdx - i - 1] = SMULWW(gainAdjQ16, sLtpQ15[sLtpBufIdx - i - 1]);
                    }
                }
            }

            if (signalType == TypeVoiced)
            {
                var predLag = sLtpBufIdx - lag + (LtpOrder / 2);
                var b = _ctrlLtpCoefQ14;
                for (var i = 0; i < SubfrLength; i++)
                {
                    var ltpPredQ13 = 2;
                    ltpPredQ13 = SMLAWB(ltpPredQ13, sLtpQ15[predLag], b[bOffset]);
                    ltpPredQ13 = SMLAWB(ltpPredQ13, sLtpQ15[predLag - 1], b[bOffset + 1]);
                    ltpPredQ13 = SMLAWB(ltpPredQ13, sLtpQ15[predLag - 2], b[bOffset + 2]);
                    ltpPredQ13 = SMLAWB(ltpPredQ13, sLtpQ15[predLag - 3], b[bOffset + 3]);
                    ltpPredQ13 = SMLAWB(ltpPredQ13, sLtpQ15[predLag - 4], b[bOffset + 4]);
                    predLag++;
                    resQ14[i] = ExcQ14[pexc + i] + (ltpPredQ13 << 1);
                    sLtpQ15[sLtpBufIdx] = resQ14[i] << 1;
                    sLtpBufIdx++;
                }
            }
            else
            {
                presIsExc = true;
            }

            var pres = presIsExc ? ExcQ14 : resQ14;
            var presOffset = presIsExc ? pexc : 0;
            for (var i = 0; i < SubfrLength; i++)
            {
                var lpcPredQ10 = LpcOrder >> 1;
                for (var j = 0; j < LpcOrder; j++)
                {
                    lpcPredQ10 = SMLAWB(lpcPredQ10, sLpcQ14[MaxLpcOrder + i - j - 1], aQ12Tmp[j]);
                }

                sLpcQ14[MaxLpcOrder + i] = ADD_SAT32(pres[presOffset + i], LSHIFT_SAT32(lpcPredQ10, 4));
                xq[pxq + i] = (short)SAT16(RSHIFT_ROUND(SMULWW(sLpcQ14[MaxLpcOrder + i], gainQ10), 8));
            }

            Array.Copy(sLpcQ14, SubfrLength, sLpcQ14, 0, MaxLpcOrder);
            pexc += SubfrLength;
            pxq += SubfrLength;
        }

        Array.Copy(sLpcQ14, SLpcQ14Buf, MaxLpcOrder);
    }

    // ---------------- PLC ----------------

    private void PlcReset()
    {
        _plcPitchLQ8 = FrameLength << (8 - 1);
        _plcPrevGainQ16[0] = 1 << 16;
        _plcPrevGainQ16[1] = 1 << 16;
        _plcSubfrLength = 20;
        _plcNbSubfr = 2;
    }

    private void Plc(Span<short> frame, bool lost)
    {
        if (FsKhz != _plcFsKhz)
        {
            PlcReset();
            _plcFsKhz = FsKhz;
        }

        if (lost)
        {
            PlcConceal(frame);
            LossCnt++;
        }
        else
        {
            PlcUpdate();
        }
    }

    private void PlcUpdate()
    {
        PrevSignalType = SignalType;
        var ltpGainQ14 = 0;
        if (SignalType == TypeVoiced)
        {
            for (var j = 0; j * SubfrLength < _ctrlPitchL[NbSubfr - 1]; j++)
            {
                if (j == NbSubfr)
                {
                    break;
                }

                var tempLtpGainQ14 = 0;
                for (var i = 0; i < LtpOrder; i++)
                {
                    tempLtpGainQ14 += _ctrlLtpCoefQ14[((NbSubfr - 1 - j) * LtpOrder) + i];
                }

                if (tempLtpGainQ14 > ltpGainQ14)
                {
                    ltpGainQ14 = tempLtpGainQ14;
                    Array.Copy(_ctrlLtpCoefQ14, (NbSubfr - 1 - j) * LtpOrder, _plcLtpCoefQ14, 0, LtpOrder);
                    _plcPitchLQ8 = _ctrlPitchL[NbSubfr - 1 - j] << 8;
                }
            }

            Array.Clear(_plcLtpCoefQ14);
            _plcLtpCoefQ14[LtpOrder / 2] = (short)ltpGainQ14;
            if (ltpGainQ14 < VPitchGainStartMinQ14)
            {
                var tmp = VPitchGainStartMinQ14 << 10;
                var scaleQ10 = tmp / Math.Max(ltpGainQ14, 1);
                for (var i = 0; i < LtpOrder; i++)
                {
                    _plcLtpCoefQ14[i] = (short)(SMULBB(_plcLtpCoefQ14[i], scaleQ10) >> 10);
                }
            }
            else if (ltpGainQ14 > VPitchGainStartMaxQ14)
            {
                var tmp = VPitchGainStartMaxQ14 << 14;
                var scaleQ14 = tmp / Math.Max(ltpGainQ14, 1);
                for (var i = 0; i < LtpOrder; i++)
                {
                    _plcLtpCoefQ14[i] = (short)(SMULBB(_plcLtpCoefQ14[i], scaleQ14) >> 14);
                }
            }
        }
        else
        {
            _plcPitchLQ8 = SMULBB(FsKhz, 18) << 8;
            Array.Clear(_plcLtpCoefQ14);
        }

        Array.Copy(_ctrlPredCoefQ12, MaxLpcOrder, _plcPrevLpcQ12, 0, LpcOrder);
        _plcPrevLtpScaleQ14 = (short)_ctrlLtpScaleQ14;
        Array.Copy(_ctrlGainsQ16, NbSubfr - 2, _plcPrevGainQ16, 0, 2);
        _plcSubfrLength = SubfrLength;
        _plcNbSubfr = NbSubfr;
    }

    private void PlcEnergy(out int energy1, out int shift1, out int energy2, out int shift2, ReadOnlySpan<int> prevGainQ10)
    {
        Span<short> excBuf = stackalloc short[2 * MaxSubFrameLength];
        for (var k = 0; k < 2; k++)
        {
            for (var i = 0; i < SubfrLength; i++)
            {
                excBuf[(k * SubfrLength) + i] = (short)SAT16(SMULWW(ExcQ14[i + ((k + NbSubfr - 2) * SubfrLength)], prevGainQ10[k]) >> 8);
            }
        }

        SilkDsp.SumSqrShift(out energy1, out shift1, excBuf, SubfrLength);
        SilkDsp.SumSqrShift(out energy2, out shift2, excBuf[SubfrLength..], SubfrLength);
    }

    private void PlcConceal(Span<short> frame)
    {
        Span<short> aQ12 = stackalloc short[MaxLpcOrder];
        Span<int> prevGainQ10 = stackalloc int[2];
        var sLtp = _sLtp;
        var sLtpQ14 = _sLtpQ15;
        prevGainQ10[0] = _plcPrevGainQ16[0] >> 6;
        prevGainQ10[1] = _plcPrevGainQ16[1] >> 6;
        if (FirstFrameAfterReset)
        {
            Array.Clear(_plcPrevLpcQ12);
        }

        PlcEnergy(out var energy1, out var shift1, out var energy2, out var shift2, prevGainQ10);
        int randOffset;
        if ((energy1 >> shift2) < (energy2 >> shift1))
        {
            randOffset = Math.Max(0, ((_plcNbSubfr - 1) * _plcSubfrLength) - RandBufSize);
        }
        else
        {
            randOffset = Math.Max(0, (_plcNbSubfr * _plcSubfrLength) - RandBufSize);
        }

        var b = _plcLtpCoefQ14;
        var randScaleQ14 = _plcRandScaleQ14;
        int harmGainQ15 = HarmAttQ15[Math.Min(1, LossCnt)];
        int randGainQ15 = PrevSignalType == TypeVoiced ? PlcRandAttenuateVQ15[Math.Min(1, LossCnt)] : PlcRandAttenuateUvQ15[Math.Min(1, LossCnt)];

        SilkDsp.BwExpander(_plcPrevLpcQ12, LpcOrder, PlcBweCoefQ16);
        _plcPrevLpcQ12.AsSpan(0, LpcOrder).CopyTo(aQ12);

        if (LossCnt == 0)
        {
            randScaleQ14 = 1 << 14;
            if (PrevSignalType == TypeVoiced)
            {
                for (var i = 0; i < LtpOrder; i++)
                {
                    randScaleQ14 -= b[i];
                }

                randScaleQ14 = Math.Max((short)3277, randScaleQ14);
                randScaleQ14 = (short)(SMULBB(randScaleQ14, _plcPrevLtpScaleQ14) >> 14);
            }
            else
            {
                var invGainQ30 = SilkDsp.LpcInversePredGain(_plcPrevLpcQ12, LpcOrder);
                var downScaleQ30 = Math.Min((1 << 30) >> Log2InvLpcGainHighThres, invGainQ30);
                downScaleQ30 = Math.Max((1 << 30) >> Log2InvLpcGainLowThres, downScaleQ30);
                downScaleQ30 <<= Log2InvLpcGainHighThres;
                randGainQ15 = SMULWB(downScaleQ30, randGainQ15) >> 14;
            }
        }

        var randSeed = _plcRandSeed;
        var lag = RSHIFT_ROUND(_plcPitchLQ8, 8);
        var sLtpBufIdx = LtpMemLength;

        var idx = LtpMemLength - lag - LpcOrder - (LtpOrder / 2);
        SilkDsp.LpcAnalysisFilter(sLtp.AsSpan(idx), OutBuf.AsSpan(idx), aQ12, LtpMemLength - idx, LpcOrder);
        var invGainQ30b = INVERSE32_varQ(_plcPrevGainQ16[1], 46);
        invGainQ30b = Math.Min(invGainQ30b, int.MaxValue >> 1);
        for (var i = idx + LpcOrder; i < LtpMemLength; i++)
        {
            sLtpQ14[i] = SMULWB(invGainQ30b, sLtp[i]);
        }

        for (var k = 0; k < NbSubfr; k++)
        {
            var predLag = sLtpBufIdx - lag + (LtpOrder / 2);
            for (var i = 0; i < SubfrLength; i++)
            {
                var ltpPredQ12 = 2;
                ltpPredQ12 = SMLAWB(ltpPredQ12, sLtpQ14[predLag], b[0]);
                ltpPredQ12 = SMLAWB(ltpPredQ12, sLtpQ14[predLag - 1], b[1]);
                ltpPredQ12 = SMLAWB(ltpPredQ12, sLtpQ14[predLag - 2], b[2]);
                ltpPredQ12 = SMLAWB(ltpPredQ12, sLtpQ14[predLag - 3], b[3]);
                ltpPredQ12 = SMLAWB(ltpPredQ12, sLtpQ14[predLag - 4], b[4]);
                predLag++;
                randSeed = RAND(randSeed);
                var ri = (randSeed >> 25) & RandBufMask;
                sLtpQ14[sLtpBufIdx] = SMLAWB(ltpPredQ12, ExcQ14[randOffset + ri], randScaleQ14) << 2;
                sLtpBufIdx++;
            }

            for (var j = 0; j < LtpOrder; j++)
            {
                b[j] = (short)(SMULBB(harmGainQ15, b[j]) >> 15);
            }

            randScaleQ14 = (short)(SMULBB(randScaleQ14, randGainQ15) >> 15);
            _plcPitchLQ8 = SMLAWB(_plcPitchLQ8, _plcPitchLQ8, PitchDriftFacQ16);
            _plcPitchLQ8 = Math.Min(_plcPitchLQ8, SMULBB(MaxPitchLagMs, FsKhz) << 8);
            lag = RSHIFT_ROUND(_plcPitchLQ8, 8);
        }

        var sLpcOffset = LtpMemLength - MaxLpcOrder;
        Array.Copy(SLpcQ14Buf, 0, sLtpQ14, sLpcOffset, MaxLpcOrder);
        for (var i = 0; i < FrameLength; i++)
        {
            var lpcPredQ10 = LpcOrder >> 1;
            for (var j = 0; j < LpcOrder; j++)
            {
                lpcPredQ10 = SMLAWB(lpcPredQ10, sLtpQ14[sLpcOffset + MaxLpcOrder + i - j - 1], aQ12[j]);
            }

            var pos = sLpcOffset + MaxLpcOrder + i;
            sLtpQ14[pos] = ADD_SAT32(sLtpQ14[pos], LSHIFT_SAT32(lpcPredQ10, 4));
            frame[i] = (short)SAT16(RSHIFT_ROUND(SMULWW(sLtpQ14[pos], prevGainQ10[1]), 8));
        }

        Array.Copy(sLtpQ14, sLpcOffset + FrameLength, SLpcQ14Buf, 0, MaxLpcOrder);
        _plcRandSeed = randSeed;
        _plcRandScaleQ14 = randScaleQ14;
        for (var i = 0; i < MaxNbSubfr; i++)
        {
            _ctrlPitchL[i] = lag;
        }
    }

    private void PlcGlueFrames(Span<short> frame, int length)
    {
        if (LossCnt != 0)
        {
            SilkDsp.SumSqrShift(out _plcConcEnergy, out _plcConcEnergyShift, frame, length);
            _plcLastFrameLost = true;
        }
        else
        {
            if (_plcLastFrameLost)
            {
                SilkDsp.SumSqrShift(out var energy, out var energyShift, frame, length);
                if (energyShift > _plcConcEnergyShift)
                {
                    _plcConcEnergy >>= energyShift - _plcConcEnergyShift;
                }
                else if (energyShift < _plcConcEnergyShift)
                {
                    energy >>= _plcConcEnergyShift - energyShift;
                }

                if (energy > _plcConcEnergy)
                {
                    var lz = CLZ32(_plcConcEnergy) - 1;
                    _plcConcEnergy = LSHIFT(_plcConcEnergy, lz);
                    energy >>= Math.Max(24 - lz, 0);
                    var fracQ24 = _plcConcEnergy / Math.Max(energy, 1);
                    var gainQ16 = SQRT_APPROX(fracQ24) << 4;
                    var slopeQ16 = ((1 << 16) - gainQ16) / length;
                    slopeQ16 <<= 2;
                    for (var i = 0; i < length; i++)
                    {
                        frame[i] = (short)SMULWB(gainQ16, frame[i]);
                        gainQ16 += slopeQ16;
                        if (gainQ16 > 1 << 16)
                        {
                            break;
                        }
                    }
                }
            }

            _plcLastFrameLost = false;
        }
    }

    // ---------------- CNG ----------------

    private void CngReset()
    {
        var nlsfStepQ15 = Int16Max / (LpcOrder + 1);
        var nlsfAccQ15 = 0;
        for (var i = 0; i < LpcOrder; i++)
        {
            nlsfAccQ15 += nlsfStepQ15;
            _cngSmthNlsfQ15[i] = (short)nlsfAccQ15;
        }

        _cngSmthGainQ16 = 0;
        _cngRandSeed = 3176576;
    }

    private void Cng(Span<short> frame, int length)
    {
        if (FsKhz != _cngFsKhz)
        {
            CngReset();
            _cngFsKhz = FsKhz;
        }

        if (LossCnt == 0 && PrevSignalType == TypeNoVoiceActivity)
        {
            for (var i = 0; i < LpcOrder; i++)
            {
                _cngSmthNlsfQ15[i] += (short)SMULWB(PrevNlsfQ15[i] - _cngSmthNlsfQ15[i], CngNlsfSmthQ16);
            }

            var maxGainQ16 = 0;
            var subfr = 0;
            for (var i = 0; i < NbSubfr; i++)
            {
                if (_ctrlGainsQ16[i] > maxGainQ16)
                {
                    maxGainQ16 = _ctrlGainsQ16[i];
                    subfr = i;
                }
            }

            Array.Copy(_cngExcBufQ14, 0, _cngExcBufQ14, SubfrLength, (NbSubfr - 1) * SubfrLength);
            Array.Copy(ExcQ14, subfr * SubfrLength, _cngExcBufQ14, 0, SubfrLength);
            for (var i = 0; i < NbSubfr; i++)
            {
                _cngSmthGainQ16 += SMULWB(_ctrlGainsQ16[i] - _cngSmthGainQ16, CngGainSmthQ16);
                if (SMULWW(_cngSmthGainQ16, CngGainSmthThresholdQ16) > _ctrlGainsQ16[i])
                {
                    _cngSmthGainQ16 = _ctrlGainsQ16[i];
                }
            }
        }

        if (LossCnt != 0)
        {
            Span<short> aQ12 = stackalloc short[MaxLpcOrder];
            var cngSig = _cngSigQ14;
            var gainQ16 = SMULWW(_plcRandScaleQ14, _plcPrevGainQ16[1]);
            if (gainQ16 >= (1 << 21) || _cngSmthGainQ16 > (1 << 23))
            {
                gainQ16 = SMULTT(gainQ16, gainQ16);
                gainQ16 = SMULTT(_cngSmthGainQ16, _cngSmthGainQ16) - LSHIFT(gainQ16, 5);
                gainQ16 = LSHIFT(SQRT_APPROX(gainQ16), 16);
            }
            else
            {
                gainQ16 = SMULWW(gainQ16, gainQ16);
                gainQ16 = SMULWW(_cngSmthGainQ16, _cngSmthGainQ16) - LSHIFT(gainQ16, 5);
                gainQ16 = LSHIFT(SQRT_APPROX(gainQ16), 8);
            }

            var gainQ10 = gainQ16 >> 6;

            // silk_CNG_exc
            var excMask = CngBufMaskMax;
            while (excMask > length)
            {
                excMask >>= 1;
            }

            var seed = _cngRandSeed;
            for (var i = 0; i < length; i++)
            {
                seed = RAND(seed);
                var ix = (seed >> 24) & excMask;
                cngSig[MaxLpcOrder + i] = _cngExcBufQ14[ix];
            }

            _cngRandSeed = seed;

            SilkDsp.Nlsf2A(aQ12, _cngSmthNlsfQ15, LpcOrder);
            Array.Copy(_cngSynthState, cngSig, MaxLpcOrder);
            for (var i = 0; i < length; i++)
            {
                var lpcPredQ10 = LpcOrder >> 1;
                for (var j = 0; j < LpcOrder; j++)
                {
                    lpcPredQ10 = SMLAWB(lpcPredQ10, cngSig[MaxLpcOrder + i - j - 1], aQ12[j]);
                }

                cngSig[MaxLpcOrder + i] = ADD_SAT32(cngSig[MaxLpcOrder + i], LSHIFT_SAT32(lpcPredQ10, 4));
                frame[i] = ADD_SAT16(frame[i], SAT16(RSHIFT_ROUND(SMULWW(cngSig[MaxLpcOrder + i], gainQ10), 8)));
            }

            Array.Copy(cngSig, length, _cngSynthState, 0, MaxLpcOrder);
        }
        else
        {
            Array.Clear(_cngSynthState, 0, LpcOrder);
        }
    }

    public int GetLastPitchLagAt48k()
    {
        if (PrevSignalType != TypeVoiced)
        {
            return 0;
        }

        ReadOnlySpan<int> multTab = [6, 4, 3];
        return LagPrev * multTab[(FsKhz - 8) >> 2];
    }
}
