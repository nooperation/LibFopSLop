// Port of libopus 1.6.1 silk/enc_API.c, init_encoder.c, control_codec.c, control_audio_bandwidth.c, control_SNR.c,
// LP_variable_cutoff.c, HP_variable_cutoff.c, encode_indices.c, process_NLSFs.c and silk/float/encode_frame_FLP.c,
// find_pitch_lags_FLP.c, noise_shape_analysis_FLP.c, find_pred_coefs_FLP.c, find_LPC_FLP.c, process_gains_FLP.c,
// LTP_scale_ctrl_FLP.c and wrappers_FLP.c (see docs/opus-upstream.md).
// Copyright (c) 2006-2011 Skype Limited.
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE-Opus.txt)

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static LibFopSLop.Opus.SilkMath;

namespace LibFopSLop.Opus;

/// <summary>silk_EncControlStruct.</summary>
internal sealed class SilkEncControl
{
    public int NChannelsApi;
    public int NChannelsInternal;
    public int ApiSampleRate;
    public int MaxInternalSampleRate;
    public int MinInternalSampleRate;
    public int DesiredInternalSampleRate;
    public int PayloadSizeMs;
    public int BitRate;
    public int PacketLossPercentage;
    public int Complexity;
    public int UseInBandFec;
    public int UseDred;
    public int LbrrCoded;
    public int UseDtx;
    public int UseCbr;
    public int MaxBits;
    public int ToMono;
    public int OpusCanSwitch;
    public int ReducedDependency;
    public int InternalSampleRate;
    public int AllowBandwidthSwitch;
    public int InWbModeWithoutVariableLp;
    public int StereoWidthQ14;
    public int SwitchReady;
    public int SignalType;
    public int Offset;

    public void CopyFrom(SilkEncControl o)
    {
        NChannelsApi = o.NChannelsApi;
        NChannelsInternal = o.NChannelsInternal;
        ApiSampleRate = o.ApiSampleRate;
        MaxInternalSampleRate = o.MaxInternalSampleRate;
        MinInternalSampleRate = o.MinInternalSampleRate;
        DesiredInternalSampleRate = o.DesiredInternalSampleRate;
        PayloadSizeMs = o.PayloadSizeMs;
        BitRate = o.BitRate;
        PacketLossPercentage = o.PacketLossPercentage;
        Complexity = o.Complexity;
        UseInBandFec = o.UseInBandFec;
        UseDred = o.UseDred;
        LbrrCoded = o.LbrrCoded;
        UseDtx = o.UseDtx;
        UseCbr = o.UseCbr;
        MaxBits = o.MaxBits;
        ToMono = o.ToMono;
        OpusCanSwitch = o.OpusCanSwitch;
        ReducedDependency = o.ReducedDependency;
        InternalSampleRate = o.InternalSampleRate;
        AllowBandwidthSwitch = o.AllowBandwidthSwitch;
        InWbModeWithoutVariableLp = o.InWbModeWithoutVariableLp;
        StereoWidthQ14 = o.StereoWidthQ14;
        SwitchReady = o.SwitchReady;
        SignalType = o.SignalType;
        Offset = o.Offset;
    }
}

/// <summary>silk_LP_state.</summary>
internal sealed class SilkLpState
{
    public readonly int[] InLpState = new int[2];
    public int TransitionFrameNo;
    public int Mode;
    public int SavedFsKhz;

    public void CopyFrom(SilkLpState o)
    {
        InLpState[0] = o.InLpState[0];
        InLpState[1] = o.InLpState[1];
        TransitionFrameNo = o.TransitionFrameNo;
        Mode = o.Mode;
        SavedFsKhz = o.SavedFsKhz;
    }

    public void Clear()
    {
        InLpState[0] = 0;
        InLpState[1] = 0;
        TransitionFrameNo = 0;
        Mode = 0;
        SavedFsKhz = 0;
    }
}

/// <summary>silk_encoder_control_FLP (per-frame analysis results).</summary>
internal sealed unsafe class SilkEncoderControlFlp
{
    public readonly float* Gains;
    public readonly float* PredCoef;
    public readonly float* LtpCoef;
    public float LtpScale;
    public readonly int* PitchL;
    public readonly float* Ar;
    public readonly float* LfMaShp;
    public readonly float* LfArShp;
    public readonly float* Tilt;
    public readonly float* HarmShapeGain;
    public float Lambda;
    public float InputQuality;
    public float CodingQuality;
    public float PredGain;
    public float LtpredCodGain;
    public readonly float* ResNrg;
    public readonly int* GainsUnqQ16;
    public sbyte LastGainIndexPrev;

    private readonly float[] _floats;
    private readonly int[] _ints;

    public SilkEncoderControlFlp()
    {
        const int nb = SilkEncoder.MaxNbSubfr;
        var f = SilkEncoder.Pinned<float>(nb + (2 * SilkEncoder.MaxLpcOrder) + (SilkEncoder.LtpOrder * nb) + (nb * SilkEncoder.MaxShapeLpcOrder) + (5 * nb), out _floats);
        Gains = f;
        PredCoef = Gains + nb;
        LtpCoef = PredCoef + (2 * SilkEncoder.MaxLpcOrder);
        Ar = LtpCoef + (SilkEncoder.LtpOrder * nb);
        LfMaShp = Ar + (nb * SilkEncoder.MaxShapeLpcOrder);
        LfArShp = LfMaShp + nb;
        Tilt = LfArShp + nb;
        HarmShapeGain = Tilt + nb;
        ResNrg = HarmShapeGain + nb;
        var i = SilkEncoder.Pinned<int>(2 * nb, out _ints);
        PitchL = i;
        GainsUnqQ16 = i + nb;
    }
}

/// <summary>silk_encoder_state_FLP: one SILK channel.</summary>
internal sealed unsafe class SilkChannelEncoder
{
    private const int TypeNoVoiceActivity = 0;
    private const int TypeUnvoiced = 1;
    private const int TypeVoiced = 2;
    private const int CodeIndependently = 0;
    private const int CodeConditionally = 2;
    private const int VadNoActivity = 0;
    private const int NbSpeechFramesBeforeDtx = 10;
    private const int MaxConsecutiveDtx = 20;
    private const int LaPitchMs = 2;
    private const int LaShapeMs = SilkEncoder.LaShapeMs;
    private const int LtpMemLengthMs = 20;
    private const int SubFrameLengthMs = 5;
    private const int MaxFrameLengthMs = 20;
    private const int FindPitchLpcWinMs = 20 + (LaPitchMs << 1);
    private const int FindPitchLpcWinMs2Sf = 10 + (LaPitchMs << 1);
    private const int MinLpcOrder = 10;
    private const int MaxDelDecStates = 4;
    private const int TransitionFrames = 5120 / 20;
    private const int TransitionIntNum = 5;
    private const int NLevelsQGain = 64;
    private const int MaxFindPitchLpcOrder = 16;
    private const int MaxLpcOrder = SilkEncoder.MaxLpcOrder;
    private const int MaxShapeLpcOrder = SilkEncoder.MaxShapeLpcOrder;
    private const int MaxNbSubfr = SilkEncoder.MaxNbSubfr;
    private const int MaxFrameLength = SilkEncoder.MaxFrameLength;
    private const int LtpOrder = SilkEncoder.LtpOrder;
    private const int MaxFramesPerPacket = SilkEncoder.MaxFramesPerPacket;

    private const float FindPitchWhiteNoiseFraction = 1e-3f;
    private const float FindPitchBandwidthExpansion = 0.99f;
    private const float BgSnrDecrDb = 2.0f;
    private const float HarmSnrIncrDb = 2.0f;
    private const float EnergyVariationThresholdQntOffset = 0.6f;
    private const float ShapeWhiteNoiseFraction = 3e-5f;
    private const float BandwidthExpansion = 0.94f;
    private const float HarmonicShaping = 0.3f;
    private const float HighRateOrLowQualityHarmonicShaping = 0.2f;
    private const float HpNoiseCoef = 0.25f;
    private const float HarmHpNoiseCoef = 0.35f;
    private const float LowFreqShaping = 4.0f;
    private const float LowQualityLowFreqShapingDecr = 0.5f;
    private const float SubfrSmthCoef = 0.4f;
    private const float LambdaOffset = 1.2f;
    private const float LambdaSpeechAct = -0.2f;
    private const float LambdaDelayedDecisions = -0.05f;
    private const float LambdaInputQuality = -0.1f;
    private const float LambdaCodingQuality = -0.2f;
    private const float LambdaQuantOffset = 0.8f;
    private const float MaxPredictionPowerGainAfterReset = 1e2f;
    private const int MinQGainDb = 2;

    // silk_encoder_state (sCmn)
    public readonly int[] InHpState = new int[2];
    public int VariableHpSmth1Q15;
    public int VariableHpSmth2Q15;
    public readonly SilkLpState SLp = new();
    public readonly SilkVadState SVad = new();
    public readonly SilkNsqState SNsq = new();
    public readonly short* PrevNlsfqQ15;
    public int SpeechActivityQ8;
    public int AllowBandwidthSwitch;
    public sbyte LbrrPrevLastGainIndex;
    public sbyte PrevSignalType;
    public int PrevLag;
    public int PitchLpcWinLength;
    public int MaxPitchLag;
    public int ApiFsHz;
    public int PrevApiFsHz;
    public int MaxInternalFsHz;
    public int MinInternalFsHz;
    public int DesiredInternalFsHz;
    public int FsKhz;
    public int NbSubfr;
    public int FrameLength;
    public int SubfrLength;
    public int LtpMemLength;
    public int LaPitch;
    public int LaShape;
    public int ShapeWinLength;
    public int TargetRateBps;
    public int PacketSizeMs;
    public int PacketLossPerc;
    public int FrameCounter;
    public int Complexity;
    public int NStatesDelayedDecision;
    public int UseInterpolatedNlsfs;
    public int ShapingLpcOrder;
    public int PredictLpcOrder;
    public int PitchEstimationComplexity;
    public int PitchEstimationLpcOrder;
    public int PitchEstimationThresholdQ16;
    public int SumLogGainQ7;
    public int NlsfMsvqSurvivors;
    public int FirstFrameAfterReset;
    public int ControlledSinceLastPayload;
    public int WarpingQ16;
    public int UseCbr;
    public int PrefillFlag;
    public byte[] PitchLagLowBitsIcdf = SilkTables.Uniform4Icdf;
    public byte[] PitchContourIcdf = SilkTables.PitchContourIcdf;
    public SilkNlsfCodebook NlsfCb = SilkTables.NlsfCbNbMb;
    public readonly int[] InputQualityBandsQ15 = new int[SilkEncoderDsp.VadNBands];
    public int InputTiltQ15;
    public int SnrDbQ7;
    public readonly sbyte[] VadFlags = new sbyte[MaxFramesPerPacket];
    public int LbrrFlag;
    public readonly int[] LbrrFlags = new int[MaxFramesPerPacket];
    public readonly SilkSideInfoIndices Indices = new();
    public readonly sbyte* Pulses;
    public readonly short* InputBuf;
    public int InputBufIx;
    public int NFramesPerPacket;
    public int NFramesEncoded;
    public int NChannelsApi;
    public int NChannelsInternal;
    public int ChannelNb;
    public int FramesSinceOnset;
    public int EcPrevSignalType;
    public short EcPrevLagIndex;
    public readonly SilkResampler ResamplerState = new();
    public int UseDtx;
    public int InDtx;
    public int NoSpeechCounter;
    public int UseInBandFec;
    public int LbrrEnabled;
    public int LbrrGainIncreases;
    public readonly SilkSideInfoIndices[] IndicesLbrr = [new(), new(), new()];
    public readonly sbyte* PulsesLbrr;

    // silk_encoder_state_FLP
    public sbyte ShapeLastGainIndex;
    public float ShapeHarmShapeGainSmth;
    public float ShapeTiltSmth;
    public readonly float* XBuf;
    public float LtpCorr;

    private const int XBufLength = (2 * MaxFrameLength) + (LaShapeMs * 16);
    private const int ResPitchLength = (2 * MaxFrameLength) + (LaPitchMs * 16);

    private readonly short[] _shorts;
    private readonly sbyte[] _sbytes;
    private readonly float[] _floats;
    private readonly float* _resPitch;
    private readonly short[] _vadScratch = new short[MaxFrameLength + (MaxFrameLength / 4)];
    private readonly byte[] _ecBufCopy = new byte[1275];
    private readonly SilkEncoderControlFlp _ctrl = new();
    private readonly SilkNsqState _nsqCopy0 = new();
    private readonly SilkNsqState _nsqCopy1 = new();
    private readonly SilkNsqState _nsqLbrr = new();
    private readonly RangeCoder _rangeCopy = new();
    private readonly RangeCoder _rangeCopy2 = new();

    public SilkChannelEncoder()
    {
        var s = SilkEncoder.Pinned<short>(MaxLpcOrder + MaxFrameLength + 2, out _shorts);
        PrevNlsfqQ15 = s;
        InputBuf = s + MaxLpcOrder;
        var b = SilkEncoder.Pinned<sbyte>(MaxFrameLength * (1 + MaxFramesPerPacket), out _sbytes);
        Pulses = b;
        PulsesLbrr = b + MaxFrameLength;
        var f = SilkEncoder.Pinned<float>(XBufLength + ResPitchLength, out _floats);
        XBuf = f;
        _resPitch = f + XBufLength;
    }

    private static float CMax(float a, float b) => a > b ? a : b;

    private static float CMin(float a, float b) => a < b ? a : b;

