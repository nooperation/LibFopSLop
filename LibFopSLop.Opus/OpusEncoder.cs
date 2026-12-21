// Port of libopus 1.6.1 src/opus_encoder.c (float build, no DRED/QEXT/surround masking) (see docs/opus-upstream.md).
// Copyright (c) 2010-2012 Xiph.Org Foundation, Skype Limited.
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE-Opus.txt)

namespace LibFopSLop.Opus;

/// <summary>OPUS_APPLICATION_* values.</summary>
public enum OpusApplication
{
    Voip = 2048,
    Audio = 2049,
    RestrictedLowDelay = 2051,
}

/// <summary>An Opus encoder (opus_encoder_create / opus_encode / opus_encoder_ctl).</summary>
public sealed unsafe class OpusEncoder
{
    public const int Auto = -1000;
    public const int BitrateMax = -1;
    public const int BandwidthNarrowband = 1101;
    public const int BandwidthMediumband = 1102;
    public const int BandwidthWideband = 1103;
    public const int BandwidthSuperwideband = 1104;
    public const int BandwidthFullband = 1105;
    public const int SignalVoice = 3001;
    public const int SignalMusic = 3002;
    public const int ModeSilkOnly = OpusDecoder.ModeSilkOnly;
    public const int ModeHybrid = OpusDecoder.ModeHybrid;
    public const int ModeCeltOnly = OpusDecoder.ModeCeltOnly;

    private const int MaxEncoderBuffer = 480;
    private const float VerySmall = 1e-30f;
    private const float PseudoSnrThreshold = 316.23f;
    private const float DtxActivityThreshold = 0.1f;
    private const int NbSpeechFramesBeforeDtx = 10;
    private const int MaxConsecutiveDtx = 20;
    private const int VariableHpMinCutoffHz = 60;
    private const int PacketSizeCap = 1276;

    private static readonly int[] MonoVoiceBandwidthThresholds = [9000, 700, 9000, 700, 13500, 1000, 14000, 2000];
    private static readonly int[] MonoMusicBandwidthThresholds = [9000, 700, 9000, 700, 11000, 1000, 12000, 2000];
    private static readonly int[] StereoVoiceBandwidthThresholds = [9000, 700, 9000, 700, 13500, 1000, 14000, 2000];
    private static readonly int[] StereoMusicBandwidthThresholds = [9000, 700, 9000, 700, 11000, 1000, 12000, 2000];
    private const int StereoVoiceThreshold = 19000;
    private const int StereoMusicThreshold = 17000;
    private static readonly int[,] ModeThresholds = { { 64000, 10000 }, { 44000, 10000 } };
    private static readonly int[] FecThresholds = [12000, 1000, 14000, 1000, 16000, 1000, 20000, 1000, 22000, 1000];

    private readonly CeltEncoder _celt;
    private readonly SilkEncoder _silk = new();
    private readonly SilkEncControl _silkMode = new();
    private readonly SilkEncControl _silkDummy = new();
    private readonly int _fs;
    private readonly int _channels;
    private readonly OpusApplication _application;
    private readonly int _delayCompensation;
    private readonly int _encoderBuffer;

    // Settings.
    private int _forceChannels = Auto;
    private int _signalType = Auto;
    private int _userBandwidth = Auto;
    private int _maxBandwidth = BandwidthFullband;
    private int _userForcedMode = Auto;
    private int _voiceRatio = -1;
    private bool _useVbr = true;
    private bool _vbrConstraint = true;
    private int _bitrateBps;
    private int _userBitrateBps = Auto;
    private int _lsbDepth = 24;
    private bool _useDtx;
    private int _complexity = 9;
    private int _packetLossPercentage;
    private int _fecConfig;

    // State cleared on reset (OPUS_ENCODER_RESET_START onwards).
    private int _streamChannels;
    private short _hybridStereoWidthQ14;
    private int _variableHpSmth2Q15;
    private float _prevHbGain;
    private readonly float[] _hpMem = new float[4];
    private int _mode;
    private int _prevMode;
    private int _prevChannels;
    private int _prevFramesize;
    private int _bandwidth;
    private int _autoBandwidth;
    private bool _first;
    private float _widthXx, _widthXy, _widthYy, _smoothedWidth, _maxFollower;
    private int _detectedBandwidth;
    private int _nbNoActivityMsQ1;
    private float _peakSignalEnergy;
    private uint _rangeFinal;
    private bool _silkBwSwitch;
    private bool _nonfinalFrame;
    private readonly float[] _delayBuffer;

    // Scratch.
    private readonly float[] _pcmIn;
    private readonly float[] _pcmBuf;
    private readonly byte[] _packet = new byte[PacketSizeCap * 6];
    private readonly byte[] _dummy = new byte[2];
    private byte[] _repacketBuf = new byte[PacketSizeCap * 2];
    private readonly float[] _tmpPrefill;
    private readonly RangeCoder _enc = new();
    private readonly AnalysisInfo _analysisInfo = new();
    private readonly TonalityAnalysis _analysis;
    private bool _analysisRan;
    private int _analysisReadPosBak;
    private int _analysisReadSubframeBak;

    public OpusEncoder(int sampleRate, int channels, OpusApplication application)
    {
        if (sampleRate is not (48000 or 24000 or 16000 or 12000 or 8000) || channels is not (1 or 2)
            || application is not (OpusApplication.Voip or OpusApplication.Audio or OpusApplication.RestrictedLowDelay))
        {
            throw new ArgumentException("Unsupported Opus encoder configuration.");
        }

        _fs = sampleRate;
        _channels = channels;
        _application = application;
        _celt = new CeltEncoder(sampleRate, channels);
        _analysis = new TonalityAnalysis(sampleRate);
        _celt.Complexity = _complexity;
        _bitrateBps = 3000 + (sampleRate * channels);
        _encoderBuffer = sampleRate / 100;
        _delayCompensation = sampleRate / 250;
        _delayBuffer = new float[MaxEncoderBuffer * 2];
        _pcmIn = new float[sampleRate / 50 * 6 * channels];
        _pcmBuf = new float[((sampleRate / 250) + (sampleRate / 50 * 3)) * channels];
        _tmpPrefill = new float[channels * sampleRate / 400];
        _silk.Init(channels, _silkMode);
        _silkMode.NChannelsApi = channels;
        _silkMode.NChannelsInternal = channels;
        _silkMode.ApiSampleRate = sampleRate;
        _silkMode.MaxInternalSampleRate = 16000;
        _silkMode.MinInternalSampleRate = 8000;
        _silkMode.DesiredInternalSampleRate = 16000;
        _silkMode.PayloadSizeMs = 20;
        _silkMode.BitRate = 25000;
        _silkMode.PacketLossPercentage = 0;
        _silkMode.Complexity = 9;
        _silkMode.UseInBandFec = 0;
        _silkMode.UseDred = 0;
        _silkMode.UseDtx = 0;
        _silkMode.UseCbr = 0;
        _silkMode.ReducedDependency = 0;
        ResetState();
    }

    public int SampleRate => _fs;

    public int Channels => _channels;

    public OpusApplication Application => _application;

    /// <summary>OPUS_GET_FINAL_RANGE of the last packet.</summary>
    public uint FinalRange => _rangeFinal;

    /// <summary>OPUS_GET_LOOKAHEAD.</summary>
    public int Lookahead => _application == OpusApplication.RestrictedLowDelay ? _fs / 400 : (_fs / 400) + _delayCompensation;

