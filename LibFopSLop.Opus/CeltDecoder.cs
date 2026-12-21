// Port of libopus 1.6.1 celt/celt_decoder.c (float build; no QEXT, DEEP_PLC or custom modes) (see docs/opus-upstream.md).
// Copyright (c) 2007-2008 CSIRO, 2007-2010 Xiph.Org Foundation, 2008 Gregory Maxwell.
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE-Opus.txt)

namespace LibFopSLop.Opus;

/// <summary>The CELT layer decoder (48 kHz mode, optional downsampling to 24/16/12/8 kHz).</summary>
internal sealed unsafe class CeltDecoder
{
    public const int DecodeBufferSize = 2048;
    public const int MaxPeriod = 1024;
    private const int PlcPitchLagMax = 720;
    private const int PlcPitchLagMin = 100;
    private const int FrameNone = 0;
    private const int FrameNormal = 1;
    private const int FramePlcNoise = 2;
    private const int FramePlcPeriodic = 3;
    private const int BitRes = RangeCoder.BitRes;

    private readonly CeltMode _mode;
    private readonly int _overlap;
    private readonly int _channels;
    private readonly float[] _decodeMem;
    private readonly float[] _oldBandE;
    private readonly float[] _oldLogE;
    private readonly float[] _oldLogE2;
    private readonly float[] _backgroundLogE;
    private readonly float[] _lpc;
    private readonly float[] _preemphMemD = new float[2];
    private readonly RangeCoder _localDec = new();

    private int _lastPitchIndex;
    private int _lossDuration;
    private int _plcDuration;
    private int _lastFrameType;
    private bool _skipPlc;
    private int _postfilterPeriod;
    private int _postfilterPeriodOld;
    private float _postfilterGain;
    private float _postfilterGainOld;
    private int _postfilterTapset;
    private int _postfilterTapsetOld;
    private bool _prefilterAndFold;

    public CeltDecoder(int samplingRate, int channels)
    {
        if (channels is < 1 or > 2)
        {
            throw new ArgumentOutOfRangeException(nameof(channels));
        }

        _mode = CeltMode.Mode48000;
        _overlap = _mode.Overlap;
        _channels = channels;
        StreamChannels = channels;
        Downsample = CeltCommon.ResamplingFactor(samplingRate);
        if (Downsample == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(samplingRate));
        }