    /// <summary>silk_init_encoder: zero the whole state then set the reset defaults.</summary>
    public void InitEncoder()
    {
        InHpState[0] = 0;
        InHpState[1] = 0;
        SLp.Clear();
        SNsq.Clear();
        new Span<short>(PrevNlsfqQ15, MaxLpcOrder).Clear();
        SpeechActivityQ8 = 0;
        AllowBandwidthSwitch = 0;
        LbrrPrevLastGainIndex = 0;
        PrevSignalType = 0;
        PrevLag = 0;
        PitchLpcWinLength = 0;
        MaxPitchLag = 0;
        ApiFsHz = 0;
        PrevApiFsHz = 0;
        MaxInternalFsHz = 0;
        MinInternalFsHz = 0;
        DesiredInternalFsHz = 0;
        FsKhz = 0;
        NbSubfr = 0;
        FrameLength = 0;
        SubfrLength = 0;
        LtpMemLength = 0;
        LaPitch = 0;
        LaShape = 0;
        ShapeWinLength = 0;
        TargetRateBps = 0;
        PacketSizeMs = 0;
        PacketLossPerc = 0;
        FrameCounter = 0;
        Complexity = 0;
        NStatesDelayedDecision = 0;
        UseInterpolatedNlsfs = 0;
        ShapingLpcOrder = 0;
        PredictLpcOrder = 0;
        PitchEstimationComplexity = 0;
        PitchEstimationLpcOrder = 0;
        PitchEstimationThresholdQ16 = 0;
        SumLogGainQ7 = 0;
        NlsfMsvqSurvivors = 0;
        ControlledSinceLastPayload = 0;
        WarpingQ16 = 0;
        UseCbr = 0;
        PrefillFlag = 0;
        PitchLagLowBitsIcdf = SilkTables.Uniform4Icdf;
        PitchContourIcdf = SilkTables.PitchContourIcdf;
        NlsfCb = SilkTables.NlsfCbNbMb;
        Array.Clear(InputQualityBandsQ15);
        InputTiltQ15 = 0;
        SnrDbQ7 = 0;
        Array.Clear(VadFlags);
        LbrrFlag = 0;
        Array.Clear(LbrrFlags);
        Indices.Clear();
        new Span<sbyte>(Pulses, MaxFrameLength * (1 + MaxFramesPerPacket)).Clear();
        new Span<short>(InputBuf, MaxFrameLength + 2).Clear();
        InputBufIx = 0;
        NFramesPerPacket = 0;
        NFramesEncoded = 0;
        NChannelsApi = 0;
        NChannelsInternal = 0;
        ChannelNb = 0;
        FramesSinceOnset = 0;
        EcPrevSignalType = 0;
        EcPrevLagIndex = 0;
        ResamplerState.Clear();
        UseDtx = 0;
        InDtx = 0;
        NoSpeechCounter = 0;
        UseInBandFec = 0;
        LbrrEnabled = 0;
        LbrrGainIncreases = 0;
        foreach (var ix in IndicesLbrr)
        {
            ix.Clear();
        }

        ShapeLastGainIndex = 0;
        ShapeHarmShapeGainSmth = 0;
        ShapeTiltSmth = 0;
        new Span<float>(XBuf, XBufLength).Clear();
        LtpCorr = 0;

        VariableHpSmth1Q15 = LSHIFT(Lin2Log(60 << 16) - (16 << 7), 8);
        VariableHpSmth2Q15 = VariableHpSmth1Q15;
        FirstFrameAfterReset = 1;
        SVad.Init();
    }

    private void ClearShape()
    {
        ShapeLastGainIndex = 0;
        ShapeHarmShapeGainSmth = 0;
        ShapeTiltSmth = 0;
    }

    // ------------------------------------------------------------------ control_codec.c

    /// <summary>silk_control_encoder.</summary>
    public int ControlEncoder(SilkEncControl encControl, int allowBwSwitch, int channelNb, int forceFsKhz, SilkResampler tempResampler)
    {
        var ret = 0;
        UseDtx = encControl.UseDtx;
        UseCbr = encControl.UseCbr;
        ApiFsHz = encControl.ApiSampleRate;
        MaxInternalFsHz = encControl.MaxInternalSampleRate;
        MinInternalFsHz = encControl.MinInternalSampleRate;
        DesiredInternalFsHz = encControl.DesiredInternalSampleRate;
        UseInBandFec = encControl.UseInBandFec;
        NChannelsApi = encControl.NChannelsApi;
        NChannelsInternal = encControl.NChannelsInternal;
        AllowBandwidthSwitch = allowBwSwitch;
        ChannelNb = channelNb;

        if (ControlledSinceLastPayload != 0 && PrefillFlag == 0)
        {
            if (ApiFsHz != PrevApiFsHz && FsKhz > 0)
            {
                ret += SetupResamplers(FsKhz, tempResampler);
            }

            return ret;
        }

        var fsKhz = ControlAudioBandwidth(encControl);
        if (forceFsKhz != 0)
        {
            fsKhz = forceFsKhz;
        }

        ret += SetupResamplers(fsKhz, tempResampler);
        ret += SetupFs(fsKhz, encControl.PayloadSizeMs);
        SetupComplexity(encControl.Complexity);
        PacketLossPerc = encControl.PacketLossPercentage;
        SetupLbrr(encControl);
        ControlledSinceLastPayload = 1;
        return ret;
    }

    private int SetupResamplers(int fsKhz, SilkResampler tempResampler)
    {
        if (FsKhz != fsKhz || PrevApiFsHz != ApiFsHz)
        {
            if (FsKhz == 0)
            {
                ResamplerState.Init(ApiFsHz, fsKhz * 1000, true);
            }
            else
            {
                var bufLengthMs = LSHIFT(NbSubfr * 5, 1) + LaShapeMs;
                var oldBufSamples = bufLengthMs * FsKhz;
                var newBufSamples = bufLengthMs * fsKhz;
                var xBufFix = new short[Math.Max(oldBufSamples, newBufSamples)];
                fixed (short* p = xBufFix)
                {
                    SilkEncoderFlp.Float2ShortArray(p, XBuf, oldBufSamples);
                }

                tempResampler.Init(SMULBB(FsKhz, 1000), ApiFsHz, false);
                var apiBufSamples = bufLengthMs * (ApiFsHz / 1000);
                var xBufApiFsHz = new short[apiBufSamples];
                tempResampler.Process(xBufApiFsHz, xBufFix, oldBufSamples);
                ResamplerState.Init(ApiFsHz, SMULBB(fsKhz, 1000), true);
                ResamplerState.Process(xBufFix, xBufApiFsHz, apiBufSamples);
                fixed (short* p = xBufFix)
                {
                    SilkEncoderFlp.Short2FloatArray(XBuf, p, newBufSamples);
                }
            }
        }

        PrevApiFsHz = ApiFsHz;
        return 0;
    }

    private int SetupFs(int fsKhz, int packetSizeMs)
    {
        var ret = 0;
        if (packetSizeMs != PacketSizeMs)
        {
            if (packetSizeMs != 10 && packetSizeMs != 20 && packetSizeMs != 40 && packetSizeMs != 60)
            {
                ret = -103;
            }

            if (packetSizeMs <= 10)
            {
                NFramesPerPacket = 1;
                NbSubfr = packetSizeMs == 10 ? 2 : 1;
                FrameLength = SMULBB(packetSizeMs, fsKhz);
                PitchLpcWinLength = SMULBB(FindPitchLpcWinMs2Sf, fsKhz);
                PitchContourIcdf = FsKhz == 8 ? SilkTables.PitchContour10MsNbIcdf : SilkTables.PitchContour10MsIcdf;
            }
            else
            {
                NFramesPerPacket = packetSizeMs / MaxFrameLengthMs;
                NbSubfr = MaxNbSubfr;
                FrameLength = SMULBB(20, fsKhz);
                PitchLpcWinLength = SMULBB(FindPitchLpcWinMs, fsKhz);
                PitchContourIcdf = FsKhz == 8 ? SilkTables.PitchContourNbIcdf : SilkTables.PitchContourIcdf;
            }

            PacketSizeMs = packetSizeMs;
            TargetRateBps = 0;
        }

        if (FsKhz != fsKhz)
        {
            ClearShape();
            SNsq.Clear();
            new Span<short>(PrevNlsfqQ15, MaxLpcOrder).Clear();
            SLp.InLpState[0] = 0;
            SLp.InLpState[1] = 0;
            InputBufIx = 0;
            NFramesEncoded = 0;
            TargetRateBps = 0;
            PrevLag = 100;
            FirstFrameAfterReset = 1;
            ShapeLastGainIndex = 10;
            SNsq.LagPrev = 100;
            SNsq.PrevGainQ16 = 65536;
            PrevSignalType = TypeNoVoiceActivity;
            FsKhz = fsKhz;
            if (FsKhz == 8)
            {
                PitchContourIcdf = NbSubfr == MaxNbSubfr ? SilkTables.PitchContourNbIcdf : SilkTables.PitchContour10MsNbIcdf;
            }
            else
            {
                PitchContourIcdf = NbSubfr == MaxNbSubfr ? SilkTables.PitchContourIcdf : SilkTables.PitchContour10MsIcdf;
            }

            if (FsKhz is 8 or 12)
            {
                PredictLpcOrder = MinLpcOrder;
                NlsfCb = SilkTables.NlsfCbNbMb;
            }
            else
            {
                PredictLpcOrder = MaxLpcOrder;
                NlsfCb = SilkTables.NlsfCbWb;
            }

            SubfrLength = SubFrameLengthMs * fsKhz;
            FrameLength = SMULBB(SubfrLength, NbSubfr);
            LtpMemLength = SMULBB(LtpMemLengthMs, fsKhz);
            LaPitch = SMULBB(LaPitchMs, fsKhz);
            MaxPitchLag = SMULBB(18, fsKhz);
            PitchLpcWinLength = NbSubfr == MaxNbSubfr ? SMULBB(FindPitchLpcWinMs, fsKhz) : SMULBB(FindPitchLpcWinMs2Sf, fsKhz);
            PitchLagLowBitsIcdf = FsKhz == 16 ? SilkTables.Uniform8Icdf : FsKhz == 12 ? SilkTables.Uniform6Icdf : SilkTables.Uniform4Icdf;
        }

        return ret;
    }

    private void SetupComplexity(int complexity)
    {
        const int warpingMultiplierQ16 = (int)(0.015f * (1 << 16) + 0.5);
        if (complexity < 1)
        {
            Set(0, 0.8, 6, 12, 3, 1, 0, 2, 0);
        }
        else if (complexity < 2)
        {
            Set(1, 0.76, 8, 14, 5, 1, 0, 3, 0);
        }
        else if (complexity < 3)
        {
            Set(0, 0.8, 6, 12, 3, 2, 0, 2, 0);
        }
        else if (complexity < 4)
        {
            Set(1, 0.76, 8, 14, 5, 2, 0, 4, 0);
        }
        else if (complexity < 6)
        {
            Set(1, 0.74, 10, 16, 5, 2, 1, 6, FsKhz * warpingMultiplierQ16);
        }
        else if (complexity < 8)
        {
            Set(1, 0.72, 12, 20, 5, 3, 1, 8, FsKhz * warpingMultiplierQ16);
        }
        else
        {
            Set(2, 0.7, 16, 24, 5, MaxDelDecStates, 1, 16, FsKhz * warpingMultiplierQ16);
        }

        PitchEstimationLpcOrder = Math.Min(PitchEstimationLpcOrder, PredictLpcOrder);
        ShapeWinLength = (SubFrameLengthMs * FsKhz) + (2 * LaShape);
        Complexity = complexity;

        void Set(int peComplexity, double peThreshold, int peLpcOrder, int shapingOrder, int laShapeMul, int nStates, int interp, int survivors, int warping)
        {
            PitchEstimationComplexity = peComplexity;
            PitchEstimationThresholdQ16 = (int)(peThreshold * (1 << 16) + 0.5);
            PitchEstimationLpcOrder = peLpcOrder;
            ShapingLpcOrder = shapingOrder;
            LaShape = laShapeMul * FsKhz;
            NStatesDelayedDecision = nStates;
            UseInterpolatedNlsfs = interp;
            NlsfMsvqSurvivors = survivors;
            WarpingQ16 = warping;
        }
    }

    private void SetupLbrr(SilkEncControl encControl)
    {
        var lbrrInPreviousPacket = LbrrEnabled;
        LbrrEnabled = encControl.LbrrCoded;
        if (LbrrEnabled != 0)
        {
            LbrrGainIncreases = lbrrInPreviousPacket == 0 ? 7 : Math.Max(7 - SMULWB(PacketLossPerc, (int)(0.2 * (1 << 16) + 0.5)), 3);
        }
    }