    /// <summary>OPUS_SET_BITRATE: bits per second, <see cref="Auto"/> or <see cref="BitrateMax"/>.</summary>
    public int Bitrate
    {
        get => UserBitrateToBitrate(_prevFramesize, 1276);
        set
        {
            if (value != Auto && value != BitrateMax)
            {
                if (value <= 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(value));
                }

                value = value <= 500 ? 500 : Math.Min(value, 750000 * _channels);
            }

            _userBitrateBps = value;
        }
    }

    public int Complexity
    {
        get => _complexity;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 0);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 10);
            _complexity = value;
            _silkMode.Complexity = value;
            _celt.Complexity = value;
        }
    }

    public bool Vbr
    {
        get => _useVbr;
        set
        {
            _useVbr = value;
            _silkMode.UseCbr = value ? 0 : 1;
        }
    }

    public bool VbrConstraint
    {
        get => _vbrConstraint;
        set => _vbrConstraint = value;
    }

    /// <summary>OPUS_SET_FORCE_CHANNELS: <see cref="Auto"/>, 1 or 2.</summary>
    public int ForceChannels
    {
        get => _forceChannels;
        set
        {
            if ((value < 1 || value > _channels) && value != Auto)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            _forceChannels = value;
        }
    }

    public int MaxBandwidth
    {
        get => _maxBandwidth;
        set
        {
            if (value is < BandwidthNarrowband or > BandwidthFullband)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            _maxBandwidth = value;
            _silkMode.MaxInternalSampleRate = value == BandwidthNarrowband ? 8000 : value == BandwidthMediumband ? 12000 : 16000;
        }
    }

    /// <summary>OPUS_SET_BANDWIDTH: a bandwidth constant or <see cref="Auto"/>.</summary>
    public int Bandwidth
    {
        get => _bandwidth;
        set
        {
            if ((value is < BandwidthNarrowband or > BandwidthFullband) && value != Auto)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            _userBandwidth = value;
            _silkMode.MaxInternalSampleRate = value == BandwidthNarrowband ? 8000 : value == BandwidthMediumband ? 12000 : 16000;
        }
    }

    /// <summary>OPUS_SET_SIGNAL: <see cref="Auto"/>, <see cref="SignalVoice"/> or <see cref="SignalMusic"/>.</summary>
    public int Signal
    {
        get => _signalType;
        set
        {
            if (value != Auto && value != SignalVoice && value != SignalMusic)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            _signalType = value;
        }
    }

    /// <summary>OPUS_SET_FORCE_MODE (private CTL): <see cref="Auto"/> or a MODE_* value.</summary>
    public int ForceMode
    {
        get => _userForcedMode;
        set
        {
            if ((value < ModeSilkOnly || value > ModeCeltOnly) && value != Auto)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            _userForcedMode = value;
        }
    }

    public int PacketLossPercentage
    {
        get => _packetLossPercentage;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 0);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 100);
            _packetLossPercentage = value;
            _silkMode.PacketLossPercentage = value;
            _celt.LossRate = value;
        }
    }

    /// <summary>OPUS_SET_INBAND_FEC: 0, 1 or 2.</summary>
    public int InbandFec
    {
        get => _fecConfig;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 0);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 2);
            _fecConfig = value;
            _silkMode.UseInBandFec = value != 0 ? 1 : 0;
        }
    }

    public bool Dtx
    {
        get => _useDtx;
        set => _useDtx = value;
    }

    public int LsbDepth
    {
        get => _lsbDepth;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 8);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 24);
            _lsbDepth = value;
        }
    }

    public bool PhaseInversionDisabled
    {
        get => _celt.DisableInv;
        set => _celt.DisableInv = value;
    }

    /// <summary>OPUS_RESET_STATE.</summary>
    public void ResetState()
    {
        _celt.Reset();
        _analysis.Reset();
        _silk.Init(_channels, _silkDummy);
        _silkBwSwitch = false;
        _nonfinalFrame = false;
        _streamChannels = _channels;
        _hybridStereoWidthQ14 = 1 << 14;
        _prevHbGain = 1f;
        _first = true;
        _mode = ModeHybrid;
        _bandwidth = BandwidthFullband;
        _variableHpSmth2Q15 = SilkMath.LSHIFT(SilkMath.Lin2Log(VariableHpMinCutoffHz), 8);
        Array.Clear(_hpMem);
        _prevMode = 0;
        _prevChannels = 0;
        _prevFramesize = 0;
        _autoBandwidth = 0;
        _widthXx = _widthXy = _widthYy = _smoothedWidth = _maxFollower = 0;
        _detectedBandwidth = 0;
        _nbNoActivityMsQ1 = 0;
        _peakSignalEnergy = 0;
        _rangeFinal = 0;
        Array.Clear(_delayBuffer);
    }

    /// <summary>opus_encode: 16-bit interleaved PCM. Returns the packet length or a negative <see cref="OpusError"/>.</summary>
    public int Encode(ReadOnlySpan<short> pcm, int frameSize, Span<byte> output)
    {
        frameSize = FrameSizeSelect(frameSize);
        if (frameSize <= 0 || pcm.Length < frameSize * _channels)
        {
            return OpusError.BadArg;
        }

        for (var i = 0; i < frameSize * _channels; i++)
        {
            _pcmIn[i] = pcm[i] * (1 / 32768f);
        }

        fixed (float* p = _pcmIn)
        fixed (short* p16 = pcm)
        {
            return EncodeNative(p, frameSize, output, 16, p16, null);
        }
    }

    /// <summary>opus_encode_float: interleaved ±1.0 PCM.</summary>
    public int EncodeFloat(ReadOnlySpan<float> pcm, int frameSize, Span<byte> output)
    {
        frameSize = FrameSizeSelect(frameSize);
        if (frameSize <= 0 || pcm.Length < frameSize * _channels)
        {
            return OpusError.BadArg;
        }

        pcm[..(frameSize * _channels)].CopyTo(_pcmIn);
        fixed (float* p = _pcmIn)
        {
            return EncodeNative(p, frameSize, output, 24, null, p);
        }
    }

    private int FrameSizeSelect(int frameSize)
    {
        if (frameSize < _fs / 400)
        {
            return -1;
        }

        var n = frameSize;
        if (400 * n != _fs && 200 * n != _fs && 100 * n != _fs && 50 * n != _fs && 25 * n != _fs && 50 * n != 3 * _fs
            && 50 * n != 4 * _fs && 50 * n != 5 * _fs && 50 * n != 6 * _fs)
        {
            return -1;
        }

        return n;
    }

    private static int BitsToBitrate(int bits, int fs, int frameSize) => bits * (6 * fs / frameSize) / 6;

    private static int BitrateToBits(int bitrate, int fs, int frameSize) => bitrate * 6 / (6 * fs / frameSize);

    private int UserBitrateToBitrate(int frameSize, int maxDataBytes)
    {
        if (frameSize == 0)
        {
            frameSize = _fs / 400;
        }

        var maxBitrate = BitsToBitrate(maxDataBytes * 8, _fs, frameSize);
        int userBitrate;
        if (_userBitrateBps == Auto)
        {
            userBitrate = (60 * _fs / frameSize) + (_fs * _channels);
        }
        else if (_userBitrateBps == BitrateMax)
        {
            userBitrate = 1500000;
        }
        else
        {
            userBitrate = _userBitrateBps;
        }

        return Math.Min(userBitrate, maxBitrate);
    }

    private static float MaxAbs(float* x, int len)
    {
        float maxval = 0, minval = 0;
        for (var i = 0; i < len; i++)
        {
            maxval = maxval > x[i] ? maxval : x[i];
            minval = minval < x[i] ? minval : x[i];
        }

        return maxval > -minval ? maxval : -minval;
    }

    private static float InnerProd(float* x, float* y, int n)
    {
        float xy = 0;
        for (var i = 0; i < n; i++)
        {
            xy += x[i] * y[i];
        }

        return xy;
    }

    private float ComputeStereoWidth(float* pcm, int frameSize)
    {
        var frameRate = _fs / frameSize;
        var shortAlpha = 25f / Math.Max(50, frameRate);
        float xx = 0, xy = 0, yy = 0;
        for (var i = 0; i < frameSize - 3; i += 4)
        {
            float pxx = 0, pxy = 0, pyy = 0;
            for (var k = 0; k < 4; k++)
            {
                var x = pcm[(2 * i) + (2 * k)];
                var y = pcm[(2 * i) + (2 * k) + 1];
                pxx += x * x;
                pxy += x * y;
                pyy += y * y;
            }

            xx += pxx;
            xy += pxy;
            yy += pyy;
        }

        if (!(xx < 1e9f) || float.IsNaN(xx) || !(yy < 1e9f) || float.IsNaN(yy))
        {
            xy = xx = yy = 0;
        }

        _widthXx += shortAlpha * (xx - _widthXx);
        _widthXy = ((1f - shortAlpha) * _widthXy) + (shortAlpha * xy);
        _widthYy += shortAlpha * (yy - _widthYy);
        _widthXx = 0 > _widthXx ? 0 : _widthXx;
        _widthXy = 0 > _widthXy ? 0 : _widthXy;
        _widthYy = 0 > _widthYy ? 0 : _widthYy;
        if ((_widthXx > _widthYy ? _widthXx : _widthYy) > 8e-4f)
        {
            var sqrtXx = (float)Math.Sqrt(_widthXx);
            var sqrtYy = (float)Math.Sqrt(_widthYy);
            var qrrtXx = (float)Math.Sqrt(sqrtXx);
            var qrrtYy = (float)Math.Sqrt(sqrtYy);
            var prod = sqrtXx * sqrtYy;
            _widthXy = _widthXy < prod ? _widthXy : prod;
            var corr = _widthXy / (1e-15f + (sqrtXx * sqrtYy));
            var ldiff = 1f * MathF.Abs(qrrtXx - qrrtYy) / (1e-15f + qrrtXx + qrrtYy);
            var s = (float)Math.Sqrt(1f - (corr * corr));
            var width = (1f < s ? 1f : s) * ldiff;
            _smoothedWidth += (width - _smoothedWidth) / frameRate;
            var decayed = _maxFollower - (.02f / frameRate);
            _maxFollower = decayed > _smoothedWidth ? decayed : _smoothedWidth;
        }

        var w = 20 * _maxFollower;
        return 1f < w ? 1f : w;
    }

    private static int ComputeEquivRate(int bitrate, int channels, int frameRate, bool vbr, int mode, int complexity, int loss)
    {
        var equiv = bitrate;
        if (frameRate > 50)
        {
            equiv -= ((40 * channels) + 20) * (frameRate - 50);
        }

        if (!vbr)
        {
            equiv -= equiv / 12;
        }

        equiv = equiv * (90 + complexity) / 100;
        if (mode is ModeSilkOnly or ModeHybrid)
        {
            if (complexity < 2)
            {
                equiv = equiv * 4 / 5;
            }

            equiv -= equiv * loss / ((6 * loss) + 10);
        }
        else if (mode == ModeCeltOnly)
        {
            if (complexity < 5)
            {
                equiv = equiv * 9 / 10;
            }
        }
        else
        {
            equiv -= equiv * loss / ((12 * loss) + 20);
        }

        return equiv;
    }

    private static byte GenToc(int mode, int framerate, int bandwidth, int channels)
    {
        var period = 0;
        while (framerate < 400)
        {
            framerate <<= 1;
            period++;
        }

        int toc;
        if (mode == ModeSilkOnly)
        {
            toc = (bandwidth - BandwidthNarrowband) << 5;
            toc |= (period - 2) << 3;
        }
        else if (mode == ModeCeltOnly)
        {
            var tmp = bandwidth - BandwidthMediumband;
            if (tmp < 0)
            {
                tmp = 0;
            }

            toc = 0x80;
            toc |= tmp << 5;
            toc |= period << 3;
        }
        else
        {
            toc = 0x60;
            toc |= (bandwidth - BandwidthSuperwideband) << 4;
            toc |= (period - 2) << 3;
        }

        toc |= (channels == 2 ? 1 : 0) << 2;
        return (byte)toc;
    }

    private static void BiquadRes(float* input, int* bQ28, int* aQ28, float* s, float* output, int len, int stride)
    {
        var a0 = aQ28[0] * (1f / (1 << 28));
        var a1 = aQ28[1] * (1f / (1 << 28));
        var b0 = bQ28[0] * (1f / (1 << 28));
        var b1 = bQ28[1] * (1f / (1 << 28));
        var b2 = bQ28[2] * (1f / (1 << 28));
        for (var k = 0; k < len; k++)
        {
            var inval = input[k * stride];
            var vout = s[0] + (b0 * inval);
            s[0] = s[1] - (vout * a0) + (b1 * inval);
            s[1] = -(vout * a1) + (b2 * inval) + VerySmall;
            output[k * stride] = vout;
        }
    }

    private static void HpCutoff(float* input, int cutoffHz, float* output, float* hpMem, int len, int channels, int fs)
    {
        var bQ28 = stackalloc int[3];
        var aQ28 = stackalloc int[2];
        const int fcConst = (int)((1.5 * 3.14159 / 1000 * (1L << 19)) + 0.5);
        var fcQ19 = SilkMath.SMULBB(fcConst, cutoffHz) / (fs / 1000);
        const int c092 = (int)((0.92 * (1L << 9)) + 0.5);
        var rQ28 = (1 << 28) - (c092 * fcQ19);
        bQ28[0] = rQ28;
        bQ28[1] = -rQ28 << 1;
        bQ28[2] = rQ28;
        var rQ22 = rQ28 >> 6;
        aQ28[0] = SilkMath.SMULWW(rQ22, SilkMath.SMULWW(fcQ19, fcQ19) - (2 << 22));
        aQ28[1] = SilkMath.SMULWW(rQ22, rQ22);
        BiquadRes(input, bQ28, aQ28, hpMem, output, len, channels);
        if (channels == 2)
        {
            BiquadRes(input + 1, bQ28, aQ28, hpMem + 2, output + 1, len, channels);
        }
    }

    private static void DcReject(float* input, int cutoffHz, float* output, float* hpMem, int len, int channels, int fs)
    {
        var coef = 6.3f * cutoffHz / fs;
        var coef2 = 1 - coef;
        if (channels == 2)
        {
            var m0 = hpMem[0];
            var m2 = hpMem[2];
            for (var i = 0; i < len; i++)
            {
                var x0 = input[2 * i];
                var x1 = input[(2 * i) + 1];
                var out0 = x0 - m0;
                var out1 = x1 - m2;
                m0 = (coef * x0) + VerySmall + (coef2 * m0);
                m2 = (coef * x1) + VerySmall + (coef2 * m2);
                output[2 * i] = out0;
                output[(2 * i) + 1] = out1;
            }

            hpMem[0] = m0;
            hpMem[2] = m2;
        }
        else
        {
            var m0 = hpMem[0];
            for (var i = 0; i < len; i++)
            {
                var x = input[i];
                var y = x - m0;
                m0 = (coef * x) + VerySmall + (coef2 * m0);
                output[i] = y;
            }

            hpMem[0] = m0;
        }
    }

    private static void StereoFade(float* buf, float g1, float g2, int overlap48, int frameSize, int channels, float[] window, int fs)
    {
        var inc = Math.Max(1, 48000 / fs);
        var overlap = overlap48 / inc;
        g1 = 1f - g1;
        g2 = 1f - g2;
        int i;
        for (i = 0; i < overlap; i++)
        {
            var w = window[i * inc];
            w = w * w;
            var g = (w * g2) + ((1f - w) * g1);
            var diff = .5f * (buf[i * channels] - buf[(i * channels) + 1]);
            diff = g * diff;
            buf[i * channels] -= diff;
            buf[(i * channels) + 1] += diff;
        }

        for (; i < frameSize; i++)
        {
            var diff = .5f * (buf[i * channels] - buf[(i * channels) + 1]);
            diff = g2 * diff;
            buf[i * channels] -= diff;
            buf[(i * channels) + 1] += diff;
        }
    }

    private static bool DecideDtxMode(bool activity, ref int nbNoActivityMsQ1, int frameSizeMsQ1)
    {
        if (!activity)
        {
            nbNoActivityMsQ1 += frameSizeMsQ1;
            if (nbNoActivityMsQ1 > NbSpeechFramesBeforeDtx * 20 * 2)
            {
                if (nbNoActivityMsQ1 <= (NbSpeechFramesBeforeDtx + MaxConsecutiveDtx) * 20 * 2)
                {
                    return true;
                }

                nbNoActivityMsQ1 = NbSpeechFramesBeforeDtx * 20 * 2;
            }
        }
        else
        {
            nbNoActivityMsQ1 = 0;
        }

        return false;
    }

    /// <summary>opus_packet_pad for a single-frame code-0 packet: grows it to <paramref name="newLen"/> with code-3 padding.</summary>
    internal static bool PadPacket(Span<byte> data, int len, int newLen)
    {
        if (len == newLen)
        {
            return true;
        }

        if (len > newLen || len < 1 || (data[0] & 3) != 0)
        {
            return false;
        }

        var frameLen = len - 1;
        var totSize = frameLen + 2;
        if (totSize > newLen)
        {
            return false;
        }

        var padAmount = newLen - totSize;
        var nb255s = padAmount == 0 ? 0 : (padAmount - 1) / 255;
        var header = 2 + (padAmount != 0 ? nb255s + 1 : 0);
        data.Slice(1, frameLen).CopyTo(data.Slice(header, frameLen));
        data[0] = (byte)((data[0] & 0xFC) | 3);
        data[1] = 1;
        if (padAmount != 0)
        {
            data[1] |= 0x40;
            for (var i = 0; i < nb255s; i++)
            {
                data[2 + i] = 255;
            }

            data[2 + nb255s] = (byte)(padAmount - (255 * nb255s) - 1);
        }

        data[(header + frameLen)..newLen].Clear();
        return true;
    }

    private int EncodeNative(float* pcm, int frameSize, Span<byte> output, int lsbDepth, short* analysisPcm16, float* analysisPcmFloat)
    {
        var maxDataBytes = Math.Min(PacketSizeCap * 6, output.Length);
        _rangeFinal = 0;
        if (frameSize <= 0 || maxDataBytes <= 0)
        {
            return OpusError.BadArg;
        }

        if (maxDataBytes == 1 && _fs == frameSize * 10)
        {
            return OpusError.BufferTooSmall;
        }

        lsbDepth = Math.Min(lsbDepth, _lsbDepth);
        var isSilence = MaxAbs(pcm, frameSize * _channels) <= (float)1 / (1 << lsbDepth);
        _analysisInfo.Valid = false;
        _analysisRan = false;
        if (_complexity >= 7 && _fs >= 16000 && _fs <= 48000)
        {
            _analysisRan = true;
            _analysisReadPosBak = _analysis.ReadPos;
            _analysisReadSubframeBak = _analysis.ReadSubframe;
            _analysis.Run(_celt.Mode, analysisPcm16, analysisPcmFloat, frameSize, frameSize, 0, -2, _channels, lsbDepth, _analysisInfo);
        }
        else if (_analysis.Initialized)
        {
            _analysis.Reset();
        }

        if (!isSilence)
        {
            _voiceRatio = -1;
        }

        _detectedBandwidth = 0;
        if (_analysisInfo.Valid)
        {
            if (_signalType == Auto)
            {
                var prob = _prevMode == 0 ? _analysisInfo.MusicProb : _prevMode == ModeCeltOnly ? _analysisInfo.MusicProbMax : _analysisInfo.MusicProbMin;
                _voiceRatio = (int)Math.Floor(.5 + (100 * (1 - prob)));
            }

            var analysisBandwidth = _analysisInfo.Bandwidth;
            _detectedBandwidth = analysisBandwidth <= 12 ? BandwidthNarrowband
                : analysisBandwidth <= 14 ? BandwidthMediumband
                : analysisBandwidth <= 16 ? BandwidthWideband
                : analysisBandwidth <= 18 ? BandwidthSuperwideband
                : BandwidthFullband;
        }

        if (!_analysisInfo.Valid || _analysisInfo.ActivityProbability > DtxActivityThreshold)
        {
            if (!isSilence)
            {
                var a = 0.999f * _peakSignalEnergy;
                var e = InnerProd(pcm, pcm, frameSize * _channels) / (frameSize * _channels);
                _peakSignalEnergy = a > e ? a : e;
            }
        }

        var stereoWidth = _channels == 2 && _forceChannels != 1 ? ComputeStereoWidth(pcm, frameSize) : 0f;
        _bitrateBps = UserBitrateToBitrate(frameSize, maxDataBytes);
        var frameRate = _fs / frameSize;
        var cbrBytes = -1;
        if (!_useVbr)
        {
            cbrBytes = Math.Min((BitrateToBits(_bitrateBps, _fs, frameSize) + 4) / 8, maxDataBytes);
            _bitrateBps = BitsToBitrate(cbrBytes * 8, _fs, frameSize);
            maxDataBytes = Math.Max(1, cbrBytes);
        }

        if (maxDataBytes < 3 || _bitrateBps < 3 * frameRate * 8 || (frameRate < 50 && (maxDataBytes * frameRate < 300 || _bitrateBps < 2400)))
        {
            return EncodePlcFrame(output, frameRate, maxDataBytes);
        }

        var maxRate = BitsToBitrate(maxDataBytes * 8, _fs, frameSize);
        var equivRate = ComputeEquivRate(_bitrateBps, _channels, _fs / frameSize, _useVbr, 0, _complexity, _packetLossPercentage);
        int voiceEst;
        if (_signalType == SignalVoice)
        {
            voiceEst = 127;
        }
        else if (_signalType == SignalMusic)
        {
            voiceEst = 0;
        }
        else if (_voiceRatio >= 0)
        {
            voiceEst = _voiceRatio * 327 >> 8;
            if (_application == OpusApplication.Audio)
            {
                voiceEst = Math.Min(voiceEst, 115);
            }
        }
        else if (_application == OpusApplication.Voip)
        {
            voiceEst = 115;
        }
        else
        {
            voiceEst = 48;
        }

        if (_forceChannels != Auto && _channels == 2)
        {
            _streamChannels = _forceChannels;
        }
        else if (_channels == 2)
        {
            var stereoThreshold = StereoMusicThreshold + ((voiceEst * voiceEst * (StereoVoiceThreshold - StereoMusicThreshold)) >> 14);
            stereoThreshold += _streamChannels == 2 ? -1000 : 1000;
            _streamChannels = equivRate > stereoThreshold ? 2 : 1;
        }
        else
        {
            _streamChannels = _channels;
        }

        equivRate = ComputeEquivRate(_bitrateBps, _streamChannels, _fs / frameSize, _useVbr, 0, _complexity, _packetLossPercentage);
        var silkUseDtx = _useDtx && !(_analysisInfo.Valid || isSilence);
        _silkMode.UseDtx = silkUseDtx ? 1 : 0;
        if (_application == OpusApplication.RestrictedLowDelay)
        {
            _mode = ModeCeltOnly;
        }
        else if (_userForcedMode == Auto)
        {
            var modeVoice = (int)(((1f - stereoWidth) * ModeThresholds[0, 0]) + (stereoWidth * ModeThresholds[1, 0]));
            var modeMusic = (int)(((1f - stereoWidth) * ModeThresholds[1, 1]) + (stereoWidth * ModeThresholds[1, 1]));
            var threshold = modeMusic + ((voiceEst * voiceEst * (modeVoice - modeMusic)) >> 14);
            if (_application == OpusApplication.Voip)
            {
                threshold += 8000;
            }

            if (_prevMode == ModeCeltOnly)
            {
                threshold -= 4000;
            }
            else if (_prevMode > 0)
            {
                threshold += 4000;
            }

            _mode = equivRate >= threshold ? ModeCeltOnly : ModeSilkOnly;
            if (_fecConfig != 0 && _packetLossPercentage > (128 - voiceEst) >> 4 && (_fecConfig != 2 || voiceEst > 25))
            {
                _mode = ModeSilkOnly;
            }

            if (silkUseDtx && voiceEst > 100)
            {
                _mode = ModeSilkOnly;
            }

            if (maxDataBytes < BitrateToBits(frameRate > 50 ? 9000 : 6000, _fs, frameSize) / 8)
            {
                _mode = ModeCeltOnly;
            }
        }
        else
        {
            _mode = _userForcedMode;
        }

        if (_mode != ModeCeltOnly && frameSize < _fs / 100)
        {
            _mode = ModeCeltOnly;
        }

        var redundancy = false;
        var celtToSilk = false;
        var toCelt = false;
        var prefill = 0;
        if (_prevMode > 0 && ((_mode != ModeCeltOnly && _prevMode == ModeCeltOnly) || (_mode == ModeCeltOnly && _prevMode != ModeCeltOnly)))
        {
            redundancy = true;
            celtToSilk = _mode != ModeCeltOnly;
            if (!celtToSilk)
            {
                if (frameSize >= _fs / 100)
                {
                    _mode = _prevMode;
                    toCelt = true;
                }
                else
                {
                    redundancy = false;
                }
            }
        }

        if (_streamChannels == 1 && _prevChannels == 2 && _silkMode.ToMono == 0 && _mode != ModeCeltOnly && _prevMode != ModeCeltOnly)
        {
            // Delay the stereo->mono transition by two frames so SILK can downmix smoothly.
            _silkMode.ToMono = 1;
            _streamChannels = 2;
        }
        else
        {
            _silkMode.ToMono = 0;
        }

        equivRate = ComputeEquivRate(_bitrateBps, _streamChannels, _fs / frameSize, _useVbr, _mode, _complexity, _packetLossPercentage);
        if (_mode != ModeCeltOnly && _prevMode == ModeCeltOnly)
        {
            _silk.Init(_channels, _silkDummy);
            prefill = 1;
        }

        if (_mode == ModeCeltOnly || _first || _silkMode.AllowBandwidthSwitch != 0)
        {
            var voiceThresholds = _channels == 2 && _forceChannels != 1 ? StereoVoiceBandwidthThresholds : MonoVoiceBandwidthThresholds;
            var musicThresholds = _channels == 2 && _forceChannels != 1 ? StereoMusicBandwidthThresholds : MonoMusicBandwidthThresholds;
            Span<int> bandwidthThresholds = stackalloc int[8];
            for (var i = 0; i < 8; i++)
            {
                bandwidthThresholds[i] = musicThresholds[i] + ((voiceEst * voiceEst * (voiceThresholds[i] - musicThresholds[i])) >> 14);
            }

            var bandwidth = BandwidthFullband;
            do
            {
                var threshold = bandwidthThresholds[2 * (bandwidth - BandwidthMediumband)];
                var hysteresis = bandwidthThresholds[(2 * (bandwidth - BandwidthMediumband)) + 1];
                if (!_first)
                {
                    threshold += _autoBandwidth >= bandwidth ? -hysteresis : hysteresis;
                }

                if (equivRate >= threshold)
                {
                    break;
                }
            }
            while (--bandwidth > BandwidthNarrowband);
            if (bandwidth == BandwidthMediumband)
            {
                bandwidth = BandwidthWideband;
            }

            _bandwidth = _autoBandwidth = bandwidth;
            if (!_first && _mode != ModeCeltOnly && _silkMode.InWbModeWithoutVariableLp == 0 && _bandwidth > BandwidthWideband)
            {
                _bandwidth = BandwidthWideband;
            }
        }

        if (_bandwidth > _maxBandwidth)
        {
            _bandwidth = _maxBandwidth;
        }

        if (_userBandwidth != Auto)
        {
            _bandwidth = _userBandwidth;
        }

        if (_mode != ModeCeltOnly && maxRate < 15000)
        {
            _bandwidth = Math.Min(_bandwidth, BandwidthWideband);
        }

        if (_fs <= 24000 && _bandwidth > BandwidthSuperwideband)
        {
            _bandwidth = BandwidthSuperwideband;
        }

        if (_fs <= 16000 && _bandwidth > BandwidthWideband)
        {
            _bandwidth = BandwidthWideband;
        }

        if (_fs <= 12000 && _bandwidth > BandwidthMediumband)
        {
            _bandwidth = BandwidthMediumband;
        }

        if (_fs <= 8000 && _bandwidth > BandwidthNarrowband)
        {
            _bandwidth = BandwidthNarrowband;
        }

        if (_detectedBandwidth != 0 && _userBandwidth == Auto)
        {
            int minDetected;
            if (equivRate <= 18000 * _streamChannels && _mode == ModeCeltOnly)
            {
                minDetected = BandwidthNarrowband;
            }
            else if (equivRate <= 24000 * _streamChannels && _mode == ModeCeltOnly)
            {
                minDetected = BandwidthMediumband;
            }
            else if (equivRate <= 30000 * _streamChannels)
            {
                minDetected = BandwidthWideband;
            }
            else if (equivRate <= 44000 * _streamChannels)
            {
                minDetected = BandwidthSuperwideband;
            }
            else
            {
                minDetected = BandwidthFullband;
            }

            _detectedBandwidth = Math.Max(_detectedBandwidth, minDetected);
            _bandwidth = Math.Min(_bandwidth, _detectedBandwidth);
        }

        _silkMode.LbrrCoded = DecideFec(_silkMode.UseInBandFec != 0, _packetLossPercentage, _silkMode.LbrrCoded, _mode, ref _bandwidth, equivRate);
        _celt.LsbDepth = lsbDepth;
        if (_mode == ModeCeltOnly && _bandwidth == BandwidthMediumband)
        {
            _bandwidth = BandwidthWideband;
        }

        if (_mode == ModeSilkOnly && _bandwidth > BandwidthWideband)
        {
            _mode = ModeHybrid;
        }

        if (_mode == ModeHybrid && _bandwidth <= BandwidthWideband)
        {
            _mode = ModeSilkOnly;
        }

        if ((frameSize > _fs / 50 && _mode != ModeSilkOnly) || frameSize > 3 * _fs / 50)
        {
            return EncodeMultiFrame(pcm, frameSize, output, cbrBytes, redundancy, celtToSilk, prefill, equivRate, toCelt, lsbDepth);
        }

        return EncodeFrame(pcm, frameSize, output, Math.Min(maxDataBytes, output.Length), isSilence, redundancy, celtToSilk, prefill, equivRate, toCelt);
    }

    private static int DecideFec(bool useInBandFec, int packetLossPerc, int lastFec, int mode, ref int bandwidth, int rate)
    {
        if (!useInBandFec || packetLossPerc == 0 || mode == ModeCeltOnly)
        {
            return 0;
        }

        var origBandwidth = bandwidth;
        for (;;)
        {
            var thres = FecThresholds[2 * (bandwidth - BandwidthNarrowband)];
            var hysteresis = FecThresholds[(2 * (bandwidth - BandwidthNarrowband)) + 1];
            if (lastFec == 1)
            {
                thres -= hysteresis;
            }

            if (lastFec == 0)
            {
                thres += hysteresis;
            }

            thres = SilkMath.SMULWB(thres * (125 - Math.Min(packetLossPerc, 25)), (int)((0.01 * (1 << 16)) + 0.5));
            if (rate > thres)
            {
                return 1;
            }

            if (packetLossPerc <= 5)
            {
                return 0;
            }

            if (bandwidth > BandwidthNarrowband)
            {
                bandwidth--;
            }
            else
            {
                break;
            }
        }

        bandwidth = origBandwidth;
        return 0;
    }

    private static readonly int[] HybridRateTable =
    [
        0, 0, 0, 0, 0,
        12000, 10000, 10000, 11000, 11000,
        16000, 13500, 13500, 15000, 15000,
        20000, 16000, 16000, 18000, 18000,
        24000, 18000, 18000, 21000, 21000,
        32000, 22000, 22000, 28000, 28000,
        64000, 38000, 38000, 50000, 50000,
    ];

    private static int ComputeSilkRateForHybrid(int rate, int bandwidth, bool frame20Ms, bool vbr, bool fec, int channels)
    {
        const int n = 7;
        rate /= channels;
        var entry = 1 + (frame20Ms ? 1 : 0) + (2 * (fec ? 1 : 0));
        int i;
        for (i = 1; i < n; i++)
        {
            if (HybridRateTable[i * 5] > rate)
            {
                break;
            }
        }

        int silkRate;
        if (i == n)
        {
            silkRate = HybridRateTable[((i - 1) * 5) + entry];
            silkRate += (rate - HybridRateTable[(i - 1) * 5]) / 2;
        }
        else
        {
            var lo = HybridRateTable[((i - 1) * 5) + entry];
            var hi = HybridRateTable[(i * 5) + entry];
            var x0 = HybridRateTable[(i - 1) * 5];
            var x1 = HybridRateTable[i * 5];
            silkRate = ((lo * (x1 - rate)) + (hi * (rate - x0))) / (x1 - x0);
        }

        if (!vbr)
        {
            silkRate += 100;
        }

        if (bandwidth == BandwidthSuperwideband)
        {
            silkRate += 300;
        }

        silkRate *= channels;
        if (channels == 2 && rate >= 12000)
        {
            silkRate -= 1000;
        }

        return silkRate;
    }

    private static int ComputeRedundancyBytes(int maxDataBytes, int bitrateBps, int frameRate, int channels)
    {
        var baseBits = (40 * channels) + 20;
        var redundancyRate = bitrateBps + (baseBits * (200 - frameRate));
        redundancyRate = 3 * redundancyRate / 2;
        var redundancyBytes = redundancyRate / 1600;
        var availableBits = (maxDataBytes * 8) - (2 * baseBits);
        var cap = ((availableBits * 240 / (240 + (48000 / frameRate))) + baseBits) / 8;
        redundancyBytes = Math.Min(redundancyBytes, cap);
        return redundancyBytes > 4 + (8 * channels) ? Math.Min(257, redundancyBytes) : 0;
    }

    private static void GainFade(float* buf, float g1, float g2, int overlap48, int frameSize, int channels, float[] window, int fs)
    {
        var inc = Math.Max(1, 48000 / fs);
        var overlap = overlap48 / inc;
        int i;
        for (i = 0; i < overlap; i++)
        {
            var w = window[i * inc];
            w *= w;
            var g = (w * g2) + ((1f - w) * g1);
            for (var c = 0; c < channels; c++)
            {
                buf[(i * channels) + c] = g * buf[(i * channels) + c];
            }
        }

        for (var c = 0; c < channels; c++)
        {
            for (i = overlap; i < frameSize; i++)
            {
                buf[(i * channels) + c] = g2 * buf[(i * channels) + c];
            }
        }
    }

    private int EncodeMultiFrame(float* pcm, int frameSize, Span<byte> output, int cbrBytes, bool redundancy, bool celtToSilk, int prefill, int equivRate,
        bool toCelt, int lsbDepth)
    {
        // Packets longer than 20 ms (CELT/hybrid) or 60 ms (SILK) are a repacketized run of shorter frames.
        int encFrameSize;
        if (_mode == ModeSilkOnly)
        {
            encFrameSize = frameSize == 2 * _fs / 25 ? _fs / 25 : frameSize == 3 * _fs / 25 ? 3 * _fs / 50 : _fs / 50;
        }
        else
        {
            encFrameSize = _fs / 50;
        }

        var nbFrames = frameSize / encFrameSize;
        if (_analysisRan)
        {
            // Rewind the analysis to the first frame so it can be read one frame at a time.
            _analysis.ReadPos = _analysisReadPosBak;
            _analysis.ReadSubframe = _analysisReadSubframeBak;
        }

        var maxHeaderBytes = nbFrames == 2 ? 3 : 2 + ((nbFrames - 1) * 2);
        var repacketizeLen = _useVbr || _userBitrateBps == BitrateMax ? output.Length : Math.Min(cbrBytes, output.Length);
        var maxLenSum = nbFrames + repacketizeLen - maxHeaderBytes;
        if (_repacketBuf.Length < maxLenSum)
        {
            _repacketBuf = new byte[maxLenSum];
        }

        var tmp = _repacketBuf;
        Span<int> lens = stackalloc int[6];
        var totSize = 0;
        var dtxCount = 0;
        var bakToMono = _silkMode.ToMono;
        if (bakToMono != 0)
        {
            _forceChannels = 1;
        }
        else
        {
            _prevChannels = _streamChannels;
        }

        for (var i = 0; i < nbFrames; i++)
        {
            _silkMode.ToMono = 0;
            _nonfinalFrame = i < nbFrames - 1;
            var frameToCelt = toCelt && i == nbFrames - 1;
            var frameRedundancy = redundancy && (frameToCelt || (!toCelt && i == 0));
            var currMax = Math.Min(BitrateToBits(_bitrateBps, _fs, encFrameSize) / 8, maxLenSum / nbFrames);
            currMax = Math.Min(maxLenSum - totSize, currMax);
            if (_analysisRan)
            {
                _analysis.GetInfo(_analysisInfo, encFrameSize);
            }

            var framePcm = pcm + (i * _channels * encFrameSize);
            var silence = MaxAbs(framePcm, encFrameSize * _channels) <= (float)1 / (1 << lsbDepth);
            var len = EncodeFrame(framePcm, encFrameSize, tmp.AsSpan(totSize), currMax, silence, frameRedundancy, celtToSilk, prefill, equivRate, frameToCelt);
            if (len < 0)
            {
                return OpusError.InternalError;
            }

            if (len == 1)
            {
                dtxCount++;
            }

            lens[i] = len;
            totSize += len;
        }

        var ret = Repacketize(tmp, lens[..nbFrames], output[..repacketizeLen], !_useVbr && dtxCount != nbFrames);
        _silkMode.ToMono = bakToMono;
        return ret;
    }

    /// <summary>opus_repacketizer_cat + out_range_impl for a run of single-frame packets sharing a TOC configuration.</summary>
    private static int Repacketize(byte[] packets, ReadOnlySpan<int> lens, Span<byte> output, bool pad)
    {
        var count = lens.Length;
        Span<int> frameLen = stackalloc int[count];
        Span<int> frameOff = stackalloc int[count];
        var off = 0;
        for (var i = 0; i < count; i++)
        {
            if (lens[i] < 1 || (packets[off] & 3) != 0)
            {
                return OpusError.InternalError;
            }

            frameOff[i] = off + 1;
            frameLen[i] = lens[i] - 1;
            off += lens[i];
        }

        var toc = (byte)(packets[0] & 0xFC);
        var vbr = false;
        for (var i = 1; i < count; i++)
        {
            if (frameLen[i] != frameLen[0])
            {
                vbr = true;
            }
        }

        var maxlen = output.Length;
        int totSize;
        var p = 0;
        if (count == 2 && !pad)
        {
            if (!vbr)
            {
                totSize = (2 * frameLen[0]) + 1;
                if (totSize > maxlen)
                {
                    return OpusError.BufferTooSmall;
                }

                output[p++] = (byte)(toc | 1);
            }
            else
            {
                totSize = frameLen[0] + frameLen[1] + 2 + (frameLen[0] >= 252 ? 1 : 0);
                if (totSize > maxlen)
                {
                    return OpusError.BufferTooSmall;
                }

                output[p++] = (byte)(toc | 2);
                p += EncodeSize(frameLen[0], output[p..]);
            }
        }
        else
        {
            if (vbr)
            {
                totSize = 2;
                for (var i = 0; i < count - 1; i++)
                {
                    totSize += 1 + (frameLen[i] >= 252 ? 1 : 0) + frameLen[i];
                }

                totSize += frameLen[count - 1];
            }
            else
            {
                totSize = (count * frameLen[0]) + 2;
            }

            if (totSize > maxlen)
            {
                return OpusError.BufferTooSmall;
            }

            output[p++] = (byte)(toc | 3);
            output[p++] = (byte)(count | (vbr ? 0x80 : 0));
            var padAmount = pad ? maxlen - totSize : 0;
            if (padAmount != 0)
            {
                output[1] |= 0x40;
                var nb255s = (padAmount - 1) / 255;
                for (var i = 0; i < nb255s; i++)
                {
                    output[p++] = 255;
                }

                output[p++] = (byte)(padAmount - (255 * nb255s) - 1);
                totSize += padAmount;
            }

            if (vbr)
            {
                for (var i = 0; i < count - 1; i++)
                {
                    p += EncodeSize(frameLen[i], output[p..]);
                }
            }
        }

        for (var i = 0; i < count; i++)
        {
            packets.AsSpan(frameOff[i], frameLen[i]).CopyTo(output[p..]);
            p += frameLen[i];
        }

        if (pad)
        {
            output[p..maxlen].Clear();
        }

        return totSize;
    }

    private static int EncodeSize(int size, Span<byte> data)
    {
        if (size < 252)
        {
            data[0] = (byte)size;
            return 1;
        }

        data[0] = (byte)(252 + (size & 0x3));
        data[1] = (byte)((size - data[0]) >> 2);
        return 2;
    }

    private int EncodePlcFrame(Span<byte> output, int frameRate, int maxDataBytes)
    {
        var tocmode = _mode;
        var bw = _bandwidth == 0 ? BandwidthNarrowband : _bandwidth;
        var packetCode = 0;
        var numMultiframes = 0;
        if (tocmode == 0)
        {
            tocmode = ModeSilkOnly;
        }

        if (frameRate > 100)
        {
            tocmode = ModeCeltOnly;
        }

        if (frameRate == 25 && tocmode != ModeSilkOnly)
        {
            frameRate = 50;
            packetCode = 1;
        }

        if (frameRate <= 16)
        {
            if (output.Length == 1 || (tocmode == ModeSilkOnly && frameRate != 10))
            {
                tocmode = ModeSilkOnly;
                packetCode = frameRate <= 12 ? 1 : 0;
                frameRate = frameRate == 12 ? 25 : 16;
            }
            else
            {
                numMultiframes = 50 / frameRate;
                frameRate = 50;
                packetCode = 3;
            }
        }

        if (tocmode == ModeSilkOnly && bw > BandwidthWideband)
        {
            bw = BandwidthWideband;
        }
        else if (tocmode == ModeCeltOnly && bw == BandwidthMediumband)
        {
            bw = BandwidthNarrowband;
        }
        else if (tocmode == ModeHybrid && bw <= BandwidthSuperwideband)
        {
            bw = BandwidthSuperwideband;
        }

        output[0] = (byte)(GenToc(tocmode, frameRate, bw, _streamChannels) | packetCode);
        var ret = packetCode <= 1 ? 1 : 2;
        maxDataBytes = Math.Max(maxDataBytes, ret);
        if (packetCode == 3)
        {
            output[1] = (byte)numMultiframes;
        }

        if (!_useVbr)
        {
            if (packetCode != 0)
            {
                // Padding a multi-frame PLC packet is not needed by any caller here.
                return OpusError.Unimplemented;
            }

            return PadPacket(output, ret, maxDataBytes) ? maxDataBytes : OpusError.InternalError;
        }

        return ret;
    }

    private int EncodeFrame(float* pcm, int frameSize, Span<byte> output, int origMaxDataBytes, bool isSilence, bool redundancy, bool celtToSilk, int prefill,
        int equivRate, bool toCelt)
    {
        var maxDataBytes = Math.Min(origMaxDataBytes, 1276);
        _rangeFinal = 0;
        var mode = _celt.Mode;
        var currBandwidth = _bandwidth;
        var delayCompensation = _application == OpusApplication.RestrictedLowDelay ? 0 : _delayCompensation;
        var totalBuffer = delayCompensation;
        var frameRate = _fs / frameSize;
        var redundancyBytes = 0;
        uint redundantRng = 0;
        int activity = -1; // VAD_NO_DECISION
        if (isSilence)
        {
            activity = 0;
        }
        else if (_analysisInfo.Valid)
        {
            activity = _analysisInfo.ActivityProbability >= DtxActivityThreshold ? 1 : 0;
            if (activity == 0)
            {
                var noiseEnergy = InnerProd(pcm, pcm, frameSize * _channels) / (frameSize * _channels);
                activity = _peakSignalEnergy < PseudoSnrThreshold * noiseEnergy ? 1 : 0;
            }
        }
        else if (_mode == ModeCeltOnly)
        {
            var noiseEnergy = InnerProd(pcm, pcm, frameSize * _channels) / (frameSize * _channels);
            activity = _peakSignalEnergy < PseudoSnrThreshold * (.5f * noiseEnergy) ? 1 : 0;
        }

        if (_silkBwSwitch)
        {
            redundancy = true;
            celtToSilk = true;
            _silkBwSwitch = false;
            prefill = 2;
        }

        if (_mode == ModeCeltOnly)
        {
            redundancy = false;
        }

        if (redundancy)
        {
            redundancyBytes = ComputeRedundancyBytes(maxDataBytes, _bitrateBps, frameRate, _streamChannels);
            if (redundancyBytes == 0)
            {
                redundancy = false;
            }
        }

        var bitsTarget = Math.Min(8 * (maxDataBytes - redundancyBytes), BitrateToBits(_bitrateBps, _fs, frameSize)) - 8;
        var packet = _packet;
        var data = 1; // data = packet + 1
        _enc.InitEncoder(packet, data, Math.Min(origMaxDataBytes, packet.Length) - 1);
        fixed (float* pcmBuf = _pcmBuf)
        fixed (float* delayBuffer = _delayBuffer)
        fixed (float* hpMem = _hpMem)
        fixed (float* tmpPrefill = _tmpPrefill)
        {
            new Span<float>(delayBuffer + ((_encoderBuffer - totalBuffer) * _channels), totalBuffer * _channels).CopyTo(new Span<float>(pcmBuf, totalBuffer * _channels));
            var hpFreqSmth1 = _mode == ModeCeltOnly ? SilkMath.LSHIFT(SilkMath.Lin2Log(VariableHpMinCutoffHz), 8) : _silk.StateFxx[0].VariableHpSmth1Q15;
            const int smthCoef2 = (int)((0.015f * (1L << 16)) + 0.5);
            _variableHpSmth2Q15 = SilkMath.SMLAWB(_variableHpSmth2Q15, hpFreqSmth1 - _variableHpSmth2Q15, smthCoef2);
            var cutoffHz = SilkMath.Log2Lin(_variableHpSmth2Q15 >> 8);
            if (_application == OpusApplication.Voip)
            {
                HpCutoff(pcm, cutoffHz, pcmBuf + (totalBuffer * _channels), hpMem, frameSize, _channels, _fs);
            }
            else
            {
                DcReject(pcm, 3, pcmBuf + (totalBuffer * _channels), hpMem, frameSize, _channels, _fs);
            }

            {
                var sum = InnerProd(pcmBuf + (totalBuffer * _channels), pcmBuf + (totalBuffer * _channels), frameSize * _channels);
                if (!(sum < 1e9f) || float.IsNaN(sum))
                {
                    new Span<float>(pcmBuf + (totalBuffer * _channels), frameSize * _channels).Clear();
                    hpMem[0] = hpMem[1] = hpMem[2] = hpMem[3] = 0;
                }
            }

            // SILK processing.
            var hbGain = 1f;
            if (_mode != ModeCeltOnly)
            {
                var totalBitRate = BitsToBitrate(bitsTarget, _fs, frameSize);
                if (_mode == ModeHybrid)
                {
                    _silkMode.BitRate = ComputeSilkRateForHybrid(totalBitRate, currBandwidth, _fs == 50 * frameSize, _useVbr, _silkMode.LbrrCoded != 0, _streamChannels);
                    var celtRate = totalBitRate - _silkMode.BitRate;
                    // SHR32 is a no-op in the float build, so there is no halving here.
                    hbGain = 1f - MathOps.Exp2(-celtRate * (1f / 1024));
                }
                else
                {
                    _silkMode.BitRate = totalBitRate;
                }

                _silkMode.PayloadSizeMs = 1000 * frameSize / _fs;
                _silkMode.NChannelsApi = _channels;
                _silkMode.NChannelsInternal = _streamChannels;
                _silkMode.DesiredInternalSampleRate = currBandwidth == BandwidthNarrowband ? 8000 : currBandwidth == BandwidthMediumband ? 12000 : 16000;
                _silkMode.MinInternalSampleRate = _mode == ModeHybrid ? 16000 : 8000;
                _silkMode.MaxInternalSampleRate = 16000;
                if (_mode == ModeSilkOnly)
                {
                    var effectiveMaxRate = BitsToBitrate(maxDataBytes * 8, _fs, frameSize);
                    if (frameRate > 50)
                    {
                        effectiveMaxRate = effectiveMaxRate * 2 / 3;
                    }

                    if (effectiveMaxRate < 8000)
                    {
                        _silkMode.MaxInternalSampleRate = 12000;
                        _silkMode.DesiredInternalSampleRate = Math.Min(12000, _silkMode.DesiredInternalSampleRate);
                    }

                    if (effectiveMaxRate < 7000)
                    {
                        _silkMode.MaxInternalSampleRate = 8000;
                        _silkMode.DesiredInternalSampleRate = Math.Min(8000, _silkMode.DesiredInternalSampleRate);
                    }
                }

                _silkMode.UseCbr = _useVbr ? 0 : 1;
                _silkMode.MaxBits = (maxDataBytes - 1) * 8;
                if (redundancy && redundancyBytes >= 2)
                {
                    _silkMode.MaxBits -= (redundancyBytes * 8) + 1;
                    if (_mode == ModeHybrid)
                    {
                        _silkMode.MaxBits -= 20;
                    }
                }

                if (_silkMode.UseCbr != 0)
                {
                    if (_mode == ModeHybrid)
                    {
                        var otherBits = (short)Math.Max(0, _silkMode.MaxBits - (_silkMode.BitRate * frameSize / _fs));
                        _silkMode.MaxBits = Math.Max(0, _silkMode.MaxBits - (otherBits * 3 / 4));
                        _silkMode.UseCbr = 0;
                    }
                }
                else if (_mode == ModeHybrid)
                {
                    var maxBitRate = ComputeSilkRateForHybrid(_silkMode.MaxBits * _fs / frameSize, currBandwidth, _fs == 50 * frameSize, _useVbr,
                        _silkMode.LbrrCoded != 0, _streamChannels);
                    _silkMode.MaxBits = BitrateToBits(maxBitRate, _fs, frameSize);
                }

                var nBytes = 0;
                if (prefill != 0)
                {
                    var zero = 0;
                    var prefillOffset = _channels * (_encoderBuffer - _delayCompensation - (_fs / 400));
                    GainFade(delayBuffer + prefillOffset, 0, 1f, mode.Overlap, _fs / 400, _channels, mode.Window, _fs);
                    new Span<float>(delayBuffer, prefillOffset).Clear();
                    _silk.Encode(_silkMode, delayBuffer, _encoderBuffer, _enc, ref zero, prefill, activity);
                    _silkMode.OpusCanSwitch = 0;
                }

                if (_silk.Encode(_silkMode, pcmBuf + (totalBuffer * _channels), frameSize, _enc, ref nBytes, 0, activity) != 0)
                {
                    return OpusError.InternalError;
                }

                if (_mode == ModeSilkOnly)
                {
                    currBandwidth = _silkMode.InternalSampleRate switch
                    {
                        8000 => BandwidthNarrowband,
                        12000 => BandwidthMediumband,
                        16000 => BandwidthWideband,
                        _ => currBandwidth,
                    };
                }

                _silkMode.OpusCanSwitch = _silkMode.SwitchReady != 0 && !_nonfinalFrame ? 1 : 0;
                if (activity == -1)
                {
                    activity = _silkMode.SignalType != 0 ? 1 : 0;
                }

                if (nBytes == 0)
                {
                    _rangeFinal = 0;
                    output[0] = GenToc(_mode, _fs / frameSize, currBandwidth, _streamChannels);
                    return 1;
                }

                if (_silkMode.OpusCanSwitch != 0)
                {
                    redundancyBytes = ComputeRedundancyBytes(maxDataBytes, _bitrateBps, frameRate, _streamChannels);
                    redundancy = redundancyBytes != 0;
                    celtToSilk = false;
                    _silkBwSwitch = true;
                }
            }

            // CELT processing.
            var endband = currBandwidth switch
            {
                BandwidthNarrowband => 13,
                BandwidthMediumband or BandwidthWideband => 17,
                BandwidthSuperwideband => 19,
                _ => 21,
            };
            _celt.End = endband;
            _celt.StreamChannels = _streamChannels;
            _celt.Bitrate = CeltEncoder.BitrateMax;
            if (_mode != ModeSilkOnly)
            {
                SetCeltPrediction(_silkMode.ReducedDependency != 0 ? 0 : 2);
            }

            var n4 = _fs / 400;
            if (_mode != ModeSilkOnly && _mode != _prevMode && _prevMode > 0)
            {
                new Span<float>(delayBuffer + ((_encoderBuffer - totalBuffer - n4) * _channels), _channels * n4).CopyTo(new Span<float>(tmpPrefill, _channels * n4));
            }

            if (_channels * (_encoderBuffer - (frameSize + totalBuffer)) > 0)
            {
                var keep = _channels * (_encoderBuffer - frameSize - totalBuffer);
                new Span<float>(delayBuffer + (_channels * frameSize), keep).CopyTo(new Span<float>(delayBuffer, keep));
                new Span<float>(pcmBuf, (frameSize + totalBuffer) * _channels).CopyTo(new Span<float>(delayBuffer + keep, (frameSize + totalBuffer) * _channels));
            }
            else
            {
                new Span<float>(pcmBuf + ((frameSize + totalBuffer - _encoderBuffer) * _channels), _encoderBuffer * _channels)
                    .CopyTo(new Span<float>(delayBuffer, _encoderBuffer * _channels));
            }

            if (_prevHbGain < 1f || hbGain < 1f)
            {
                GainFade(pcmBuf, _prevHbGain, hbGain, mode.Overlap, frameSize, _channels, mode.Window, _fs);
            }

            _prevHbGain = hbGain;
            if (_mode != ModeHybrid || _streamChannels == 1)
            {
                if (equivRate > 32000)
                {
                    _silkMode.StereoWidthQ14 = 16384;
                }
                else if (equivRate < 16000)
                {
                    _silkMode.StereoWidthQ14 = 0;
                }
                else
                {
                    _silkMode.StereoWidthQ14 = 16384 - (2048 * (32000 - equivRate) / (equivRate - 14000));
                }
            }

            if (_channels == 2 && (_hybridStereoWidthQ14 < (1 << 14) || _silkMode.StereoWidthQ14 < (1 << 14)))
            {
                float g1 = _hybridStereoWidthQ14;
                var g2 = (float)(short)_silkMode.StereoWidthQ14;
                g1 *= 1f / 16384;
                g2 *= 1f / 16384;
                StereoFade(pcmBuf, g1, g2, mode.Overlap, frameSize, _channels, mode.Window, _fs);
                _hybridStereoWidthQ14 = (short)_silkMode.StereoWidthQ14;
            }

            if (_mode != ModeCeltOnly && _enc.Tell() + 17 + (20 * (_mode == ModeHybrid ? 1 : 0)) <= 8 * (maxDataBytes - 1))
            {
                if (_mode == ModeHybrid)
                {
                    _enc.EncodeBitLogp(redundancy, 12);
                }

                if (redundancy)
                {
                    _enc.EncodeBitLogp(celtToSilk, 1);
                    int maxRedundancy;
                    if (_mode == ModeHybrid)
                    {
                        maxRedundancy = maxDataBytes - 1 - ((_enc.Tell() + 8 + 3 + 7) >> 3);
                    }
                    else
                    {
                        maxRedundancy = maxDataBytes - 1 - ((_enc.Tell() + 7) >> 3);
                    }

                    redundancyBytes = Math.Min(maxRedundancy, redundancyBytes);
                    redundancyBytes = Math.Min(257, Math.Max(2, redundancyBytes));
                    if (_mode == ModeHybrid)
                    {
                        _enc.EncodeUInt((uint)(redundancyBytes - 2), 256);
                    }
                }
            }
            else
            {
                redundancy = false;
            }

            if (!redundancy)
            {
                _silkBwSwitch = false;
                redundancyBytes = 0;
            }

            var startBand = _mode != ModeCeltOnly ? 17 : 0;
            int nbComprBytes;
            var ret = 0;
            if (_mode == ModeSilkOnly)
            {
                ret = (_enc.Tell() + 7) >> 3;
                _enc.Done();
                nbComprBytes = ret;
            }
            else
            {
                nbComprBytes = maxDataBytes - 1 - redundancyBytes;
                _enc.Shrink((uint)nbComprBytes);
            }

            if (redundancy || _mode != ModeSilkOnly)
            {
                _celt.SetAnalysis(_analysisInfo);
            }

            if (_mode == ModeHybrid)
            {
                _celt.SilkSignalType = _silkMode.SignalType;
                _celt.SilkOffset = _silkMode.Offset;
            }

            if (redundancy && celtToSilk)
            {
                // 5 ms redundant CELT frame for CELT->SILK.
                _celt.Start = 0;
                _celt.Vbr = false;
                _celt.Bitrate = CeltEncoder.BitrateMax;
                if (_celt.Encode(pcmBuf, _fs / 200, packet, data + nbComprBytes, redundancyBytes, null) < 0)
                {
                    return OpusError.InternalError;
                }

                redundantRng = _celt.FinalRange;
                _celt.Reset();
            }

            _celt.Start = startBand;
            packet[0] = 0;
            if (_mode != ModeSilkOnly)
            {
                _celt.Vbr = _useVbr;
                if (_mode == ModeHybrid)
                {
                    if (_useVbr)
                    {
                        _celt.Bitrate = _bitrateBps - _silkMode.BitRate;
                        _celt.ConstrainedVbr = false;
                    }
                }
                else if (_useVbr)
                {
                    _celt.Vbr = true;
                    _celt.ConstrainedVbr = _vbrConstraint;
                    _celt.Bitrate = _bitrateBps;
                }

                if (_mode != _prevMode && _prevMode > 0)
                {
                    _celt.Reset();
                    _celt.Encode(tmpPrefill, n4, _dummy, 0, 2, null);
                    SetCeltPrediction(0);
                }

                if (_enc.Tell() <= 8 * nbComprBytes)
                {
                    ret = _celt.Encode(pcmBuf, frameSize, packet, data, nbComprBytes, _enc);
                    if (ret < 0)
                    {
                        return OpusError.InternalError;
                    }

                    if (redundancy && celtToSilk && _mode == ModeHybrid && nbComprBytes != ret)
                    {
                        Array.Copy(packet, data + nbComprBytes, packet, data + ret, redundancyBytes);
                        nbComprBytes = ret + redundancyBytes;
                    }
                }

                _rangeFinal = _celt.FinalRange;
            }
            else
            {
                _rangeFinal = _enc.Range;
            }

            if (redundancy && !celtToSilk)
            {
                // 5 ms redundant CELT frame for SILK->CELT.
                var n2 = _fs / 200;
                _celt.Reset();
                _celt.Start = 0;
                SetCeltPrediction(0);
                _celt.Vbr = false;
                _celt.Bitrate = CeltEncoder.BitrateMax;
                if (_mode == ModeHybrid)
                {
                    nbComprBytes = ret;
                    _enc.Shrink((uint)nbComprBytes);
                }

                _celt.Encode(pcmBuf + (_channels * (frameSize - n2 - n4)), n4, _dummy, 0, 2, null);
                if (_celt.Encode(pcmBuf + (_channels * (frameSize - n2)), n2, packet, data + nbComprBytes, redundancyBytes, null) < 0)
                {
                    return OpusError.InternalError;
                }

                redundantRng = _celt.FinalRange;
            }

            packet[0] |= GenToc(_mode, _fs / frameSize, currBandwidth, _streamChannels);
            _rangeFinal ^= redundantRng;
            _prevMode = toCelt ? ModeCeltOnly : _mode;
            _prevChannels = _streamChannels;
            _prevFramesize = frameSize;
            _first = false;
            if (_useDtx && _silkMode.UseDtx == 0)
            {
                if (DecideDtxMode(activity != 0, ref _nbNoActivityMsQ1, 2 * 1000 * frameSize / _fs))
                {
                    _rangeFinal = 0;
                    output[0] = GenToc(_mode, _fs / frameSize, currBandwidth, _streamChannels);
                    return 1;
                }
            }
            else
            {
                _nbNoActivityMsQ1 = 0;
            }

            if (_enc.Tell() > (maxDataBytes - 1) * 8)
            {
                if (maxDataBytes < 2)
                {
                    return OpusError.BufferTooSmall;
                }

                packet[1] = 0;
                ret = 1;
                _rangeFinal = 0;
            }
            else if (_mode == ModeSilkOnly && !redundancy)
            {
                // Trailing zero bytes are implied by the range decoder in SILK-only packets.
                while (ret > 2 && packet[ret] == 0)
                {
                    ret--;
                }
            }

            ret += 1 + redundancyBytes;
            packet.AsSpan(0, ret).CopyTo(output);
            if (!_useVbr)
            {
                if (!PadPacket(output, ret, origMaxDataBytes))
                {
                    return OpusError.InternalError;
                }

                ret = origMaxDataBytes;
            }

            return ret;
        }
    }

    /// <summary>CELT_SET_PREDICTION: 0 = intra only, 1 = no pitch prefilter, 2 = full prediction.</summary>
    private void SetCeltPrediction(int value)
    {
        _celt.DisablePf = value <= 1;
        _celt.ForceIntra = value == 0;
    }
}