        Start = 0;
        End = _mode.EffEBands;
        DisableInv = channels == 1;
        _decodeMem = new float[channels * (DecodeBufferSize + _overlap)];
        _oldBandE = new float[2 * _mode.NbEBands];
        _oldLogE = new float[2 * _mode.NbEBands];
        _oldLogE2 = new float[2 * _mode.NbEBands];
        _backgroundLogE = new float[2 * _mode.NbEBands];
        _lpc = new float[channels * Pitch.LpcOrder];
        Reset();
    }

    public int Downsample { get; }
    public int StreamChannels { get; set; }
    public int Start { get; set; }
    public int End { get; set; }
    public bool Signalling { get; set; } = true;
    public bool DisableInv { get; set; }
    public int Complexity { get; set; }
    public uint Rng { get; private set; }
    public int Error { get; set; }
    public int PostfilterPeriod => _postfilterPeriod;
    public int Lookahead => _overlap / Downsample;

    public void Reset()
    {
        Rng = 0;
        Error = 0;
        _lastPitchIndex = 0;
        _lossDuration = 0;
        _plcDuration = 0;
        _postfilterPeriod = _postfilterPeriodOld = 0;
        _postfilterGain = _postfilterGainOld = 0;
        _postfilterTapset = _postfilterTapsetOld = 0;
        _prefilterAndFold = false;
        _preemphMemD[0] = _preemphMemD[1] = 0;
        Array.Clear(_decodeMem);
        Array.Clear(_oldBandE);
        Array.Clear(_backgroundLogE);
        Array.Clear(_lpc);
        Array.Fill(_oldLogE, -28f);
        Array.Fill(_oldLogE2, -28f);
        _skipPlc = true;
        _lastFrameType = FrameNone;
    }

    private static void DeemphasisStereoSimple(float** input, float* pcm, int n, float coef0, float[] mem)
    {
        var x0 = input[0];
        var x1 = input[1];
        var m0 = mem[0];
        var m1 = mem[1];
        for (var j = 0; j < n; j++)
        {
            var tmp0 = x0[j] + MathOps.VerySmall + m0;
            var tmp1 = x1[j] + MathOps.VerySmall + m1;
            m0 = coef0 * tmp0;
            m1 = coef0 * tmp1;
            pcm[2 * j] = (1 / MathOps.CeltSigScale) * tmp0;
            pcm[(2 * j) + 1] = (1 / MathOps.CeltSigScale) * tmp1;
        }

        mem[0] = m0;
        mem[1] = m1;
    }

    private static void Deemphasis(float** input, float* pcm, int n, int c, int downsample, float[] coef, float[] mem, bool accum)
    {
        if (downsample == 1 && c == 2 && !accum)
        {
            DeemphasisStereoSimple(input, pcm, n, coef[0], mem);
            return;
        }

        var scratch = downsample > 1 ? new float[n] : null;
        var coef0 = coef[0];
        var nd = n / downsample;
        var ch = 0;
        do
        {
            var m = mem[ch];
            var x = input[ch];
            var y = pcm + ch;
            if (downsample > 1)
            {
                for (var j = 0; j < n; j++)
                {
                    var tmp = x[j] + MathOps.VerySmall + m;
                    m = coef0 * tmp;
                    scratch![j] = tmp;
                }
            }
            else if (accum)
            {
                for (var j = 0; j < n; j++)
                {
                    var tmp = x[j] + m + MathOps.VerySmall;
                    m = coef0 * tmp;
                    y[j * c] += (1 / MathOps.CeltSigScale) * tmp;
                }
            }
            else
            {
                for (var j = 0; j < n; j++)
                {
                    var tmp = x[j] + MathOps.VerySmall + m;
                    m = coef0 * tmp;
                    y[j * c] = (1 / MathOps.CeltSigScale) * tmp;
                }
            }

            mem[ch] = m;
            if (downsample > 1)
            {
                if (accum)
                {
                    for (var j = 0; j < nd; j++)
                    {
                        y[j * c] += (1 / MathOps.CeltSigScale) * scratch![j * downsample];
                    }
                }
                else
                {
                    for (var j = 0; j < nd; j++)
                    {
                        y[j * c] = (1 / MathOps.CeltSigScale) * scratch![j * downsample];
                    }
                }
            }
        }
        while (++ch < c);
    }

    private static void Synthesis(CeltMode mode, float* x, float** outSyn, float* oldBandE, int start, int effEnd, int c, int cc, bool isTransient, int lm,
        int downsample, bool silence)
    {
        var overlap = mode.Overlap;
        var nbEBands = mode.NbEBands;
        var n = mode.ShortMdctSize << lm;
        var freqArray = new float[n];
        var mm = 1 << lm;
        int bb, nb, shift;
        if (isTransient)
        {
            bb = mm;
            nb = mode.ShortMdctSize;
            shift = mode.MaxLM;
        }
        else
        {
            bb = 1;
            nb = mode.ShortMdctSize << lm;
            shift = mode.MaxLM - lm;
        }

        fixed (float* freq = freqArray)
        {
            if (cc == 2 && c == 1)
            {
                Bands.DenormaliseBands(mode, x, freq, oldBandE, start, effEnd, mm, downsample, silence);
                var freq2 = outSyn[1] + (overlap / 2);
                Buffer.MemoryCopy(freq, freq2, n * sizeof(float), n * sizeof(float));
                for (var b = 0; b < bb; b++)
                {
                    mode.Mdct.Backward(freq2 + b, outSyn[0] + (nb * b), mode.Window, overlap, shift, bb);
                }

                for (var b = 0; b < bb; b++)
                {
                    mode.Mdct.Backward(freq + b, outSyn[1] + (nb * b), mode.Window, overlap, shift, bb);
                }
            }
            else if (cc == 1 && c == 2)
            {
                var freq2 = outSyn[0] + (overlap / 2);
                Bands.DenormaliseBands(mode, x, freq, oldBandE, start, effEnd, mm, downsample, silence);
                Bands.DenormaliseBands(mode, x + n, freq2, oldBandE + nbEBands, start, effEnd, mm, downsample, silence);
                for (var i = 0; i < n; i++)
                {
                    freq[i] = (.5f * freq[i]) + (.5f * freq2[i]);
                }

                for (var b = 0; b < bb; b++)
                {
                    mode.Mdct.Backward(freq + b, outSyn[0] + (nb * b), mode.Window, overlap, shift, bb);
                }
            }
            else
            {
                var ch = 0;
                do
                {
                    Bands.DenormaliseBands(mode, x + (ch * n), freq, oldBandE + (ch * nbEBands), start, effEnd, mm, downsample, silence);
                    for (var b = 0; b < bb; b++)
                    {
                        mode.Mdct.Backward(freq + b, outSyn[ch] + (nb * b), mode.Window, overlap, shift, bb);
                    }
                }
                while (++ch < cc);
            }
        }
    }

    private static void TfDecode(int start, int end, bool isTransient, int[] tfRes, int lm, RangeCoder dec)
    {
        var budget = dec.Storage * 8;
        var tell = (uint)dec.Tell();
        var logp = isTransient ? 2 : 4;
        var tfSelectRsv = lm > 0 && tell + logp + 1 <= budget ? 1 : 0;
        budget -= (uint)tfSelectRsv;
        var tfChanged = 0;
        var curr = 0;
        for (var i = start; i < end; i++)
        {
            if (tell + logp <= budget)
            {
                curr ^= dec.DecodeBitLogp(logp) ? 1 : 0;
                tell = (uint)dec.Tell();
                tfChanged |= curr;
            }

            tfRes[i] = curr;
            logp = isTransient ? 4 : 5;
        }

        var tfSelect = 0;
        var transient = isTransient ? 1 : 0;
        if (tfSelectRsv != 0
            && CeltCommon.TfSelectTable[(lm * 8) + (4 * transient) + 0 + tfChanged] != CeltCommon.TfSelectTable[(lm * 8) + (4 * transient) + 2 + tfChanged])
        {
            tfSelect = dec.DecodeBitLogp(1) ? 1 : 0;
        }

        for (var i = start; i < end; i++)
        {
            tfRes[i] = CeltCommon.TfSelectTable[(lm * 8) + (4 * transient) + (2 * tfSelect) + tfRes[i]];
        }
    }

    private int PlcPitchSearch(float** decodeMem, int c)
    {
        var lpPitchBuf = new float[DecodeBufferSize >> 1];
        fixed (float* lp = lpPitchBuf)
        {
            Pitch.PitchDownsample(decodeMem, lp, DecodeBufferSize >> 1, c, 2);
            Pitch.PitchSearch(lp + (PlcPitchLagMax >> 1), lp, DecodeBufferSize - PlcPitchLagMax, PlcPitchLagMax - PlcPitchLagMin, out var pitchIndex);
            return PlcPitchLagMax - pitchIndex;
        }
    }

    private void PrefilterAndFold(float* mem, int n)
    {
        var etmpArray = new float[_overlap];
        fixed (float* etmp = etmpArray)
        {
            var ch = 0;
            do
            {
                var decodeMem = mem + (ch * (DecodeBufferSize + _overlap));
                CeltCommon.CombFilter(etmp, decodeMem + DecodeBufferSize - n, _postfilterPeriodOld, _postfilterPeriod, _overlap,
                    -_postfilterGainOld, -_postfilterGain, _postfilterTapsetOld, _postfilterTapset, null, 0);
                for (var i = 0; i < _overlap / 2; i++)
                {
                    decodeMem[DecodeBufferSize - n + i] = (_mode.Window[i] * etmp[_overlap - 1 - i]) + (_mode.Window[_overlap - i - 1] * etmp[i]);
                }
            }
            while (++ch < _channels);
        }
    }

    private void DecodeLost(float* mem, float* oldBandE, float* backgroundLogE, int n, int lm)
    {
        var c = _channels;
        var decodeMem = stackalloc float*[2];
        var outSyn = stackalloc float*[2];
        var mode = _mode;
        var nbEBands = mode.NbEBands;
        var overlap = mode.Overlap;
        var eBands = mode.EBands;
        var ch = 0;
        do
        {
            decodeMem[ch] = mem + (ch * (DecodeBufferSize + overlap));
            outSyn[ch] = decodeMem[ch] + DecodeBufferSize - n;
        }
        while (++ch < c);

        var lossDuration = _lossDuration;
        var start = Start;
        var currFrameType = FramePlcPeriodic;
        if (_plcDuration >= 40 || start != 0 || _skipPlc)
        {
            currFrameType = FramePlcNoise;
        }

        if (currFrameType == FramePlcNoise)
        {
            var end = End;
            var effEnd = Math.Max(start, Math.Min(end, mode.EffEBands));
            var xArray = new float[c * n];
            ch = 0;
            do
            {
                Buffer.MemoryCopy(decodeMem[ch] + n, decodeMem[ch], (DecodeBufferSize - n + overlap) * sizeof(float), (DecodeBufferSize - n + overlap) * sizeof(float));
            }
            while (++ch < c);

            if (_prefilterAndFold)
            {
                PrefilterAndFold(mem, n);
            }

            var decay = lossDuration == 0 ? 1.5f : .5f;
            ch = 0;
            do
            {
                for (var i = start; i < end; i++)
                {
                    oldBandE[(ch * nbEBands) + i] = Math.Max(backgroundLogE[(ch * nbEBands) + i], oldBandE[(ch * nbEBands) + i] - decay);
                }
            }
            while (++ch < c);

            var seed = Rng;
            for (ch = 0; ch < c; ch++)
            {
                for (var i = start; i < effEnd; i++)
                {
                    var boffs = (n * ch) + (eBands[i] << lm);
                    var blen = (eBands[i + 1] - eBands[i]) << lm;
                    for (var j = 0; j < blen; j++)
                    {
                        seed = Bands.LcgRand(seed);
                        xArray[boffs + j] = (int)seed >> 20;
                    }

                    Vq.RenormaliseVector(xArray.AsSpan(boffs, blen), blen, 1f);
                }
            }

            Rng = seed;
            fixed (float* x = xArray)
            {
                Synthesis(mode, x, outSyn, oldBandE, start, effEnd, c, c, false, lm, Downsample, false);
            }

            ch = 0;
            do
            {
                _postfilterPeriod = Math.Max(_postfilterPeriod, CeltCommon.CombFilterMinPeriod);
                _postfilterPeriodOld = Math.Max(_postfilterPeriodOld, CeltCommon.CombFilterMinPeriod);
                CeltCommon.CombFilter(outSyn[ch], outSyn[ch], _postfilterPeriodOld, _postfilterPeriod, mode.ShortMdctSize,
                    _postfilterGainOld, _postfilterGain, _postfilterTapsetOld, _postfilterTapset, mode.Window, overlap);
                if (lm != 0)
                {
                    CeltCommon.CombFilter(outSyn[ch] + mode.ShortMdctSize, outSyn[ch] + mode.ShortMdctSize, _postfilterPeriod, _postfilterPeriod,
                        n - mode.ShortMdctSize, _postfilterGain, _postfilterGain, _postfilterTapset, _postfilterTapset, mode.Window, overlap);
                }
            }
            while (++ch < c);

            _postfilterPeriodOld = _postfilterPeriod;
            _postfilterGainOld = _postfilterGain;
            _postfilterTapsetOld = _postfilterTapset;
            _prefilterAndFold = false;
            _skipPlc = true;
        }
        else
        {
            var fade = 1f;
            int pitchIndex;
            if (_lastFrameType != FramePlcPeriodic)
            {
                _lastPitchIndex = pitchIndex = PlcPitchSearch(decodeMem, c);
            }
            else
            {
                pitchIndex = _lastPitchIndex;
                fade = .8f;
            }

            var excLength = Math.Min(2 * pitchIndex, MaxPeriod);
            var excArray = new float[MaxPeriod + Pitch.LpcOrder];
            var firTmpArray = new float[excLength];
            var window = mode.Window;
            var ac = stackalloc float[Pitch.LpcOrder + 1];
            var lpcMem = stackalloc float[Pitch.LpcOrder];
            fixed (float* excBase = excArray)
            fixed (float* firTmp = firTmpArray)
            fixed (float* lpcBase = _lpc)
            {
                var exc = excBase + Pitch.LpcOrder;
                ch = 0;
                do
                {
                    float s1 = 0;
                    var buf = decodeMem[ch];
                    var lpc = lpcBase + (ch * Pitch.LpcOrder);
                    for (var i = 0; i < MaxPeriod + Pitch.LpcOrder; i++)
                    {
                        exc[i - Pitch.LpcOrder] = buf[DecodeBufferSize - MaxPeriod - Pitch.LpcOrder + i];
                    }

                    if (_lastFrameType != FramePlcPeriodic)
                    {
                        Pitch.Autocorr(exc, ac, window, overlap, Pitch.LpcOrder, MaxPeriod);
                        ac[0] *= 1.0001f;
                        for (var i = 1; i <= Pitch.LpcOrder; i++)
                        {
                            ac[i] -= ac[i] * (0.008f * 0.008f) * i * i;
                        }

                        Pitch.Lpc(lpc, ac, Pitch.LpcOrder);
                    }

                    Pitch.Fir(exc + MaxPeriod - excLength, lpc, firTmp, excLength, Pitch.LpcOrder);
                    Buffer.MemoryCopy(firTmp, exc + MaxPeriod - excLength, excLength * sizeof(float), excLength * sizeof(float));

                    float decay;
                    {
                        float e1 = 1, e2 = 1;
                        var decayLength = excLength >> 1;
                        for (var i = 0; i < decayLength; i++)
                        {
                            var e = exc[MaxPeriod - decayLength + i];
                            e1 += e * e;
                            e = exc[MaxPeriod - (2 * decayLength) + i];
                            e2 += e * e;
                        }

                        e1 = Math.Min(e1, e2);
                        decay = MathOps.Sqrt(e1 / e2);
                    }

                    Buffer.MemoryCopy(buf + n, buf, (DecodeBufferSize - n) * sizeof(float), (DecodeBufferSize - n) * sizeof(float));
                    var extrapolationOffset = MaxPeriod - pitchIndex;
                    var extrapolationLen = n + overlap;
                    var attenuation = fade * decay;
                    for (int i = 0, j = 0; i < extrapolationLen; i++, j++)
                    {
                        if (j >= pitchIndex)
                        {
                            j -= pitchIndex;
                            attenuation *= decay;
                        }

                        buf[DecodeBufferSize - n + i] = attenuation * exc[extrapolationOffset + j];
                        var tmp = buf[DecodeBufferSize - MaxPeriod - n + extrapolationOffset + j];
                        s1 += tmp * tmp;
                    }

                    for (var i = 0; i < Pitch.LpcOrder; i++)
                    {
                        lpcMem[i] = buf[DecodeBufferSize - n - 1 - i];
                    }

                    Pitch.Iir(buf + DecodeBufferSize - n, lpc, buf + DecodeBufferSize - n, extrapolationLen, Pitch.LpcOrder, lpcMem);

                    float s2 = 0;
                    for (var i = 0; i < extrapolationLen; i++)
                    {
                        var tmp = buf[DecodeBufferSize - n + i];
                        s2 += tmp * tmp;
                    }

                    if (!(s1 > 0.2f * s2))
                    {
                        for (var i = 0; i < extrapolationLen; i++)
                        {
                            buf[DecodeBufferSize - n + i] = 0;
                        }
                    }
                    else if (s1 < s2)
                    {
                        var ratio = MathOps.Sqrt(((.5f * s1) + 1) / (s2 + 1));
                        for (var i = 0; i < overlap; i++)
                        {
                            var tmpG = 1f - (window[i] * (1f - ratio));
                            buf[DecodeBufferSize - n + i] = tmpG * buf[DecodeBufferSize - n + i];
                        }

                        for (var i = overlap; i < extrapolationLen; i++)
                        {
                            buf[DecodeBufferSize - n + i] = ratio * buf[DecodeBufferSize - n + i];
                        }
                    }
                }
                while (++ch < c);
            }

            _prefilterAndFold = true;
        }

        _lossDuration = Math.Min(10000, lossDuration + (1 << lm));
        _plcDuration = Math.Min(10000, _plcDuration + (1 << lm));
        _lastFrameType = currFrameType;
    }

    /// <summary>
    /// celt_decode_with_ec. data null (or len &lt;= 1) runs packet-loss concealment. pcm receives frameSize interleaved float samples
    /// per channel scaled to [-1, 1]. dec is the shared range decoder when called from the Opus layer (hybrid), else null.
    /// </summary>
    public int Decode(byte[]? data, int offset, int len, float* pcm, int frameSize, RangeCoder? dec, bool accum)
    {
        var cc = _channels;
        var c = StreamChannels;
        var mode = _mode;
        var nbEBands = mode.NbEBands;
        var overlap = mode.Overlap;
        var eBands = mode.EBands;
        var start = Start;
        var end = End;
        frameSize *= Downsample;
        int lm;
        for (lm = 0; lm <= mode.MaxLM; lm++)
        {
            if (mode.ShortMdctSize << lm == frameSize)
            {
                break;
            }
        }

        if (lm > mode.MaxLM)
        {
            return OpusError.BadArg;
        }

        var mm = 1 << lm;
        if (len < 0 || len > 1275 || pcm == null)
        {
            return OpusError.BadArg;
        }

        var n = mm * mode.ShortMdctSize;
        var effEnd = Math.Min(end, mode.EffEBands);
        var decodeMem = stackalloc float*[2];
        var outSyn = stackalloc float*[2];
        fixed (float* mem = _decodeMem)
        fixed (float* oldBandE = _oldBandE)
        fixed (float* oldLogE = _oldLogE)
        fixed (float* oldLogE2 = _oldLogE2)
        fixed (float* backgroundLogE = _backgroundLogE)
        {
            var ch = 0;
            do
            {
                decodeMem[ch] = mem + (ch * (DecodeBufferSize + overlap));
                outSyn[ch] = decodeMem[ch] + DecodeBufferSize - n;
            }
            while (++ch < cc);

            if (data == null || len <= 1)
            {
                DecodeLost(mem, oldBandE, backgroundLogE, n, lm);
                Deemphasis(outSyn, pcm, n, cc, Downsample, mode.Preemph, _preemphMemD, accum);
                return frameSize / Downsample;
            }

            if (_lossDuration == 0)
            {
                _skipPlc = false;
            }

            if (dec == null)
            {
                _localDec.Init(data, offset, len);
                dec = _localDec;
            }

            if (c == 1)
            {
                for (var i = 0; i < nbEBands; i++)
                {
                    oldBandE[i] = Math.Max(oldBandE[i], oldBandE[nbEBands + i]);
                }
            }

            var totalBits = len * 8;
            var tell = dec.Tell();
            bool silence;
            if (tell >= totalBits)
            {
                silence = true;
            }
            else if (tell == 1)
            {
                silence = dec.DecodeBitLogp(15);
            }
            else
            {
                silence = false;
            }

            if (silence)
            {
                tell = len * 8;
                dec.AddBitsTotal(tell - dec.Tell());
            }

            float postfilterGain = 0;
            var postfilterPitch = 0;
            var postfilterTapset = 0;
            if (start == 0 && tell + 16 <= totalBits)
            {
                if (dec.DecodeBitLogp(1))
                {
                    var octave = (int)dec.DecodeUInt(6);
                    postfilterPitch = (16 << octave) + (int)dec.DecodeBits(4 + octave) - 1;
                    var qg = (int)dec.DecodeBits(3);
                    if (dec.Tell() + 2 <= totalBits)
                    {
                        postfilterTapset = dec.DecodeIcdf(CeltCommon.TapsetIcdf, 2);
                    }

                    postfilterGain = .09375f * (qg + 1);
                }

                tell = dec.Tell();
            }

            bool isTransient;
            if (lm > 0 && tell + 3 <= totalBits)
            {
                isTransient = dec.DecodeBitLogp(3);
                tell = dec.Tell();
            }
            else
            {
                isTransient = false;
            }

            var shortBlocks = isTransient;
            var intraEner = tell + 3 <= totalBits && dec.DecodeBitLogp(3);
            if (!intraEner && _lossDuration != 0)
            {
                ch = 0;
                do
                {
                    float safety = 0;
                    var missing = Math.Min(10, _lossDuration >> lm);
                    if (lm == 0)
                    {
                        safety = 1.5f;
                    }
                    else if (lm == 1)
                    {
                        safety = .5f;
                    }

                    for (var i = start; i < end; i++)
                    {
                        var index = (ch * nbEBands) + i;
                        if (oldBandE[index] < Math.Max(oldLogE[index], oldLogE2[index]))
                        {
                            var e0 = oldBandE[index];
                            var e1 = oldLogE[index];
                            var e2 = oldLogE2[index];
                            var slope = Math.Max(e1 - e0, .5f * (e2 - e0));
                            slope = Math.Min(slope, 2f);
                            e0 -= Math.Max(0, (1 + missing) * slope);
                            oldBandE[index] = Math.Max(-20f, e0);
                        }
                        else
                        {
                            oldBandE[index] = Math.Min(Math.Min(oldBandE[index], oldLogE[index]), oldLogE2[index]);
                        }

                        oldBandE[index] -= safety;
                    }
                }
                while (++ch < 2);
            }

            CeltEnergy.UnquantCoarseEnergy(mode, start, end, _oldBandE, intraEner, dec, c, lm);
            var tfRes = new int[nbEBands];
            TfDecode(start, end, isTransient, tfRes, lm, dec);
            tell = dec.Tell();
            var spreadDecision = Vq.SpreadNormal;
            if (tell + 4 <= totalBits)
            {
                spreadDecision = dec.DecodeIcdf(CeltCommon.SpreadIcdf, 5);
            }

            var cap = new int[nbEBands];
            CeltCommon.InitCaps(mode, cap, lm, c);
            var offsets = new int[nbEBands];
            var dynallocLogp = 6;
            totalBits <<= BitRes;
            tell = (int)dec.TellFrac();
            for (var i = start; i < end; i++)
            {
                var width = c * (eBands[i + 1] - eBands[i]) << lm;
                var quanta = Math.Min(width << BitRes, Math.Max(6 << BitRes, width));
                var dynallocLoopLogp = dynallocLogp;
                var boost = 0;
                while (tell + (dynallocLoopLogp << BitRes) < totalBits && boost < cap[i])
                {
                    var flag = dec.DecodeBitLogp(dynallocLoopLogp);
                    tell = (int)dec.TellFrac();
                    if (!flag)
                    {
                        break;
                    }

                    boost += quanta;
                    totalBits -= quanta;
                    dynallocLoopLogp = 1;
                }

                offsets[i] = boost;
                if (boost > 0)
                {
                    dynallocLogp = Math.Max(2, dynallocLogp - 1);
                }
            }

            var fineQuant = new int[nbEBands];
            var allocTrim = tell + (6 << BitRes) <= totalBits ? dec.DecodeIcdf(CeltCommon.TrimIcdf, 7) : 5;
            var bits = ((len * 8) << BitRes) - (int)dec.TellFrac() - 1;
            var antiCollapseRsv = isTransient && lm >= 2 && bits >= (lm + 2) << BitRes ? 1 << BitRes : 0;
            bits -= antiCollapseRsv;
            var pulses = new int[nbEBands];
            var finePriority = new int[nbEBands];
            var intensity = 0;
            var dualStereo = 0;
            var codedBands = CeltRate.ComputeAllocation(mode, start, end, offsets, cap, allocTrim, ref intensity, ref dualStereo, bits, out var balance,
                pulses, fineQuant, finePriority, c, lm, dec, false, 0, 0);
            CeltEnergy.UnquantFineEnergy(mode, start, end, _oldBandE, null, fineQuant, dec, c);
            var xArray = new float[c * n];
            ch = 0;
            do
            {
                Buffer.MemoryCopy(decodeMem[ch] + n, decodeMem[ch], (DecodeBufferSize - n + overlap) * sizeof(float), (DecodeBufferSize - n + overlap) * sizeof(float));
            }
            while (++ch < cc);

            var collapseMasksArray = new byte[c * nbEBands];
            var antiCollapseOn = false;
            fixed (float* x = xArray)
            fixed (byte* collapseMasks = collapseMasksArray)
            fixed (int* pulsesP = pulses)
            fixed (int* tfResP = tfRes)
            {
                var rng = Rng;
                Bands.QuantAllBands(false, mode, start, end, x, c == 2 ? x + n : null, collapseMasks, null, pulsesP, shortBlocks, spreadDecision,
                    dualStereo != 0, intensity, tfResP, (len * (8 << BitRes)) - antiCollapseRsv, balance, dec, lm, codedBands, ref rng, 0, DisableInv);
                Rng = rng;
                if (antiCollapseRsv > 0)
                {
                    antiCollapseOn = dec.DecodeBits(1) != 0;
                }

                CeltEnergy.UnquantEnergyFinalise(mode, start, end, _oldBandE, fineQuant, finePriority, (len * 8) - dec.Tell(), dec, c);
                if (antiCollapseOn)
                {
                    Bands.AntiCollapse(mode, x, collapseMasks, lm, c, n, start, end, oldBandE, oldLogE, oldLogE2, pulsesP, Rng, false);
                }

                if (silence)
                {
                    for (var i = 0; i < c * nbEBands; i++)
                    {
                        oldBandE[i] = -28f;
                    }
                }

                if (_prefilterAndFold)
                {
                    PrefilterAndFold(mem, n);
                }

                Synthesis(mode, x, outSyn, oldBandE, start, effEnd, c, cc, isTransient, lm, Downsample, silence);
            }

            ch = 0;
            do
            {
                _postfilterPeriod = Math.Max(_postfilterPeriod, CeltCommon.CombFilterMinPeriod);
                _postfilterPeriodOld = Math.Max(_postfilterPeriodOld, CeltCommon.CombFilterMinPeriod);
                CeltCommon.CombFilter(outSyn[ch], outSyn[ch], _postfilterPeriodOld, _postfilterPeriod, mode.ShortMdctSize,
                    _postfilterGainOld, _postfilterGain, _postfilterTapsetOld, _postfilterTapset, mode.Window, overlap);
                if (lm != 0)
                {
                    CeltCommon.CombFilter(outSyn[ch] + mode.ShortMdctSize, outSyn[ch] + mode.ShortMdctSize, _postfilterPeriod, postfilterPitch,
                        n - mode.ShortMdctSize, _postfilterGain, postfilterGain, _postfilterTapset, postfilterTapset, mode.Window, overlap);
                }
            }
            while (++ch < cc);

            _postfilterPeriodOld = _postfilterPeriod;
            _postfilterGainOld = _postfilterGain;
            _postfilterTapsetOld = _postfilterTapset;
            _postfilterPeriod = postfilterPitch;
            _postfilterGain = postfilterGain;
            _postfilterTapset = postfilterTapset;
            if (lm != 0)
            {
                _postfilterPeriodOld = _postfilterPeriod;
                _postfilterGainOld = _postfilterGain;
                _postfilterTapsetOld = _postfilterTapset;
            }

            if (c == 1)
            {
                Array.Copy(_oldBandE, 0, _oldBandE, nbEBands, nbEBands);
            }

            if (!isTransient)
            {
                Array.Copy(_oldLogE, _oldLogE2, 2 * nbEBands);
                Array.Copy(_oldBandE, _oldLogE, 2 * nbEBands);
            }
            else
            {
                for (var i = 0; i < 2 * nbEBands; i++)
                {
                    oldLogE[i] = Math.Min(oldLogE[i], oldBandE[i]);
                }
            }

            var maxBackgroundIncrease = Math.Min(160, _lossDuration + mm) * 0.001f;
            for (var i = 0; i < 2 * nbEBands; i++)
            {
                backgroundLogE[i] = Math.Min(backgroundLogE[i] + maxBackgroundIncrease, oldBandE[i]);
            }

            ch = 0;
            do
            {
                for (var i = 0; i < start; i++)
                {
                    oldBandE[(ch * nbEBands) + i] = 0;
                    oldLogE[(ch * nbEBands) + i] = oldLogE2[(ch * nbEBands) + i] = -28f;
                }

                for (var i = end; i < nbEBands; i++)
                {
                    oldBandE[(ch * nbEBands) + i] = 0;
                    oldLogE[(ch * nbEBands) + i] = oldLogE2[(ch * nbEBands) + i] = -28f;
                }
            }
            while (++ch < 2);

            Rng = dec.Range;
            Deemphasis(outSyn, pcm, n, cc, Downsample, mode.Preemph, _preemphMemD, accum);
            _lossDuration = 0;
            _plcDuration = 0;
            _lastFrameType = FrameNormal;
            _prefilterAndFold = false;
            if (dec.Tell() > 8 * len)
            {
                return OpusError.InternalError;
            }

            if (dec.Error != 0)
            {
                Error = 1;
            }

            return frameSize / Downsample;
        }
    }
}

/// <summary>Opus error codes (opus_defines.h).</summary>
public static class OpusError
{
    public const int Ok = 0;
    public const int BadArg = -1;
    public const int BufferTooSmall = -2;
    public const int InternalError = -3;
    public const int InvalidPacket = -4;
    public const int Unimplemented = -5;
    public const int InvalidState = -6;
    public const int AllocFail = -7;
}