    /// <summary>silk_control_audio_bandwidth.</summary>
    private int ControlAudioBandwidth(SilkEncControl encControl)
    {
        var origKhz = FsKhz;
        if (origKhz == 0)
        {
            origKhz = SLp.SavedFsKhz;
        }

        var fsKhz = origKhz;
        var fsHz = SMULBB(fsKhz, 1000);
        if (fsHz == 0)
        {
            fsHz = Math.Min(DesiredInternalFsHz, ApiFsHz);
            fsKhz = fsHz / 1000;
        }
        else if (fsHz > ApiFsHz || fsHz > MaxInternalFsHz || fsHz < MinInternalFsHz)
        {
            fsHz = ApiFsHz;
            fsHz = Math.Min(fsHz, MaxInternalFsHz);
            fsHz = Math.Max(fsHz, MinInternalFsHz);
            fsKhz = fsHz / 1000;
        }
        else
        {
            if (SLp.TransitionFrameNo >= TransitionFrames)
            {
                SLp.Mode = 0;
            }

            if (AllowBandwidthSwitch != 0 || encControl.OpusCanSwitch != 0)
            {
                if (SMULBB(origKhz, 1000) > DesiredInternalFsHz)
                {
                    if (SLp.Mode == 0)
                    {
                        SLp.TransitionFrameNo = TransitionFrames;
                        SLp.InLpState[0] = 0;
                        SLp.InLpState[1] = 0;
                    }

                    if (encControl.OpusCanSwitch != 0)
                    {
                        SLp.Mode = 0;
                        fsKhz = origKhz == 16 ? 12 : 8;
                    }
                    else if (SLp.TransitionFrameNo <= 0)
                    {
                        encControl.SwitchReady = 1;
                        encControl.MaxBits -= encControl.MaxBits * 5 / (encControl.PayloadSizeMs + 5);
                    }
                    else
                    {
                        SLp.Mode = -2;
                    }
                }
                else if (SMULBB(origKhz, 1000) < DesiredInternalFsHz)
                {
                    if (encControl.OpusCanSwitch != 0)
                    {
                        fsKhz = origKhz == 8 ? 12 : 16;
                        SLp.TransitionFrameNo = 0;
                        SLp.InLpState[0] = 0;
                        SLp.InLpState[1] = 0;
                        SLp.Mode = 1;
                    }
                    else if (SLp.Mode == 0)
                    {
                        encControl.SwitchReady = 1;
                        encControl.MaxBits -= encControl.MaxBits * 5 / (encControl.PayloadSizeMs + 5);
                    }
                    else
                    {
                        SLp.Mode = 1;
                    }
                }
                else if (SLp.Mode < 0)
                {
                    SLp.Mode = 1;
                }
            }
        }

        return fsKhz;
    }

    private static readonly byte[] TargetRateNb21 =
    [
        0, 15, 39, 52, 61, 68, 74, 79, 84, 88, 92, 95, 99, 102, 105, 108, 111, 114, 117, 119, 122, 124, 126, 129, 131, 133, 135, 137, 139, 142, 143, 145,
        147, 149, 151, 153, 155, 157, 158, 160, 162, 163, 165, 167, 168, 170, 171, 173, 174, 176, 177, 179, 180, 182, 183, 185, 186, 187, 189, 190, 192, 193,
        194, 196, 197, 199, 200, 201, 203, 204, 205, 207, 208, 209, 211, 212, 213, 215, 216, 217, 219, 220, 221, 223, 224, 225, 227, 228, 230, 231, 232, 234,
        235, 236, 238, 239, 241, 242, 243, 245, 246, 248, 249, 250, 252, 253, 255,
    ];

    private static readonly byte[] TargetRateMb21 =
    [
        0, 0, 28, 43, 52, 59, 65, 70, 74, 78, 81, 85, 87, 90, 93, 95, 98, 100, 102, 105, 107, 109, 111, 113, 115, 116, 118, 120, 122, 123, 125, 127, 128,
        130, 131, 133, 134, 136, 137, 138, 140, 141, 143, 144, 145, 147, 148, 149, 151, 152, 153, 154, 156, 157, 158, 159, 160, 162, 163, 164, 165, 166,
        167, 168, 169, 171, 172, 173, 174, 175, 176, 177, 178, 179, 180, 181, 182, 183, 184, 185, 186, 187, 188, 188, 189, 190, 191, 192, 193, 194, 195,
        196, 197, 198, 199, 200, 201, 202, 203, 203, 204, 205, 206, 207, 208, 209, 210, 211, 212, 213, 214, 214, 215, 216, 217, 218, 219, 220, 221, 222,
        223, 224, 224, 225, 226, 227, 228, 229, 230, 231, 232, 233, 234, 235, 236, 236, 237, 238, 239, 240, 241, 242, 243, 244, 245, 246, 247, 248, 249,
        250, 251, 252, 253, 254, 255,
    ];

    private static readonly byte[] TargetRateWb21 =
    [
        0, 0, 0, 8, 29, 41, 49, 56, 62, 66, 70, 74, 77, 80, 83, 86, 88, 91, 93, 95, 97, 99, 101, 103, 105, 107, 108, 110, 112, 113, 115, 116, 118, 119,
        121, 122, 123, 125, 126, 127, 129, 130, 131, 132, 134, 135, 136, 137, 138, 140, 141, 142, 143, 144, 145, 146, 147, 148, 149, 150, 151, 152, 153,
        154, 156, 157, 158, 159, 159, 160, 161, 162, 163, 164, 165, 166, 167, 168, 169, 170, 171, 171, 172, 173, 174, 175, 176, 177, 177, 178, 179, 180,
        181, 181, 182, 183, 184, 185, 185, 186, 187, 188, 189, 189, 190, 191, 192, 192, 193, 194, 195, 195, 196, 197, 198, 198, 199, 200, 200, 201, 202,
        203, 203, 204, 205, 206, 206, 207, 208, 209, 209, 210, 211, 211, 212, 213, 214, 214, 215, 216, 216, 217, 218, 219, 219, 220, 221, 221, 222, 223,
        224, 224, 225, 226, 226, 227, 228, 229, 229, 230, 231, 232, 232, 233, 234, 234, 235, 236, 237, 237, 238, 239, 240, 240, 241, 242, 243, 243, 244,
        245, 246, 246, 247, 248, 249, 249, 250, 251, 252, 253, 255,
    ];

    /// <summary>silk_control_SNR.</summary>
    public void ControlSnr(int targetRateBps)
    {
        TargetRateBps = targetRateBps;
        if (NbSubfr == 2)
        {
            targetRateBps -= 2000 + (FsKhz / 16);
        }

        var table = FsKhz == 8 ? TargetRateNb21 : FsKhz == 12 ? TargetRateMb21 : TargetRateWb21;
        var id = (targetRateBps + 200) / 400;
        id = Math.Min(id - 10, table.Length - 1);
        SnrDbQ7 = id <= 0 ? 0 : table[id] * 21;
    }

    // ------------------------------------------------------------------ LP_variable_cutoff.c

    private void LpVariableCutoff(short* frame, int frameLength)
    {
        if (SLp.Mode == 0)
        {
            return;
        }

        var bQ28 = stackalloc int[3];
        var aQ28 = stackalloc int[2];
        var facQ16 = LSHIFT(TransitionFrames - SLp.TransitionFrameNo, 16 - 6);
        var ind = facQ16 >> 16;
        facQ16 -= LSHIFT(ind, 16);
        var b = SilkTables.TransitionLpBQ28;
        var a = SilkTables.TransitionLpAQ28;
        if (ind < TransitionIntNum - 1)
        {
            if (facQ16 > 0)
            {
                if (facQ16 < 32768)
                {
                    for (var nb = 0; nb < 3; nb++)
                    {
                        bQ28[nb] = SMLAWB(b[(ind * 3) + nb], b[((ind + 1) * 3) + nb] - b[(ind * 3) + nb], facQ16);
                    }

                    for (var na = 0; na < 2; na++)
                    {
                        aQ28[na] = SMLAWB(a[(ind * 2) + na], a[((ind + 1) * 2) + na] - a[(ind * 2) + na], facQ16);
                    }
                }
                else
                {
                    for (var nb = 0; nb < 3; nb++)
                    {
                        bQ28[nb] = SMLAWB(b[((ind + 1) * 3) + nb], b[((ind + 1) * 3) + nb] - b[(ind * 3) + nb], facQ16 - (1 << 16));
                    }

                    for (var na = 0; na < 2; na++)
                    {
                        aQ28[na] = SMLAWB(a[((ind + 1) * 2) + na], a[((ind + 1) * 2) + na] - a[(ind * 2) + na], facQ16 - (1 << 16));
                    }
                }
            }
            else
            {
                for (var nb = 0; nb < 3; nb++)
                {
                    bQ28[nb] = b[(ind * 3) + nb];
                }

                for (var na = 0; na < 2; na++)
                {
                    aQ28[na] = a[(ind * 2) + na];
                }
            }
        }
        else
        {
            for (var nb = 0; nb < 3; nb++)
            {
                bQ28[nb] = b[((TransitionIntNum - 1) * 3) + nb];
            }

            for (var na = 0; na < 2; na++)
            {
                aQ28[na] = a[((TransitionIntNum - 1) * 2) + na];
            }
        }

        SLp.TransitionFrameNo = LIMIT(SLp.TransitionFrameNo + SLp.Mode, 0, TransitionFrames);
        fixed (int* s = SLp.InLpState)
        {
            SilkEncoderDsp.BiquadAltStride1(frame, bQ28, aQ28, s, frame, frameLength);
        }
    }

    // ------------------------------------------------------------------ encode_frame_FLP.c

    /// <summary>silk_encode_do_VAD_FLP.</summary>
    public void EncodeDoVad(int activity)
    {
        const int activityThreshold = (int)(0.05f * (1 << 8) + 0.5);
        SilkEncoderDsp.VadGetSaQ8(SVad, InputBuf + 1, FrameLength, FsKhz, _vadScratch, out SpeechActivityQ8, out InputTiltQ15, InputQualityBandsQ15);
        if (activity == VadNoActivity && SpeechActivityQ8 >= activityThreshold)
        {
            SpeechActivityQ8 = activityThreshold - 1;
        }

        if (SpeechActivityQ8 < activityThreshold)
        {
            Indices.SignalType = TypeNoVoiceActivity;
            NoSpeechCounter++;
            if (NoSpeechCounter <= NbSpeechFramesBeforeDtx)
            {
                InDtx = 0;
            }
            else if (NoSpeechCounter > MaxConsecutiveDtx + NbSpeechFramesBeforeDtx)
            {
                NoSpeechCounter = NbSpeechFramesBeforeDtx;
                InDtx = 0;
            }

            VadFlags[NFramesEncoded] = 0;
        }
        else
        {
            NoSpeechCounter = 0;
            InDtx = 0;
            Indices.SignalType = TypeUnvoiced;
            VadFlags[NFramesEncoded] = 1;
        }
    }

    /// <summary>silk_encode_frame_FLP.</summary>
    public int EncodeFrame(out int nBytesOut, RangeCoder enc, int condCoding, int maxBits, int useCbr)
    {
        var ctrl = _ctrl;
        var gainLock = stackalloc int[MaxNbSubfr];
        var bestGainMult = stackalloc short[MaxNbSubfr];
        var bestSum = stackalloc int[MaxNbSubfr];
        var pGainsQ16 = stackalloc int[MaxNbSubfr];
        for (var i = 0; i < MaxNbSubfr; i++)
        {
            gainLock[i] = 0;
        }

        var bitsMargin = useCbr != 0 ? 5 : maxBits / 4;
        sbyte lastGainIndexCopy2 = 0;
        int nBitsLower = 0, nBitsUpper = 0, gainMultLower = 0, gainMultUpper = 0;

        Indices.Seed = (sbyte)(FrameCounter++ & 3);
        var xFrame = XBuf + LtpMemLength;
        var resPitchFrame = _resPitch + LtpMemLength;

        LpVariableCutoff(InputBuf + 1, FrameLength);
        SilkEncoderFlp.Short2FloatArray(xFrame + (LaShapeMs * FsKhz), InputBuf + 1, FrameLength);
        for (var i = 0; i < 8; i++)
        {
            xFrame[(LaShapeMs * FsKhz) + (i * (FrameLength >> 3))] += (1 - (i & 2)) * 1e-6f;
        }

        if (PrefillFlag == 0)
        {
            FindPitchLags(ctrl, _resPitch, xFrame);
            NoiseShapeAnalysis(ctrl, resPitchFrame, xFrame);
            FindPredCoefs(ctrl, resPitchFrame, xFrame, condCoding);
            ProcessGains(ctrl, condCoding);
            LbrrEncode(ctrl, xFrame, condCoding);

            const int maxIter = 6;
            short gainMultQ8 = 1 << 8;
            var foundLower = 0;
            var foundUpper = 0;
            int gainsId;
            fixed (sbyte* gi = Indices.GainsIndices)
            {
                gainsId = SilkEncoderDsp.GainsId(gi, NbSubfr);
            }

            var gainsIdLower = -1;
            var gainsIdUpper = -1;
            _rangeCopy.CopyFrom(enc);
            _nsqCopy0.CopyFrom(SNsq);
            var seedCopy = Indices.Seed;
            var ecPrevLagIndexCopy = EcPrevLagIndex;
            var ecPrevSignalTypeCopy = EcPrevSignalType;
            int nBits;
            for (var iter = 0; ; iter++)
            {
                if (gainsId == gainsIdLower)
                {
                    nBits = nBitsLower;
                }
                else if (gainsId == gainsIdUpper)
                {
                    nBits = nBitsUpper;
                }
                else
                {
                    if (iter > 0)
                    {
                        enc.CopyFrom(_rangeCopy);
                        SNsq.CopyFrom(_nsqCopy0);
                        Indices.Seed = seedCopy;
                        EcPrevLagIndex = ecPrevLagIndexCopy;
                        EcPrevSignalType = ecPrevSignalTypeCopy;
                    }

                    NsqWrapper(ctrl, Indices, SNsq, Pulses, xFrame);
                    if (iter == maxIter && foundLower == 0)
                    {
                        _rangeCopy2.CopyFrom(enc);
                    }

                    EncodeIndices(enc, NFramesEncoded, false, condCoding);
                    SilkEncoderDsp.EncodePulses(enc, Indices.SignalType, Indices.QuantOffsetType, Pulses, FrameLength);
                    nBits = enc.Tell();

                    if (iter == maxIter && foundLower == 0 && nBits > maxBits)
                    {
                        enc.CopyFrom(_rangeCopy2);
                        ShapeLastGainIndex = ctrl.LastGainIndexPrev;
                        for (var i = 0; i < NbSubfr; i++)
                        {
                            Indices.GainsIndices[i] = 4;
                        }

                        if (condCoding != CodeConditionally)
                        {
                            Indices.GainsIndices[0] = ctrl.LastGainIndexPrev;
                        }

                        EcPrevLagIndex = ecPrevLagIndexCopy;
                        EcPrevSignalType = ecPrevSignalTypeCopy;
                        new Span<sbyte>(Pulses, FrameLength).Clear();
                        EncodeIndices(enc, NFramesEncoded, false, condCoding);
                        SilkEncoderDsp.EncodePulses(enc, Indices.SignalType, Indices.QuantOffsetType, Pulses, FrameLength);
                        nBits = enc.Tell();
                    }

                    if (useCbr == 0 && iter == 0 && nBits <= maxBits)
                    {
                        break;
                    }
                }

                if (iter == maxIter)
                {
                    if (foundLower != 0 && (gainsId == gainsIdLower || nBits > maxBits))
                    {
                        enc.CopyFrom(_rangeCopy2);
                        Array.Copy(_ecBufCopy, 0, enc.Buffer, enc.BufferOffset, (int)_rangeCopy2.Offset);
                        SNsq.CopyFrom(_nsqCopy1);
                        ShapeLastGainIndex = lastGainIndexCopy2;
                    }

                    break;
                }

                if (nBits > maxBits)
                {
                    if (foundLower == 0 && iter >= 2)
                    {
                        ctrl.Lambda = CMax(ctrl.Lambda * 1.5f, 1.5f);
                        Indices.QuantOffsetType = 0;
                        foundUpper = 0;
                        gainsIdUpper = -1;
                    }
                    else
                    {
                        foundUpper = 1;
                        nBitsUpper = nBits;
                        gainMultUpper = gainMultQ8;
                        gainsIdUpper = gainsId;
                    }
                }
                else if (nBits < maxBits - bitsMargin)
                {
                    foundLower = 1;
                    nBitsLower = nBits;
                    gainMultLower = gainMultQ8;
                    if (gainsId != gainsIdLower)
                    {
                        gainsIdLower = gainsId;
                        _rangeCopy2.CopyFrom(enc);
                        Array.Copy(enc.Buffer, enc.BufferOffset, _ecBufCopy, 0, (int)enc.Offset);
                        _nsqCopy1.CopyFrom(SNsq);
                        lastGainIndexCopy2 = ShapeLastGainIndex;
                    }
                }
                else
                {
                    break;
                }

                if (foundLower == 0 && nBits > maxBits)
                {
                    for (var i = 0; i < NbSubfr; i++)
                    {
                        var sum = 0;
                        for (var j = i * SubfrLength; j < (i + 1) * SubfrLength; j++)
                        {
                            sum += Math.Abs((int)Pulses[j]);
                        }

                        if (iter == 0 || (sum < bestSum[i] && gainLock[i] == 0))
                        {
                            bestSum[i] = sum;
                            bestGainMult[i] = gainMultQ8;
                        }
                        else
                        {
                            gainLock[i] = 1;
                        }
                    }
                }

                if ((foundLower & foundUpper) == 0)
                {
                    gainMultQ8 = nBits > maxBits ? (short)Math.Min(1024, gainMultQ8 * 3 / 2) : (short)Math.Max(64, gainMultQ8 * 4 / 5);
                }
                else
                {
                    gainMultQ8 = (short)(gainMultLower + ((gainMultUpper - gainMultLower) * (maxBits - nBitsLower) / (nBitsUpper - nBitsLower)));
                    if (gainMultQ8 > gainMultLower + ((gainMultUpper - gainMultLower) >> 2))
                    {
                        gainMultQ8 = (short)(gainMultLower + ((gainMultUpper - gainMultLower) >> 2));
                    }
                    else if (gainMultQ8 < gainMultUpper - ((gainMultUpper - gainMultLower) >> 2))
                    {
                        gainMultQ8 = (short)(gainMultUpper - ((gainMultUpper - gainMultLower) >> 2));
                    }
                }

                for (var i = 0; i < NbSubfr; i++)
                {
                    var tmp = gainLock[i] != 0 ? bestGainMult[i] : gainMultQ8;
                    pGainsQ16[i] = LSHIFT_SAT32(SMULWB(ctrl.GainsUnqQ16[i], tmp), 8);
                }

                ShapeLastGainIndex = ctrl.LastGainIndexPrev;
                fixed (sbyte* gi = Indices.GainsIndices)
                {
                    var lgi = ShapeLastGainIndex;
                    SilkEncoderDsp.GainsQuant(gi, pGainsQ16, &lgi, condCoding == CodeConditionally ? 1 : 0, NbSubfr);
                    ShapeLastGainIndex = lgi;
                    gainsId = SilkEncoderDsp.GainsId(gi, NbSubfr);
                }

                for (var i = 0; i < NbSubfr; i++)
                {
                    ctrl.Gains[i] = pGainsQ16[i] / 65536.0f;
                }
            }
        }

        Buffer.MemoryCopy(XBuf + FrameLength, XBuf, XBufLength * sizeof(float), (LtpMemLength + (LaShapeMs * FsKhz)) * sizeof(float));

        if (PrefillFlag != 0)
        {
            nBytesOut = 0;
            return 0;
        }

        PrevLag = ctrl.PitchL[NbSubfr - 1];
        PrevSignalType = Indices.SignalType;
        FirstFrameAfterReset = 0;
        nBytesOut = (enc.Tell() + 7) >> 3;
        return 0;
    }

    private void LbrrEncode(SilkEncoderControlFlp ctrl, float* xfw, int condCoding)
    {
        const int lbrrSpeechActivityThres = (int)(0.3f * (1 << 8) + 0.5);
        if (LbrrEnabled == 0 || SpeechActivityQ8 <= lbrrSpeechActivityThres)
        {
            return;
        }

        var gainsQ16 = stackalloc int[MaxNbSubfr];
        var tempGains = stackalloc float[MaxNbSubfr];
        var psIndicesLbrr = IndicesLbrr[NFramesEncoded];
        LbrrFlags[NFramesEncoded] = 1;
        _nsqLbrr.CopyFrom(SNsq);
        psIndicesLbrr.CopyFrom(Indices);
        for (var k = 0; k < NbSubfr; k++)
        {
            tempGains[k] = ctrl.Gains[k];
        }

        if (NFramesEncoded == 0 || LbrrFlags[NFramesEncoded - 1] == 0)
        {
            LbrrPrevLastGainIndex = ShapeLastGainIndex;
            psIndicesLbrr.GainsIndices[0] = (sbyte)(psIndicesLbrr.GainsIndices[0] + LbrrGainIncreases);
            psIndicesLbrr.GainsIndices[0] = (sbyte)Math.Min((int)psIndicesLbrr.GainsIndices[0], NLevelsQGain - 1);
        }

        var prev = LbrrPrevLastGainIndex;
        SilkDsp.GainsDequant(new Span<int>(gainsQ16, MaxNbSubfr), psIndicesLbrr.GainsIndices, ref prev, condCoding == CodeConditionally, NbSubfr);
        LbrrPrevLastGainIndex = prev;
        for (var k = 0; k < NbSubfr; k++)
        {
            ctrl.Gains[k] = gainsQ16[k] * (1.0f / 65536.0f);
        }

        NsqWrapper(ctrl, psIndicesLbrr, _nsqLbrr, PulsesLbrr + (NFramesEncoded * MaxFrameLength), xfw);
        for (var k = 0; k < NbSubfr; k++)
        {
            ctrl.Gains[k] = tempGains[k];
        }
    }

    // ------------------------------------------------------------------ find_pitch_lags_FLP.c

    private void FindPitchLags(SilkEncoderControlFlp ctrl, float* res, float* x)
    {
        var autoCorr = stackalloc float[MaxFindPitchLpcOrder + 1];
        var a = stackalloc float[MaxFindPitchLpcOrder];
        var reflCoef = stackalloc float[MaxFindPitchLpcOrder];
        var wsig = stackalloc float[FindPitchLpcWinMs * 16];

        var bufLen = LaPitch + FrameLength + LtpMemLength;
        var xBuf = x - LtpMemLength;
        var xBufPtr = xBuf + bufLen - PitchLpcWinLength;
        var wsigPtr = wsig;
        SilkEncoderFlp.ApplySineWindow(wsigPtr, xBufPtr, 1, LaPitch);
        wsigPtr += LaPitch;
        xBufPtr += LaPitch;
        var mid = PitchLpcWinLength - (LaPitch << 1);
        Buffer.MemoryCopy(xBufPtr, wsigPtr, mid * sizeof(float), mid * sizeof(float));
        wsigPtr += mid;
        xBufPtr += mid;
        SilkEncoderFlp.ApplySineWindow(wsigPtr, xBufPtr, 2, LaPitch);

        SilkEncoderFlp.Autocorrelation(autoCorr, wsig, PitchLpcWinLength, PitchEstimationLpcOrder + 1);
        autoCorr[0] += (autoCorr[0] * FindPitchWhiteNoiseFraction) + 1;
        var resNrg = SilkEncoderFlp.Schur(reflCoef, autoCorr, PitchEstimationLpcOrder);
        ctrl.PredGain = autoCorr[0] / CMax(resNrg, 1.0f);
        SilkEncoderFlp.K2A(a, reflCoef, PitchEstimationLpcOrder);
        SilkEncoderFlp.BwExpander(a, PitchEstimationLpcOrder, FindPitchBandwidthExpansion);
        SilkEncoderFlp.LpcAnalysisFilter(res, a, xBuf, bufLen, PitchEstimationLpcOrder);

        if (Indices.SignalType != TypeNoVoiceActivity && FirstFrameAfterReset == 0)
        {
            var thrhld = 0.6f;
            thrhld -= 0.004f * PitchEstimationLpcOrder;
            thrhld -= 0.1f * SpeechActivityQ8 * (1.0f / 256.0f);
            thrhld -= 0.15f * (PrevSignalType >> 1);
            thrhld -= 0.1f * InputTiltQ15 * (1.0f / 32768.0f);
            short lagIndex;
            sbyte contourIndex;
            float ltpCorr = LtpCorr;
            var voiced = SilkPitchAnalysis.Analyze(res, ctrl.PitchL, &lagIndex, &contourIndex, &ltpCorr, PrevLag, PitchEstimationThresholdQ16 / 65536.0f,
                thrhld, FsKhz, PitchEstimationComplexity, NbSubfr) == 0;
            Indices.LagIndex = lagIndex;
            Indices.ContourIndex = contourIndex;
            LtpCorr = ltpCorr;
            Indices.SignalType = voiced ? (sbyte)TypeVoiced : (sbyte)TypeUnvoiced;
        }
        else
        {
            new Span<int>(ctrl.PitchL, MaxNbSubfr).Clear();
            Indices.LagIndex = 0;
            Indices.ContourIndex = 0;
            LtpCorr = 0;
        }
    }

    // ------------------------------------------------------------------ noise_shape_analysis_FLP.c

    private static float WarpedGain(float* coefs, float lambda, int order)
    {
        lambda = -lambda;
        var gain = coefs[order - 1];
        for (var i = order - 2; i >= 0; i--)
        {
            gain = (lambda * gain) + coefs[i];
        }

        return 1.0f / (1.0f - (lambda * gain));
    }

    private static void WarpedTrue2MonicCoefs(float* coefs, float lambda, float limit, int order)
    {
        int i;
        var ind = 0;
        for (i = order - 1; i > 0; i--)
        {
            coefs[i - 1] -= lambda * coefs[i];
        }

        var gain = (1.0f - (lambda * lambda)) / (1.0f + (lambda * coefs[0]));
        for (i = 0; i < order; i++)
        {
            coefs[i] *= gain;
        }

        for (var iter = 0; iter < 10; iter++)
        {
            var maxabs = -1.0f;
            for (i = 0; i < order; i++)
            {
                var tmp = MathF.Abs(coefs[i]);
                if (tmp > maxabs)
                {
                    maxabs = tmp;
                    ind = i;
                }
            }

            if (maxabs <= limit)
            {
                return;
            }

            for (i = 1; i < order; i++)
            {
                coefs[i - 1] += lambda * coefs[i];
            }

            gain = 1.0f / gain;
            for (i = 0; i < order; i++)
            {
                coefs[i] *= gain;
            }

            var chirp = 0.99f - ((0.8f + (0.1f * iter)) * (maxabs - limit) / (maxabs * (ind + 1)));
            SilkEncoderFlp.BwExpander(coefs, order, chirp);

            for (i = order - 1; i > 0; i--)
            {
                coefs[i - 1] -= lambda * coefs[i];
            }

            gain = (1.0f - (lambda * lambda)) / (1.0f + (lambda * coefs[0]));
            for (i = 0; i < order; i++)
            {
                coefs[i] *= gain;
            }
        }
    }

    private static void LimitCoefs(float* coefs, float limit, int order)
    {
        var ind = 0;
        for (var iter = 0; iter < 10; iter++)
        {
            var maxabs = -1.0f;
            for (var i = 0; i < order; i++)
            {
                var tmp = MathF.Abs(coefs[i]);
                if (tmp > maxabs)
                {
                    maxabs = tmp;
                    ind = i;
                }
            }

            if (maxabs <= limit)
            {
                return;
            }

            var chirp = 0.99f - ((0.8f + (0.1f * iter)) * (maxabs - limit) / (maxabs * (ind + 1)));
            SilkEncoderFlp.BwExpander(coefs, order, chirp);
        }
    }

    private void NoiseShapeAnalysis(SilkEncoderControlFlp ctrl, float* pitchRes, float* x)
    {
        var xWindowed = stackalloc float[15 * 16];
        var autoCorr = stackalloc float[MaxShapeLpcOrder + 1];
        var rc = stackalloc float[MaxShapeLpcOrder + 1];
        int k;
        float b, nrg;

        var xPtr = x - LaShape;
        var snrAdjDb = SnrDbQ7 * (1 / 128.0f);
        ctrl.InputQuality = 0.5f * (InputQualityBandsQ15[0] + InputQualityBandsQ15[1]) * (1.0f / 32768.0f);
        ctrl.CodingQuality = SilkEncoderFlp.Sigmoid(0.25f * (snrAdjDb - 20.0f));

        if (UseCbr == 0)
        {
            b = 1.0f - (SpeechActivityQ8 * (1.0f / 256.0f));
            snrAdjDb -= BgSnrDecrDb * ctrl.CodingQuality * (0.5f + (0.5f * ctrl.InputQuality)) * b * b;
        }

        if (Indices.SignalType == TypeVoiced)
        {
            snrAdjDb += HarmSnrIncrDb * LtpCorr;
        }
        else
        {
            snrAdjDb += ((-0.4f * SnrDbQ7 * (1 / 128.0f)) + 6.0f) * (1.0f - ctrl.InputQuality);
        }

        if (Indices.SignalType == TypeVoiced)
        {
            Indices.QuantOffsetType = 0;
        }
        else
        {
            var nSamples = 2 * FsKhz;
            var energyVariation = 0.0f;
            var logEnergyPrev = 0.0f;
            var pitchResPtr = pitchRes;
            var nSegs = SMULBB(SubFrameLengthMs, NbSubfr) / 2;
            for (k = 0; k < nSegs; k++)
            {
                nrg = nSamples + (float)SilkEncoderFlp.Energy(pitchResPtr, nSamples);
                var logEnergy = SilkEncoderFlp.Log2(nrg);
                if (k > 0)
                {
                    energyVariation += MathF.Abs(logEnergy - logEnergyPrev);
                }

                logEnergyPrev = logEnergy;
                pitchResPtr += nSamples;
            }

            Indices.QuantOffsetType = energyVariation > EnergyVariationThresholdQntOffset * (nSegs - 1) ? (sbyte)0 : (sbyte)1;
        }

        var strength = FindPitchWhiteNoiseFraction * ctrl.PredGain;
        var bwExp = BandwidthExpansion / (1.0f + (strength * strength));
        var warping = (WarpingQ16 / 65536.0f) + (0.01f * ctrl.CodingQuality);

        for (k = 0; k < NbSubfr; k++)
        {
            var flatPart = FsKhz * 3;
            var slopePart = (ShapeWinLength - flatPart) / 2;
            SilkEncoderFlp.ApplySineWindow(xWindowed, xPtr, 1, slopePart);
            var shift = slopePart;
            Buffer.MemoryCopy(xPtr + shift, xWindowed + shift, flatPart * sizeof(float), flatPart * sizeof(float));
            shift += flatPart;
            SilkEncoderFlp.ApplySineWindow(xWindowed + shift, xPtr + shift, 2, slopePart);
            xPtr += SubfrLength;

            if (WarpingQ16 > 0)
            {
                SilkEncoderFlp.WarpedAutocorrelation(autoCorr, xWindowed, warping, ShapeWinLength, ShapingLpcOrder);
            }
            else
            {
                SilkEncoderFlp.Autocorrelation(autoCorr, xWindowed, ShapeWinLength, ShapingLpcOrder + 1);
            }

            autoCorr[0] += (autoCorr[0] * ShapeWhiteNoiseFraction) + 1.0f;
            nrg = SilkEncoderFlp.Schur(rc, autoCorr, ShapingLpcOrder);
            var ar = ctrl.Ar + (k * MaxShapeLpcOrder);
            SilkEncoderFlp.K2A(ar, rc, ShapingLpcOrder);
            ctrl.Gains[k] = (float)Math.Sqrt(nrg);
            if (WarpingQ16 > 0)
            {
                ctrl.Gains[k] *= WarpedGain(ar, warping, ShapingLpcOrder);
            }

            SilkEncoderFlp.BwExpander(ar, ShapingLpcOrder, bwExp);
            if (WarpingQ16 > 0)
            {
                WarpedTrue2MonicCoefs(ar, warping, 3.999f, ShapingLpcOrder);
            }
            else
            {
                LimitCoefs(ar, 3.999f, ShapingLpcOrder);
            }
        }

        var gainMult = (float)Math.Pow(2.0f, -0.16f * snrAdjDb);
        var gainAdd = (float)Math.Pow(2.0f, 0.16f * MinQGainDb);
        for (k = 0; k < NbSubfr; k++)
        {
            ctrl.Gains[k] *= gainMult;
            ctrl.Gains[k] += gainAdd;
        }

        strength = LowFreqShaping * (1.0f + (LowQualityLowFreqShapingDecr * ((InputQualityBandsQ15[0] * (1.0f / 32768.0f)) - 1.0f)));
        strength *= SpeechActivityQ8 * (1.0f / 256.0f);
        float tilt;
        if (Indices.SignalType == TypeVoiced)
        {
            for (k = 0; k < NbSubfr; k++)
            {
                b = (0.2f / FsKhz) + (3.0f / ctrl.PitchL[k]);
                ctrl.LfMaShp[k] = -1.0f + b;
                ctrl.LfArShp[k] = 1.0f - b - (b * strength);
            }

            tilt = -HpNoiseCoef - ((1 - HpNoiseCoef) * HarmHpNoiseCoef * SpeechActivityQ8 * (1.0f / 256.0f));
        }
        else
        {
            b = 1.3f / FsKhz;
            ctrl.LfMaShp[0] = -1.0f + b;
            ctrl.LfArShp[0] = 1.0f - b - (b * strength * 0.6f);
            for (k = 1; k < NbSubfr; k++)
            {
                ctrl.LfMaShp[k] = ctrl.LfMaShp[0];
                ctrl.LfArShp[k] = ctrl.LfArShp[0];
            }

            tilt = -HpNoiseCoef;
        }

        float harmShapeGain;
        if (Indices.SignalType == TypeVoiced)
        {
            harmShapeGain = HarmonicShaping;
            harmShapeGain += HighRateOrLowQualityHarmonicShaping * (1.0f - ((1.0f - ctrl.CodingQuality) * ctrl.InputQuality));
            harmShapeGain *= (float)Math.Sqrt(LtpCorr);
        }
        else
        {
            harmShapeGain = 0.0f;
        }

        for (k = 0; k < NbSubfr; k++)
        {
            ShapeHarmShapeGainSmth += SubfrSmthCoef * (harmShapeGain - ShapeHarmShapeGainSmth);
            ctrl.HarmShapeGain[k] = ShapeHarmShapeGainSmth;
            ShapeTiltSmth += SubfrSmthCoef * (tilt - ShapeTiltSmth);
            ctrl.Tilt[k] = ShapeTiltSmth;
        }
    }

    // ------------------------------------------------------------------ find_pred_coefs_FLP.c

    private void FindPredCoefs(SilkEncoderControlFlp ctrl, float* resPitch, float* x, int condCoding)
    {
        var xxLtp = stackalloc float[MaxNbSubfr * LtpOrder * LtpOrder];
        var xXLtp = stackalloc float[MaxNbSubfr * LtpOrder];
        var invGains = stackalloc float[MaxNbSubfr];
        var nlsfQ15 = stackalloc short[MaxLpcOrder];
        var lpcInPre = stackalloc float[(MaxNbSubfr * MaxLpcOrder) + MaxFrameLength];
        for (var i = 0; i < MaxLpcOrder; i++)
        {
            nlsfQ15[i] = 0;
        }

        for (var i = 0; i < NbSubfr; i++)
        {
            invGains[i] = 1.0f / ctrl.Gains[i];
        }

        if (Indices.SignalType == TypeVoiced)
        {
            SilkEncoderFlp.FindLtp(xxLtp, xXLtp, resPitch, ctrl.PitchL, SubfrLength, NbSubfr);
            float ltpredCodGain;
            QuantLtpGainsFlp(ctrl.LtpCoef, xxLtp, xXLtp, &ltpredCodGain);
            ctrl.LtpredCodGain = ltpredCodGain;
            LtpScaleCtrl(ctrl, condCoding);
            SilkEncoderFlp.LtpAnalysisFilter(lpcInPre, x - PredictLpcOrder, ctrl.LtpCoef, ctrl.PitchL, invGains, SubfrLength, NbSubfr, PredictLpcOrder);
        }
        else
        {
            var xPtr = x - PredictLpcOrder;
            var xPrePtr = lpcInPre;
            for (var i = 0; i < NbSubfr; i++)
            {
                SilkEncoderFlp.ScaleCopyVector(xPrePtr, xPtr, invGains[i], SubfrLength + PredictLpcOrder);
                xPrePtr += SubfrLength + PredictLpcOrder;
                xPtr += SubfrLength;
            }

            new Span<float>(ctrl.LtpCoef, NbSubfr * LtpOrder).Clear();
            ctrl.LtpredCodGain = 0.0f;
            SumLogGainQ7 = 0;
        }

        float minInvGain;
        if (FirstFrameAfterReset != 0)
        {
            minInvGain = 1.0f / MaxPredictionPowerGainAfterReset;
        }
        else
        {
            minInvGain = (float)Math.Pow(2, ctrl.LtpredCodGain / 3) / SilkEncoderFlp.MaxPredictionPowerGain;
            minInvGain /= 0.25f + (0.75f * ctrl.CodingQuality);
        }

        FindLpc(nlsfQ15, lpcInPre, minInvGain);
        ProcessNlsfs(ctrl.PredCoef, nlsfQ15);
        SilkEncoderFlp.ResidualEnergy(ctrl.ResNrg, lpcInPre, ctrl.PredCoef, ctrl.PredCoef + MaxLpcOrder, ctrl.Gains, SubfrLength, NbSubfr, PredictLpcOrder);
        for (var i = 0; i < MaxLpcOrder; i++)
        {
            PrevNlsfqQ15[i] = nlsfQ15[i];
        }
    }

    private void QuantLtpGainsFlp(float* b, float* xx, float* xX, float* predGainDb)
    {
        var bQ14 = stackalloc short[MaxNbSubfr * LtpOrder];
        var xxQ17 = stackalloc int[MaxNbSubfr * LtpOrder * LtpOrder];
        var xXQ17 = stackalloc int[MaxNbSubfr * LtpOrder];
        for (var i = 0; i < NbSubfr * LtpOrder * LtpOrder; i++)
        {
            xxQ17[i] = SilkEncoderFlp.Float2Int(xx[i] * 131072.0f);
        }

        for (var i = 0; i < NbSubfr * LtpOrder; i++)
        {
            xXQ17[i] = SilkEncoderFlp.Float2Int(xX[i] * 131072.0f);
        }

        int predGainDbQ7;
        sbyte perIndex;
        int sumLogGain = SumLogGainQ7;
        fixed (sbyte* ltpIndex = Indices.LtpIndex)
        {
            SilkEncoderDsp.QuantLtpGains(bQ14, ltpIndex, &perIndex, &sumLogGain, &predGainDbQ7, xxQ17, xXQ17, SubfrLength, NbSubfr);
        }

        Indices.PerIndex = perIndex;
        SumLogGainQ7 = sumLogGain;
        for (var i = 0; i < NbSubfr * LtpOrder; i++)
        {
            b[i] = bQ14[i] * (1.0f / 16384.0f);
        }

        *predGainDb = predGainDbQ7 * (1.0f / 128.0f);
    }

    private void LtpScaleCtrl(SilkEncoderControlFlp ctrl, int condCoding)
    {
        if (condCoding == CodeIndependently)
        {
            var roundLoss = PacketLossPerc * NFramesPerPacket;
            if (LbrrFlag != 0)
            {
                roundLoss = 2 + (SMULBB(roundLoss, roundLoss) / 100);
            }

            var g = (short)ctrl.LtpredCodGain;
            var idx = SMULBB(g, roundLoss) > Log2Lin(2900 - SnrDbQ7) ? 1 : 0;
            idx += SMULBB(g, roundLoss) > Log2Lin(3900 - SnrDbQ7) ? 1 : 0;
            Indices.LtpScaleIndex = (sbyte)idx;
        }
        else
        {
            Indices.LtpScaleIndex = 0;
        }

        ctrl.LtpScale = SilkTables.LtpScalesTableQ14[Indices.LtpScaleIndex] / 16384.0f;
    }

    // ------------------------------------------------------------------ find_LPC_FLP.c

    private void FindLpc(short* nlsfQ15, float* x, float minInvGain)
    {
        var a = stackalloc float[MaxLpcOrder];
        var aTmp = stackalloc float[MaxLpcOrder];
        var nlsf0Q15 = stackalloc short[MaxLpcOrder];
        var lpcRes = stackalloc float[MaxFrameLength + (MaxNbSubfr * MaxLpcOrder)];
        var subfrLength = SubfrLength + PredictLpcOrder;
        Indices.NlsfInterpCoefQ2 = 4;
        var resNrg = SilkEncoderFlp.BurgModified(a, x, minInvGain, subfrLength, NbSubfr, PredictLpcOrder);
        if (UseInterpolatedNlsfs != 0 && FirstFrameAfterReset == 0 && NbSubfr == MaxNbSubfr)
        {
            resNrg -= SilkEncoderFlp.BurgModified(aTmp, x + ((MaxNbSubfr / 2) * subfrLength), minInvGain, subfrLength, MaxNbSubfr / 2, PredictLpcOrder);
            SilkEncoderFlp.A2NlsfFlp(nlsfQ15, aTmp, PredictLpcOrder);
            var resNrg2nd = float.MaxValue;
            for (var k = 3; k >= 0; k--)
            {
                SilkEncoderDsp.Interpolate(nlsf0Q15, PrevNlsfqQ15, nlsfQ15, k, PredictLpcOrder);
                SilkEncoderFlp.Nlsf2AFlp(aTmp, nlsf0Q15, PredictLpcOrder);
                SilkEncoderFlp.LpcAnalysisFilter(lpcRes, aTmp, x, 2 * subfrLength, PredictLpcOrder);
                var resNrgInterp = (float)(SilkEncoderFlp.Energy(lpcRes + PredictLpcOrder, subfrLength - PredictLpcOrder) +
                                           SilkEncoderFlp.Energy(lpcRes + PredictLpcOrder + subfrLength, subfrLength - PredictLpcOrder));
                if (resNrgInterp < resNrg)
                {
                    resNrg = resNrgInterp;
                    Indices.NlsfInterpCoefQ2 = (sbyte)k;
                }
                else if (resNrgInterp > resNrg2nd)
                {
                    break;
                }

                resNrg2nd = resNrgInterp;
            }
        }

        if (Indices.NlsfInterpCoefQ2 == 4)
        {
            SilkEncoderFlp.A2NlsfFlp(nlsfQ15, a, PredictLpcOrder);
        }
    }

    // ------------------------------------------------------------------ process_NLSFs.c

    private void ProcessNlsfs(float* predCoef, short* pNlsfQ15)
    {
        var predCoefQ12 = stackalloc short[2 * MaxLpcOrder];
        var pNlsf0TempQ15 = stackalloc short[MaxLpcOrder];
        var pNlsfwQw = stackalloc short[MaxLpcOrder];
        var pNlsfw0TempQw = stackalloc short[MaxLpcOrder];

        var nlsfMuQ20 = SMLAWB((int)(0.003 * (1 << 20) + 0.5), (int)(-0.001 * (1 << 28) + 0.5), SpeechActivityQ8);
        if (NbSubfr == 2)
        {
            nlsfMuQ20 += nlsfMuQ20 >> 1;
        }

        SilkEncoderDsp.NlsfVqWeightsLaroia(pNlsfwQw, pNlsfQ15, PredictLpcOrder);
        var doInterpolate = UseInterpolatedNlsfs == 1 && Indices.NlsfInterpCoefQ2 < 4;
        if (doInterpolate)
        {
            SilkEncoderDsp.Interpolate(pNlsf0TempQ15, PrevNlsfqQ15, pNlsfQ15, Indices.NlsfInterpCoefQ2, PredictLpcOrder);
            SilkEncoderDsp.NlsfVqWeightsLaroia(pNlsfw0TempQw, pNlsf0TempQ15, PredictLpcOrder);
            var iSqrQ15 = (short)LSHIFT(SMULBB(Indices.NlsfInterpCoefQ2, Indices.NlsfInterpCoefQ2), 11);
            for (var i = 0; i < PredictLpcOrder; i++)
            {
                pNlsfwQw[i] = (short)((pNlsfwQw[i] >> 1) + (SMULBB(pNlsfw0TempQw[i], iSqrQ15) >> 16));
            }
        }

        fixed (sbyte* nlsfIndices = Indices.NlsfIndices)
        {
            SilkEncoderDsp.NlsfEncode(nlsfIndices, pNlsfQ15, NlsfCb, pNlsfwQw, nlsfMuQ20, NlsfMsvqSurvivors, Indices.SignalType);
        }

        SilkDsp.Nlsf2A(new Span<short>(predCoefQ12 + MaxLpcOrder, MaxLpcOrder), new ReadOnlySpan<short>(pNlsfQ15, PredictLpcOrder), PredictLpcOrder);
        if (doInterpolate)
        {
            SilkEncoderDsp.Interpolate(pNlsf0TempQ15, PrevNlsfqQ15, pNlsfQ15, Indices.NlsfInterpCoefQ2, PredictLpcOrder);
            SilkDsp.Nlsf2A(new Span<short>(predCoefQ12, MaxLpcOrder), new ReadOnlySpan<short>(pNlsf0TempQ15, PredictLpcOrder), PredictLpcOrder);
        }
        else
        {
            for (var i = 0; i < PredictLpcOrder; i++)
            {
                predCoefQ12[i] = predCoefQ12[MaxLpcOrder + i];
            }
        }

        for (var j = 0; j < 2; j++)
        {
            for (var i = 0; i < PredictLpcOrder; i++)
            {
                predCoef[(j * MaxLpcOrder) + i] = predCoefQ12[(j * MaxLpcOrder) + i] * (1.0f / 4096.0f);
            }
        }
    }

    // ------------------------------------------------------------------ process_gains_FLP.c

    private void ProcessGains(SilkEncoderControlFlp ctrl, int condCoding)
    {
        var pGainsQ16 = stackalloc int[MaxNbSubfr];
        int k;
        if (Indices.SignalType == TypeVoiced)
        {
            var s = 1.0f - (0.5f * SilkEncoderFlp.Sigmoid(0.25f * (ctrl.LtpredCodGain - 12.0f)));
            for (k = 0; k < NbSubfr; k++)
            {
                ctrl.Gains[k] *= s;
            }
        }

        var invMaxSqrVal = (float)(Math.Pow(2.0f, 0.33f * (21.0f - (SnrDbQ7 * (1 / 128.0f)))) / SubfrLength);
        for (k = 0; k < NbSubfr; k++)
        {
            var gain = ctrl.Gains[k];
            gain = (float)Math.Sqrt((gain * gain) + (ctrl.ResNrg[k] * invMaxSqrVal));
            ctrl.Gains[k] = CMin(gain, 32767.0f);
        }

        for (k = 0; k < NbSubfr; k++)
        {
            pGainsQ16[k] = (int)(ctrl.Gains[k] * 65536.0f);
        }

        for (k = 0; k < NbSubfr; k++)
        {
            ctrl.GainsUnqQ16[k] = pGainsQ16[k];
        }

        ctrl.LastGainIndexPrev = ShapeLastGainIndex;
        fixed (sbyte* gi = Indices.GainsIndices)
        {
            var lgi = ShapeLastGainIndex;
            SilkEncoderDsp.GainsQuant(gi, pGainsQ16, &lgi, condCoding == CodeConditionally ? 1 : 0, NbSubfr);
            ShapeLastGainIndex = lgi;
        }

        for (k = 0; k < NbSubfr; k++)
        {
            ctrl.Gains[k] = pGainsQ16[k] / 65536.0f;
        }

        if (Indices.SignalType == TypeVoiced)
        {
            Indices.QuantOffsetType = ctrl.LtpredCodGain + (InputTiltQ15 * (1.0f / 32768.0f)) > 1.0f ? (sbyte)0 : (sbyte)1;
        }

        var quantOffset = SilkTables.QuantizationOffsetsQ10[((Indices.SignalType >> 1) * 2) + Indices.QuantOffsetType] / 1024.0f;
        ctrl.Lambda = LambdaOffset
                      + (LambdaDelayedDecisions * NStatesDelayedDecision)
                      + (LambdaSpeechAct * SpeechActivityQ8 * (1.0f / 256.0f))
                      + (LambdaInputQuality * ctrl.InputQuality)
                      + (LambdaCodingQuality * ctrl.CodingQuality)
                      + (LambdaQuantOffset * quantOffset);
    }

    // ------------------------------------------------------------------ wrappers_FLP.c

    private void NsqWrapper(SilkEncoderControlFlp ctrl, SilkSideInfoIndices indices, SilkNsqState nsq, sbyte* pulses, float* x)
    {
        var x16 = stackalloc short[MaxFrameLength];
        var gainsQ16 = stackalloc int[MaxNbSubfr];
        var predCoefQ12 = stackalloc short[2 * MaxLpcOrder];
        var ltpCoefQ14 = stackalloc short[LtpOrder * MaxNbSubfr];
        var arQ13 = stackalloc short[MaxNbSubfr * MaxShapeLpcOrder];
        var lfShpQ14 = stackalloc int[MaxNbSubfr];
        var tiltQ14 = stackalloc int[MaxNbSubfr];
        var harmShapeGainQ14 = stackalloc int[MaxNbSubfr];
        int i, j;
        for (i = 0; i < NbSubfr; i++)
        {
            for (j = 0; j < ShapingLpcOrder; j++)
            {
                arQ13[(i * MaxShapeLpcOrder) + j] = (short)SilkEncoderFlp.Float2Int(ctrl.Ar[(i * MaxShapeLpcOrder) + j] * 8192.0f);
            }
        }

        for (i = 0; i < NbSubfr; i++)
        {
            lfShpQ14[i] = LSHIFT(SilkEncoderFlp.Float2Int(ctrl.LfArShp[i] * 16384.0f), 16) | (ushort)SilkEncoderFlp.Float2Int(ctrl.LfMaShp[i] * 16384.0f);
            tiltQ14[i] = SilkEncoderFlp.Float2Int(ctrl.Tilt[i] * 16384.0f);
            harmShapeGainQ14[i] = SilkEncoderFlp.Float2Int(ctrl.HarmShapeGain[i] * 16384.0f);
        }

        var lambdaQ10 = SilkEncoderFlp.Float2Int(ctrl.Lambda * 1024.0f);
        for (i = 0; i < NbSubfr * LtpOrder; i++)
        {
            ltpCoefQ14[i] = (short)SilkEncoderFlp.Float2Int(ctrl.LtpCoef[i] * 16384.0f);
        }

        for (j = 0; j < 2; j++)
        {
            for (i = 0; i < PredictLpcOrder; i++)
            {
                predCoefQ12[(j * MaxLpcOrder) + i] = (short)SilkEncoderFlp.Float2Int(ctrl.PredCoef[(j * MaxLpcOrder) + i] * 4096.0f);
            }
        }

        for (i = 0; i < NbSubfr; i++)
        {
            gainsQ16[i] = SilkEncoderFlp.Float2Int(ctrl.Gains[i] * 65536.0f);
        }

        int ltpScaleQ14 = indices.SignalType == TypeVoiced ? SilkTables.LtpScalesTableQ14[indices.LtpScaleIndex] : 0;
        for (i = 0; i < FrameLength; i++)
        {
            x16[i] = (short)SilkEncoderFlp.Float2Int(x[i]);
        }

        var p = new SilkNsqParams
        {
            LtpMemLength = LtpMemLength,
            FrameLength = FrameLength,
            SubfrLength = SubfrLength,
            NbSubfr = NbSubfr,
            PredictLpcOrder = PredictLpcOrder,
            ShapingLpcOrder = ShapingLpcOrder,
            WarpingQ16 = WarpingQ16,
            NStatesDelayedDecision = NStatesDelayedDecision,
        };
        if (NStatesDelayedDecision > 1 || WarpingQ16 > 0)
        {
            SilkNsq.NsqDelDec(p, nsq, indices, x16, pulses, predCoefQ12, ltpCoefQ14, arQ13, harmShapeGainQ14, tiltQ14, lfShpQ14, gainsQ16, ctrl.PitchL, lambdaQ10, ltpScaleQ14);
        }
        else
        {
            SilkNsq.Nsq(p, nsq, indices, x16, pulses, predCoefQ12, ltpCoefQ14, arQ13, harmShapeGainQ14, tiltQ14, lfShpQ14, gainsQ16, ctrl.PitchL, lambdaQ10, ltpScaleQ14);
        }
    }

    // ------------------------------------------------------------------ encode_indices.c

    /// <summary>silk_encode_indices.</summary>
    public void EncodeIndices(RangeCoder enc, int frameIndex, bool encodeLbrr, int condCoding)
    {
        var ix = encodeLbrr ? IndicesLbrr[frameIndex] : Indices;
        var typeOffset = (2 * ix.SignalType) + ix.QuantOffsetType;
        if (encodeLbrr || typeOffset >= 2)
        {
            enc.EncodeIcdf(typeOffset - 2, SilkTables.TypeOffsetVadIcdf, 8);
        }
        else
        {
            enc.EncodeIcdf(typeOffset, SilkTables.TypeOffsetNoVadIcdf, 8);
        }

        if (condCoding == CodeConditionally)
        {
            enc.EncodeIcdf(ix.GainsIndices[0], SilkTables.DeltaGainIcdf, 8);
        }
        else
        {
            enc.EncodeIcdf(ix.GainsIndices[0] >> 3, SilkTables.GainIcdf.AsSpan(ix.SignalType * 8), 8);
            enc.EncodeIcdf(ix.GainsIndices[0] & 7, SilkTables.Uniform8Icdf, 8);
        }

        for (var i = 1; i < NbSubfr; i++)
        {
            enc.EncodeIcdf(ix.GainsIndices[i], SilkTables.DeltaGainIcdf, 8);
        }

        var cb = NlsfCb;
        enc.EncodeIcdf(ix.NlsfIndices[0], cb.Cb1Icdf.AsSpan((ix.SignalType >> 1) * cb.NVectors), 8);
        Span<short> ecIx = stackalloc short[MaxLpcOrder];
        Span<byte> predQ8 = stackalloc byte[MaxLpcOrder];
        SilkDsp.NlsfUnpack(ecIx, predQ8, cb, ix.NlsfIndices[0]);
        for (var i = 0; i < cb.Order; i++)
        {
            int v = ix.NlsfIndices[i + 1];
            if (v >= 4)
            {
                enc.EncodeIcdf(2 * 4, cb.EcIcdf.AsSpan(ecIx[i]), 8);
                enc.EncodeIcdf(v - 4, SilkTables.NlsfExtIcdf, 8);
            }
            else if (v <= -4)
            {
                enc.EncodeIcdf(0, cb.EcIcdf.AsSpan(ecIx[i]), 8);
                enc.EncodeIcdf(-v - 4, SilkTables.NlsfExtIcdf, 8);
            }
            else
            {
                enc.EncodeIcdf(v + 4, cb.EcIcdf.AsSpan(ecIx[i]), 8);
            }
        }

        if (NbSubfr == MaxNbSubfr)
        {
            enc.EncodeIcdf(ix.NlsfInterpCoefQ2, SilkTables.NlsfInterpolationFactorIcdf, 8);
        }

        if (ix.SignalType == TypeVoiced)
        {
            var encodeAbsoluteLagIndex = true;
            if (condCoding == CodeConditionally && EcPrevSignalType == TypeVoiced)
            {
                var deltaLagIndex = ix.LagIndex - EcPrevLagIndex;
                if (deltaLagIndex < -8 || deltaLagIndex > 11)
                {
                    deltaLagIndex = 0;
                }
                else
                {
                    deltaLagIndex += 9;
                    encodeAbsoluteLagIndex = false;
                }

                enc.EncodeIcdf(deltaLagIndex, SilkTables.PitchDeltaIcdf, 8);
            }

            if (encodeAbsoluteLagIndex)
            {
                var pitchHighBits = ix.LagIndex / (FsKhz >> 1);
                var pitchLowBits = ix.LagIndex - SMULBB(pitchHighBits, FsKhz >> 1);
                enc.EncodeIcdf(pitchHighBits, SilkTables.PitchLagIcdf, 8);
                enc.EncodeIcdf(pitchLowBits, PitchLagLowBitsIcdf, 8);
            }

            EcPrevLagIndex = ix.LagIndex;
            enc.EncodeIcdf(ix.ContourIndex, PitchContourIcdf, 8);
            enc.EncodeIcdf(ix.PerIndex, SilkTables.LtpPerIndexIcdf, 8);
            for (var k = 0; k < NbSubfr; k++)
            {
                enc.EncodeIcdf(ix.LtpIndex[k], SilkTables.LtpGainIcdfPtrs[ix.PerIndex], 8);
            }

            if (condCoding == CodeIndependently)
            {
                enc.EncodeIcdf(ix.LtpScaleIndex, SilkTables.LtpScaleIcdf, 8);
            }
        }

        EcPrevSignalType = ix.SignalType;
        enc.EncodeIcdf(ix.Seed, SilkTables.Uniform4Icdf, 8);
    }
}

/// <summary>silk_encoder: the SILK encoder super-structure (enc_API.c).</summary>
internal sealed unsafe class SilkEncoder
{
    public const int MaxNbSubfr = 4;
    public const int MaxFrameLength = 320;
    public const int MaxLpcOrder = 16;
    public const int MaxShapeLpcOrder = 24;
    public const int LtpOrder = 5;
    public const int LaShapeMs = 5;
    public const int MaxFramesPerPacket = 3;

    private const int TypeNoVoiceActivity = 0;
    private const int CodeIndependently = 0;
    private const int CodeIndependentlyNoLtpScaling = 1;
    private const int CodeConditionally = 2;
    private const int BitreservoirDecayTimeMs = 500;
    private const int MaxBandwidthSwitchDelayMs = 5000;

    public readonly SilkStereoEncState SStereo = new();
    public int NBitsUsedLbrr;
    public int NBitsExceeded;
    public int NChannelsApi;
    public int NChannelsInternal;
    public int NPrevChannelsInternal;
    public int TimeSinceSwitchAllowedMs;
    public int AllowBandwidthSwitch;
    public int PrevDecodeOnlyMiddle;
    public readonly SilkChannelEncoder[] StateFxx = [new(), new()];

    private readonly SilkResampler _tempResampler = new();
    private readonly SilkLpState _saveLp = new();
    private short[] _buf = new short[960];

    internal static T* Pinned<T>(int length, out T[] array) where T : unmanaged
    {
        array = GC.AllocateArray<T>(length, pinned: true);
        return (T*)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(array));
    }

    /// <summary>silk_InitEncoder followed by silk_QueryEncoder into status.</summary>
    public int Init(int channels, SilkEncControl status)
    {
        SStereo.Clear();
        NBitsUsedLbrr = 0;
        NBitsExceeded = 0;
        NPrevChannelsInternal = 0;
        TimeSinceSwitchAllowedMs = 0;
        AllowBandwidthSwitch = 0;
        PrevDecodeOnlyMiddle = 0;
        for (var n = 0; n < channels; n++)
        {
            StateFxx[n].InitEncoder();
        }

        NChannelsApi = 1;
        NChannelsInternal = 1;
        Query(status);
        return 0;
    }

    private void Query(SilkEncControl s)
    {
        var st = StateFxx[0];
        s.NChannelsApi = NChannelsApi;
        s.NChannelsInternal = NChannelsInternal;
        s.ApiSampleRate = st.ApiFsHz;
        s.MaxInternalSampleRate = st.MaxInternalFsHz;
        s.MinInternalSampleRate = st.MinInternalFsHz;
        s.DesiredInternalSampleRate = st.DesiredInternalFsHz;
        s.PayloadSizeMs = st.PacketSizeMs;
        s.BitRate = st.TargetRateBps;
        s.PacketLossPercentage = st.PacketLossPerc;
        s.Complexity = st.Complexity;
        s.UseInBandFec = st.UseInBandFec;
        s.UseDtx = st.UseDtx;
        s.UseCbr = st.UseCbr;
        s.InternalSampleRate = SMULBB(st.FsKhz, 1000);
        s.AllowBandwidthSwitch = st.AllowBandwidthSwitch;
        s.InWbModeWithoutVariableLp = st.FsKhz == 16 && st.SLp.Mode == 0 ? 1 : 0;
    }

    private static short Res2Int16(float x)
    {
        x *= 32768.0f;
        x = x > -32768 ? x : -32768;
        x = x < 32767 ? x : 32767;
        return (short)SilkEncoderFlp.Float2Int(x);
    }

    /// <summary>silk_HP_variable_cutoff.</summary>
    private void HpVariableCutoff()
    {
        var c = StateFxx[0];
        if (c.PrevSignalType != 2)
        {
            return;
        }

        var pitchFreqHzQ16 = LSHIFT(c.FsKhz * 1000, 16) / c.PrevLag;
        var pitchFreqLogQ7 = Lin2Log(pitchFreqHzQ16) - (16 << 7);
        var qualityQ15 = c.InputQualityBandsQ15[0];
        pitchFreqLogQ7 = SMLAWB(pitchFreqLogQ7, SMULWB(LSHIFT(-qualityQ15, 2), qualityQ15), pitchFreqLogQ7 - (Lin2Log(60 << 16) - (16 << 7)));
        var deltaFreqQ7 = pitchFreqLogQ7 - (c.VariableHpSmth1Q15 >> 8);
        if (deltaFreqQ7 < 0)
        {
            deltaFreqQ7 *= 3;
        }

        const int maxDelta = (int)(0.4f * (1 << 7) + 0.5);
        deltaFreqQ7 = LIMIT(deltaFreqQ7, -maxDelta, maxDelta);
        c.VariableHpSmth1Q15 = SMLAWB(c.VariableHpSmth1Q15, SMULBB(c.SpeechActivityQ8, deltaFreqQ7), (int)(0.1f * (1 << 16) + 0.5));
        c.VariableHpSmth1Q15 = LIMIT(c.VariableHpSmth1Q15, LSHIFT(Lin2Log(60), 8), LSHIFT(Lin2Log(100), 8));
    }

    /// <summary>silk_Encode. samplesIn holds nSamplesIn frames of interleaved float audio.</summary>
    public int Encode(SilkEncControl encControl, float* samplesIn, int nSamplesIn, RangeCoder enc, ref int nBytesOut, int prefillFlag, int activity)
    {
        int n, i, ret = 0;
        int tmpPayloadSizeMs = 0, tmpComplexity = 0;
        var msTargetRatesBps = stackalloc int[2];
        var s0 = StateFxx[0];
        var s1 = StateFxx[1];

        if (encControl.ReducedDependency != 0)
        {
            for (n = 0; n < encControl.NChannelsApi; n++)
            {
                StateFxx[n].FirstFrameAfterReset = 1;
            }
        }

        for (n = 0; n < encControl.NChannelsApi; n++)
        {
            StateFxx[n].NFramesEncoded = 0;
        }

        encControl.SwitchReady = 0;

        if (encControl.NChannelsInternal > NChannelsInternal)
        {
            s1.InitEncoder();
            SStereo.PredPrevQ13[0] = 0;
            SStereo.PredPrevQ13[1] = 0;
            SStereo.SSide[0] = 0;
            SStereo.SSide[1] = 0;
            SStereo.MidSideAmpQ0[0] = 0;
            SStereo.MidSideAmpQ0[1] = 1;
            SStereo.MidSideAmpQ0[2] = 0;
            SStereo.MidSideAmpQ0[3] = 1;
            SStereo.WidthPrevQ14 = 0;
            SStereo.SmthWidthQ14 = 1 << 14;
            if (NChannelsApi == 2)
            {
                s1.ResamplerState.CopyFrom(s0.ResamplerState);
                s1.InHpState[0] = s0.InHpState[0];
                s1.InHpState[1] = s0.InHpState[1];
            }
        }

        var transition = encControl.PayloadSizeMs != s0.PacketSizeMs || NChannelsInternal != encControl.NChannelsInternal;
        NChannelsApi = encControl.NChannelsApi;
        NChannelsInternal = encControl.NChannelsInternal;

        var nBlocksOf10ms = 100 * nSamplesIn / encControl.ApiSampleRate;
        var totBlocks = nBlocksOf10ms > 1 ? nBlocksOf10ms >> 1 : 1;
        var currBlock = 0;
        if (prefillFlag != 0)
        {
            if (nBlocksOf10ms != 1)
            {
                return -101;
            }

            if (prefillFlag == 2)
            {
                _saveLp.CopyFrom(s0.SLp);
                _saveLp.SavedFsKhz = s0.FsKhz;
            }

            for (n = 0; n < encControl.NChannelsInternal; n++)
            {
                StateFxx[n].InitEncoder();
                if (prefillFlag == 2)
                {
                    StateFxx[n].SLp.CopyFrom(_saveLp);
                }
            }

            tmpPayloadSizeMs = encControl.PayloadSizeMs;
            encControl.PayloadSizeMs = 10;
            tmpComplexity = encControl.Complexity;
            encControl.Complexity = 0;
            for (n = 0; n < encControl.NChannelsInternal; n++)
            {
                StateFxx[n].ControlledSinceLastPayload = 0;
                StateFxx[n].PrefillFlag = 1;
            }
        }
        else
        {
            if (nBlocksOf10ms * encControl.ApiSampleRate != 100 * nSamplesIn || nSamplesIn < 0)
            {
                return -101;
            }

            if (1000 * nSamplesIn > encControl.PayloadSizeMs * encControl.ApiSampleRate)
            {
                return -101;
            }
        }

        for (n = 0; n < encControl.NChannelsInternal; n++)
        {
            var forceFsKhz = n == 1 ? s0.FsKhz : 0;
            if ((ret = StateFxx[n].ControlEncoder(encControl, AllowBandwidthSwitch, n, forceFsKhz, _tempResampler)) != 0)
            {
                return ret;
            }

            if (StateFxx[n].FirstFrameAfterReset != 0 || transition)
            {
                for (i = 0; i < s0.NFramesPerPacket; i++)
                {
                    StateFxx[n].LbrrFlags[i] = 0;
                }
            }

            StateFxx[n].InDtx = StateFxx[n].UseDtx;
        }

        var nSamplesToBufferMax = 10 * nBlocksOf10ms * s0.FsKhz;
        var nSamplesFromInputMax = nSamplesToBufferMax * s0.ApiFsHz / (s0.FsKhz * 1000);
        if (_buf.Length < nSamplesFromInputMax)
        {
            _buf = new short[nSamplesFromInputMax];
        }

        var buf = _buf;
        Span<byte> iCdf = stackalloc byte[2];
        while (true)
        {
            var currNBitsUsedLbrr = 0;
            var nSamplesToBuffer = s0.FrameLength - s0.InputBufIx;
            nSamplesToBuffer = Math.Min(nSamplesToBuffer, nSamplesToBufferMax);
            var nSamplesFromInput = nSamplesToBuffer * s0.ApiFsHz / (s0.FsKhz * 1000);
            if (encControl.NChannelsApi == 2 && encControl.NChannelsInternal == 2)
            {
                var id = s0.NFramesEncoded;
                for (n = 0; n < nSamplesFromInput; n++)
                {
                    buf[n] = Res2Int16(samplesIn[2 * n]);
                }

                if (NPrevChannelsInternal == 1 && id == 0)
                {
                    s1.ResamplerState.CopyFrom(s0.ResamplerState);
                }

                s0.ResamplerState.Process(new Span<short>(s0.InputBuf + s0.InputBufIx + 2, MaxFrameLength + 2 - s0.InputBufIx - 2), buf, nSamplesFromInput);
                s0.InputBufIx += nSamplesToBuffer;

                nSamplesToBuffer = s1.FrameLength - s1.InputBufIx;
                nSamplesToBuffer = Math.Min(nSamplesToBuffer, 10 * nBlocksOf10ms * s1.FsKhz);
                for (n = 0; n < nSamplesFromInput; n++)
                {
                    buf[n] = Res2Int16(samplesIn[(2 * n) + 1]);
                }

                s1.ResamplerState.Process(new Span<short>(s1.InputBuf + s1.InputBufIx + 2, MaxFrameLength + 2 - s1.InputBufIx - 2), buf, nSamplesFromInput);
                s1.InputBufIx += nSamplesToBuffer;
            }
            else if (encControl.NChannelsApi == 2 && encControl.NChannelsInternal == 1)
            {
                for (n = 0; n < nSamplesFromInput; n++)
                {
                    int sum = Res2Int16(samplesIn[2 * n] + samplesIn[(2 * n) + 1]);
                    buf[n] = (short)RSHIFT_ROUND(sum, 1);
                }

                s0.ResamplerState.Process(new Span<short>(s0.InputBuf + s0.InputBufIx + 2, MaxFrameLength + 2 - s0.InputBufIx - 2), buf, nSamplesFromInput);
                if (NPrevChannelsInternal == 2 && s0.NFramesEncoded == 0)
                {
                    s1.ResamplerState.Process(new Span<short>(s1.InputBuf + s1.InputBufIx + 2, MaxFrameLength + 2 - s1.InputBufIx - 2), buf, nSamplesFromInput);
                    for (n = 0; n < s0.FrameLength; n++)
                    {
                        s0.InputBuf[s0.InputBufIx + n + 2] = (short)((s0.InputBuf[s0.InputBufIx + n + 2] + s1.InputBuf[s1.InputBufIx + n + 2]) >> 1);
                    }
                }

                s0.InputBufIx += nSamplesToBuffer;
            }
            else
            {
                for (n = 0; n < nSamplesFromInput; n++)
                {
                    buf[n] = Res2Int16(samplesIn[n]);
                }

                s0.ResamplerState.Process(new Span<short>(s0.InputBuf + s0.InputBufIx + 2, MaxFrameLength + 2 - s0.InputBufIx - 2), buf, nSamplesFromInput);
                s0.InputBufIx += nSamplesToBuffer;
            }

            samplesIn += nSamplesFromInput * encControl.NChannelsApi;
            nSamplesIn -= nSamplesFromInput;

            AllowBandwidthSwitch = 0;

            if (s0.InputBufIx >= s0.FrameLength)
            {
                if (s0.NFramesEncoded == 0 && prefillFlag == 0)
                {
                    iCdf[0] = (byte)(256 - (256 >> ((s0.NFramesPerPacket + 1) * encControl.NChannelsInternal)));
                    iCdf[1] = 0;
                    enc.EncodeIcdf(0, iCdf, 8);
                    currNBitsUsedLbrr = enc.Tell();

                    for (n = 0; n < encControl.NChannelsInternal; n++)
                    {
                        var lbrrSymbol = 0;
                        for (i = 0; i < StateFxx[n].NFramesPerPacket; i++)
                        {
                            lbrrSymbol |= LSHIFT(StateFxx[n].LbrrFlags[i], i);
                        }

                        StateFxx[n].LbrrFlag = lbrrSymbol > 0 ? 1 : 0;
                        if (lbrrSymbol != 0 && StateFxx[n].NFramesPerPacket > 1)
                        {
                            enc.EncodeIcdf(lbrrSymbol - 1, SilkTables.LbrrFlagsIcdfPtr[StateFxx[n].NFramesPerPacket - 2], 8);
                        }
                    }

                    for (i = 0; i < s0.NFramesPerPacket; i++)
                    {
                        for (n = 0; n < encControl.NChannelsInternal; n++)
                        {
                            if (StateFxx[n].LbrrFlags[i] != 0)
                            {
                                if (encControl.NChannelsInternal == 2 && n == 0)
                                {
                                    fixed (sbyte* pi = &SStereo.PredIx[i * 6])
                                    {
                                        SilkEncoderDsp.StereoEncodePred(enc, pi);
                                    }

                                    if (s1.LbrrFlags[i] == 0)
                                    {
                                        SilkEncoderDsp.StereoEncodeMidOnly(enc, SStereo.MidOnlyFlags[i]);
                                    }
                                }

                                var condCoding = i > 0 && StateFxx[n].LbrrFlags[i - 1] != 0 ? CodeConditionally : CodeIndependently;
                                StateFxx[n].EncodeIndices(enc, i, true, condCoding);
                                var lix = StateFxx[n].IndicesLbrr[i];
                                SilkEncoderDsp.EncodePulses(enc, lix.SignalType, lix.QuantOffsetType, StateFxx[n].PulsesLbrr + (i * MaxFrameLength), StateFxx[n].FrameLength);
                            }
                        }
                    }

                    for (n = 0; n < encControl.NChannelsInternal; n++)
                    {
                        Array.Clear(StateFxx[n].LbrrFlags);
                    }

                    currNBitsUsedLbrr = enc.Tell() - currNBitsUsedLbrr;
                }

                HpVariableCutoff();

                var nBits = encControl.BitRate * encControl.PayloadSizeMs / 1000;
                if (prefillFlag == 0)
                {
                    if (currNBitsUsedLbrr < 10)
                    {
                        NBitsUsedLbrr = 0;
                    }
                    else if (NBitsUsedLbrr < 10)
                    {
                        NBitsUsedLbrr = currNBitsUsedLbrr;
                    }
                    else
                    {
                        NBitsUsedLbrr = (NBitsUsedLbrr + currNBitsUsedLbrr) / 2;
                    }

                    nBits -= NBitsUsedLbrr;
                }

                nBits /= s0.NFramesPerPacket;
                var targetRateBps = encControl.PayloadSizeMs == 10 ? SMULBB(nBits, 100) : SMULBB(nBits, 50);
                targetRateBps -= NBitsExceeded * 1000 / BitreservoirDecayTimeMs;
                if (prefillFlag == 0 && s0.NFramesEncoded > 0)
                {
                    var bitsBalance = enc.Tell() - NBitsUsedLbrr - (nBits * s0.NFramesEncoded);
                    targetRateBps -= bitsBalance * 1000 / BitreservoirDecayTimeMs;
                }

                targetRateBps = LIMIT(targetRateBps, encControl.BitRate, 5000);

                if (encControl.NChannelsInternal == 2)
                {
                    var fe = s0.NFramesEncoded;
                    fixed (sbyte* predIx = &SStereo.PredIx[fe * 6])
                    fixed (sbyte* midOnly = &SStereo.MidOnlyFlags[fe])
                    {
                        SilkEncoderDsp.StereoLrToMs(SStereo, s0.InputBuf + 2, s1.InputBuf + 2, predIx, midOnly, msTargetRatesBps, targetRateBps,
                            s0.SpeechActivityQ8, encControl.ToMono, s0.FsKhz, s0.FrameLength);
                    }

                    if (SStereo.MidOnlyFlags[fe] == 0)
                    {
                        if (PrevDecodeOnlyMiddle == 1)
                        {
                            s1.ShapeLastGainIndex = 0;
                            s1.ShapeHarmShapeGainSmth = 0;
                            s1.ShapeTiltSmth = 0;
                            s1.SNsq.Clear();
                            new Span<short>(s1.PrevNlsfqQ15, MaxLpcOrder).Clear();
                            s1.SLp.InLpState[0] = 0;
                            s1.SLp.InLpState[1] = 0;
                            s1.PrevLag = 100;
                            s1.SNsq.LagPrev = 100;
                            s1.ShapeLastGainIndex = 10;
                            s1.PrevSignalType = TypeNoVoiceActivity;
                            s1.SNsq.PrevGainQ16 = 65536;
                            s1.FirstFrameAfterReset = 1;
                        }

                        s1.EncodeDoVad(activity);
                    }
                    else
                    {
                        s1.VadFlags[fe] = 0;
                    }

                    if (prefillFlag == 0)
                    {
                        fixed (sbyte* predIx = &SStereo.PredIx[fe * 6])
                        {
                            SilkEncoderDsp.StereoEncodePred(enc, predIx);
                        }

                        if (s1.VadFlags[fe] == 0)
                        {
                            SilkEncoderDsp.StereoEncodeMidOnly(enc, SStereo.MidOnlyFlags[fe]);
                        }
                    }
                }
                else
                {
                    s0.InputBuf[0] = SStereo.SMid[0];
                    s0.InputBuf[1] = SStereo.SMid[1];
                    SStereo.SMid[0] = s0.InputBuf[s0.FrameLength];
                    SStereo.SMid[1] = s0.InputBuf[s0.FrameLength + 1];
                }

                s0.EncodeDoVad(activity);

                for (n = 0; n < encControl.NChannelsInternal; n++)
                {
                    var maxBits = encControl.MaxBits;
                    if (totBlocks == 2 && currBlock == 0)
                    {
                        maxBits = maxBits * 3 / 5;
                    }
                    else if (totBlocks == 3)
                    {
                        if (currBlock == 0)
                        {
                            maxBits = maxBits * 2 / 5;
                        }
                        else if (currBlock == 1)
                        {
                            maxBits = maxBits * 3 / 4;
                        }
                    }

                    var useCbr = encControl.UseCbr != 0 && currBlock == totBlocks - 1 ? 1 : 0;
                    int channelRateBps;
                    if (encControl.NChannelsInternal == 1)
                    {
                        channelRateBps = targetRateBps;
                    }
                    else
                    {
                        channelRateBps = msTargetRatesBps[n];
                        if (n == 0 && msTargetRatesBps[1] > 0)
                        {
                            useCbr = 0;
                            maxBits -= encControl.MaxBits / (totBlocks * 2);
                        }
                    }

                    if (channelRateBps > 0)
                    {
                        StateFxx[n].ControlSnr(channelRateBps);
                        int condCoding;
                        if (s0.NFramesEncoded - n <= 0)
                        {
                            condCoding = CodeIndependently;
                        }
                        else if (n > 0 && PrevDecodeOnlyMiddle != 0)
                        {
                            condCoding = CodeIndependentlyNoLtpScaling;
                        }
                        else
                        {
                            condCoding = CodeConditionally;
                        }

                        ret = StateFxx[n].EncodeFrame(out nBytesOut, enc, condCoding, maxBits, useCbr);
                    }

                    StateFxx[n].ControlledSinceLastPayload = 0;
                    StateFxx[n].InputBufIx = 0;
                    StateFxx[n].NFramesEncoded++;
                }

                PrevDecodeOnlyMiddle = SStereo.MidOnlyFlags[s0.NFramesEncoded - 1];

                if (nBytesOut > 0 && s0.NFramesEncoded == s0.NFramesPerPacket)
                {
                    var flags = 0;
                    for (n = 0; n < encControl.NChannelsInternal; n++)
                    {
                        for (i = 0; i < StateFxx[n].NFramesPerPacket; i++)
                        {
                            flags = LSHIFT(flags, 1);
                            flags |= (byte)StateFxx[n].VadFlags[i];
                        }

                        flags = LSHIFT(flags, 1);
                        flags |= StateFxx[n].LbrrFlag;
                    }

                    if (prefillFlag == 0)
                    {
                        enc.PatchInitialBits((uint)flags, (s0.NFramesPerPacket + 1) * encControl.NChannelsInternal);
                    }

                    if (s0.InDtx != 0 && (encControl.NChannelsInternal == 1 || s1.InDtx != 0))
                    {
                        nBytesOut = 0;
                    }

                    NBitsExceeded += nBytesOut * 8;
                    NBitsExceeded -= encControl.BitRate * encControl.PayloadSizeMs / 1000;
                    NBitsExceeded = LIMIT(NBitsExceeded, 0, 10000);

                    var speechActThrForSwitchQ8 = SMLAWB((int)(0.05f * (1 << 8) + 0.5),
                        (int)((1 - 0.05f) / MaxBandwidthSwitchDelayMs * (1 << (16 + 8)) + 0.5), TimeSinceSwitchAllowedMs);
                    if (s0.SpeechActivityQ8 < speechActThrForSwitchQ8)
                    {
                        AllowBandwidthSwitch = 1;
                        TimeSinceSwitchAllowedMs = 0;
                    }
                    else
                    {
                        AllowBandwidthSwitch = 0;
                        TimeSinceSwitchAllowedMs += encControl.PayloadSizeMs;
                    }
                }

                if (nSamplesIn == 0)
                {
                    break;
                }
            }
            else
            {
                break;
            }

            currBlock++;
        }

        NPrevChannelsInternal = encControl.NChannelsInternal;
        encControl.AllowBandwidthSwitch = AllowBandwidthSwitch;
        encControl.InWbModeWithoutVariableLp = s0.FsKhz == 16 && s0.SLp.Mode == 0 ? 1 : 0;
        encControl.InternalSampleRate = SMULBB(s0.FsKhz, 1000);
        encControl.StereoWidthQ14 = encControl.ToMono != 0 ? 0 : SStereo.SmthWidthQ14;
        if (prefillFlag != 0)
        {
            encControl.PayloadSizeMs = tmpPayloadSizeMs;
            encControl.Complexity = tmpComplexity;
            for (n = 0; n < encControl.NChannelsInternal; n++)
            {
                StateFxx[n].ControlledSinceLastPayload = 0;
                StateFxx[n].PrefillFlag = 0;
            }
        }

        encControl.SignalType = s0.Indices.SignalType;
        encControl.Offset = SilkTables.QuantizationOffsetsQ10[((s0.Indices.SignalType >> 1) * 2) + s0.Indices.QuantOffsetType];
        return ret;
    }
}
