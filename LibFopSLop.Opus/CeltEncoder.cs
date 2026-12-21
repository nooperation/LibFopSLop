// Port of libopus 1.6.1 celt/celt_encoder.c (float build, no QEXT, no surround masking) (see docs/opus-upstream.md).
// Copyright (c) 2007-2008 CSIRO, 2007-2010 Xiph.Org Foundation, 2008 Gregory Maxwell.
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE-Opus.txt)

namespace LibFopSLop.Opus;

/// <summary>Tonality/music analysis results handed to CELT (celt.h AnalysisInfo).</summary>
internal sealed class AnalysisInfo
{
    public const int LeakBands = 19;

    public bool Valid;
    public float Tonality;
    public float TonalitySlope;
    public float Noisiness;
    public float Activity;
    public float MusicProb;
    public float MusicProbMin;
    public float MusicProbMax;
    public int Bandwidth;
    public float ActivityProbability;
    public float MaxPitchRatio;
    public readonly byte[] LeakBoost = new byte[LeakBands];

    public void CopyFrom(AnalysisInfo other)
    {
        Valid = other.Valid;
        Tonality = other.Tonality;
        TonalitySlope = other.TonalitySlope;
        Noisiness = other.Noisiness;
        Activity = other.Activity;
        MusicProb = other.MusicProb;
        MusicProbMin = other.MusicProbMin;
        MusicProbMax = other.MusicProbMax;
        Bandwidth = other.Bandwidth;
        ActivityProbability = other.ActivityProbability;
        MaxPitchRatio = other.MaxPitchRatio;
        Array.Copy(other.LeakBoost, LeakBoost, LeakBands);
    }

    public void Clear()
    {
        Valid = false;
        Tonality = TonalitySlope = Noisiness = Activity = MusicProb = MusicProbMin = MusicProbMax = ActivityProbability = MaxPitchRatio = 0;
        Bandwidth = 0;
        Array.Clear(LeakBoost);
    }
}

/// <summary>The CELT layer encoder (OpusCustomEncoder) for the 48 kHz / 960 mode.</summary>
internal sealed unsafe class CeltEncoder
{
    public const int BitrateMax = -1;
    private const int BitRes = RangeCoder.BitRes;
    private const float Epsilon = 1e-15f;
    private const double MPi = 3.141592653; // celt_encoder.c's fallback M_PI (MSVC does not define it)
    private const int MaxPeriod = CeltCommon.CombFilterMaxPeriod;
    private const int MinPeriod = CeltCommon.CombFilterMinPeriod;

    private static readonly byte[] InvTable =
    [
        255, 255, 156, 110, 86, 70, 59, 51, 45, 40, 37, 33, 31, 28, 26, 25,
        23, 22, 21, 20, 19, 18, 17, 16, 16, 15, 15, 14, 13, 13, 12, 12,
        12, 12, 11, 11, 11, 10, 10, 10, 9, 9, 9, 9, 9, 9, 8, 8,
        8, 8, 8, 7, 7, 7, 7, 7, 7, 6, 6, 6, 6, 6, 6, 6,
        6, 6, 6, 6, 6, 6, 6, 6, 6, 5, 5, 5, 5, 5, 5, 5,
        5, 5, 5, 5, 5, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4,
        4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 3, 3,
        3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 2,
    ];

    private static readonly float[] IntensityThresholds = [1, 2, 3, 4, 5, 6, 7, 8, 16, 24, 36, 44, 50, 56, 62, 67, 72, 79, 88, 106, 134];
    private static readonly float[] IntensityHysteresis = [1, 1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 2, 2, 2, 3, 3, 4, 5, 6, 8, 8];

    private readonly CeltMode _mode = CeltMode.Mode48000;
    private readonly int _channels;

    // Settings (kept across reset).
    public int StreamChannels;
    public bool ForceIntra;
    public bool Clip = true;
    public bool DisablePf;
    public int Complexity = 5;
    public int Upsample = 1;
    public int Start;
    public int End;
    public int Bitrate = BitrateMax;
    public bool Vbr;
    public bool ConstrainedVbr = true;
    public int LossRate;
    public int LsbDepth = 24;
    public bool Lfe;
    public bool DisableInv;

    // State cleared on reset.
    private uint _rng;
    private int _spreadDecision;
    private float _delayedIntra;
    private int _tonalAverage;
    private int _lastCodedBands;
    private int _hfAverage;
    private int _tapsetDecision;
    private int _prefilterPeriod;
    private float _prefilterGain;
    private int _prefilterTapset;
    private int _consecTransient;
    private readonly AnalysisInfo _analysis = new();
    public int SilkSignalType;
    public int SilkOffset;
    private readonly float[] _preemphMemE = new float[2];
    private readonly float[] _preemphMemD = new float[2];
    private int _vbrReservoir;
    private int _vbrDrift;
    private int _vbrOffset;
    private int _vbrCount;
    private float _overlapMax;
    private float _stereoSaving;
    private int _intensity;
    private float _specAvg;
    private readonly float[] _inMem;
    private readonly float[] _prefilterMem;
    private readonly float[] _oldBandE;
    private readonly float[] _oldLogE;
    private readonly float[] _oldLogE2;
    private readonly float[] _energyError;

    // Per-frame scratch sized for 20 ms frames.
    private readonly float[] _in;
    private readonly float[] _freq;
    private readonly float[] _x;
    private readonly float[] _bandE;
    private readonly float[] _bandLogE;
    private readonly float[] _bandLogE2;
    private readonly float[] _error;
    private readonly float[] _surroundDynalloc;
    private readonly int[] _fineQuant;
    private readonly int[] _pulses;
    private readonly int[] _cap;
    private readonly int[] _offsets;
    private readonly int[] _importance;
    private readonly int[] _spreadWeight;
    private readonly int[] _finePriority;
    private readonly int[] _tfRes;
    private readonly byte[] _collapseMasks;
    private readonly float[] _pre;
    private readonly float[] _pitchBuf;
    private readonly float[] _transientTmp;
    private readonly float[] _toneX;
    private readonly float[] _follower;
    private readonly float[] _noiseFloor;
    private readonly float[] _bandLogE3;
    private readonly float[] _mask;
    private readonly float[] _sig;
    private readonly int[] _metric;
    private readonly int[] _path0;
    private readonly int[] _path1;
    private readonly float[] _tfTmp;
    private readonly float[] _tfTmp1;
    private readonly RangeCoder _ownEnc = new();
    private readonly CeltEnergy.EnergyScratch _energyScratch;

    public CeltEncoder(int sampleRate, int channels)
    {
        if (channels is < 1 or > 2)
        {
            throw new ArgumentOutOfRangeException(nameof(channels));
        }

        _channels = channels;
        StreamChannels = channels;
        End = _mode.EffEBands;
        Upsample = CeltCommon.ResamplingFactor(sampleRate);
        var nb = _mode.NbEBands;
        var overlap = _mode.Overlap;
        const int n = 960;
        _inMem = new float[channels * overlap];
        _prefilterMem = new float[channels * MaxPeriod];
        _oldBandE = new float[channels * nb];
        _oldLogE = new float[channels * nb];
        _oldLogE2 = new float[channels * nb];
        _energyError = new float[channels * nb];
        _in = new float[channels * (n + overlap)];
        _freq = new float[channels * n];
        _x = new float[channels * n];
        _bandE = new float[nb * channels];
        _bandLogE = new float[nb * channels];
        _bandLogE2 = new float[nb * channels];
        _error = new float[nb * channels];
        _surroundDynalloc = new float[nb * channels];
        _fineQuant = new int[nb];
        _pulses = new int[nb];
        _cap = new int[nb];
        _offsets = new int[nb];
        _importance = new int[nb];
        _spreadWeight = new int[nb];
        _finePriority = new int[nb];
        _tfRes = new int[nb];
        _collapseMasks = new byte[channels * nb];
        _pre = new float[channels * (n + MaxPeriod)];
        _pitchBuf = new float[(MaxPeriod + n) >> 1];
        _transientTmp = new float[n + overlap];
        _toneX = new float[n + overlap];
        _follower = new float[channels * nb];
        _noiseFloor = new float[channels * nb];
        _bandLogE3 = new float[nb];
        _mask = new float[nb];
        _sig = new float[nb];
        _metric = new int[nb];
        _path0 = new int[nb];
        _path1 = new int[nb];
        var widest = (_mode.EBands[nb] - _mode.EBands[nb - 1]) << _mode.MaxLM;
        _tfTmp = new float[widest];
        _tfTmp1 = new float[widest];
        _energyScratch = new CeltEnergy.EnergyScratch(channels * nb);
        Reset();
    }

    public int Channels => _channels;

    public CeltMode Mode => _mode;

    public uint FinalRange => _rng;

    public AnalysisInfo Analysis => _analysis;

    public void Reset()
    {
        _rng = 0;
        _tonalAverage = 0;
        _lastCodedBands = 0;
        _prefilterPeriod = 0;
        _prefilterGain = 0;
        _prefilterTapset = 0;
        _consecTransient = 0;
        _analysis.Clear();
        SilkSignalType = 0;
        SilkOffset = 0;
        Array.Clear(_preemphMemE);
        Array.Clear(_preemphMemD);
        _vbrReservoir = 0;
        _vbrDrift = 0;
        _vbrCount = 0;
        _overlapMax = 0;
        _stereoSaving = 0;
        _intensity = 0;
        _specAvg = 0;
        Array.Clear(_inMem);
        Array.Clear(_prefilterMem);
        Array.Clear(_oldBandE);
        Array.Clear(_energyError);
        Array.Fill(_oldLogE, -28f);
        Array.Fill(_oldLogE2, -28f);
        _vbrOffset = 0;
        _delayedIntra = 1;
        _spreadDecision = Vq.SpreadNormal;
        _tonalAverage = 256;
        _hfAverage = 0;
        _tapsetDecision = 0;
    }

    public void SetAnalysis(AnalysisInfo? info)
    {
        if (info is not null)
        {
            _analysis.CopyFrom(info);
        }
    }

    private static float CMax(float a, float b) => a > b ? a : b;

    private static float CMin(float a, float b) => a < b ? a : b;

    private static int TransientAnalysis(float* input, int len, int c, float* tmp, out float tfEstimate, ref int tfChan, bool allowWeakTransients,
        out bool weakTransient, float toneFreq, float toneishness)
    {
        var maskMetric = 0;
        var forwardDecay = .0625f;
        weakTransient = false;
        if (allowWeakTransients)
        {
            forwardDecay = .03125f;
        }

        var len2 = len / 2;
        for (var ch = 0; ch < c; ch++)
        {
            float mem0 = 0, mem1 = 0;
            for (var i = 0; i < len; i++)
            {
                var x = input[i + (ch * len)];
                var y = mem0 + x;
                var mem00 = mem0;
                mem0 = mem0 - x + (.5f * mem1);
                mem1 = x - mem00;
                tmp[i] = y;
            }

            new Span<float>(tmp, 12).Clear();
            float mean = 0;
            mem0 = 0;
            for (var i = 0; i < len2; i++)
            {
                var x2 = (tmp[2 * i] * tmp[2 * i]) + (tmp[(2 * i) + 1] * tmp[(2 * i) + 1]);
                mean += x2;
                mem0 = x2 + ((1f - forwardDecay) * mem0);
                tmp[i] = forwardDecay * mem0;
            }

            mem0 = 0;
            float maxE = 0;
            for (var i = len2 - 1; i >= 0; i--)
            {
                mem0 = tmp[i] + (0.875f * mem0);
                tmp[i] = 0.125f * mem0;
                maxE = CMax(maxE, 0.125f * mem0);
            }

            mean = (float)Math.Sqrt(mean * maxE * .5 * len2);
            var norm = len2 / (Epsilon + mean);
            var unmask = 0;
            for (var i = 12; i < len2 - 5; i += 4)
            {
                var f = Math.Floor(64 * norm * (tmp[i] + Epsilon));
                var id = (int)(0 > (127 < f ? 127 : f) ? 0 : (127 < f ? 127 : f));
                unmask += InvTable[id];
            }

            unmask = 64 * unmask * 4 / (6 * (len2 - 17));
            if (unmask > maskMetric)
            {
                tfChan = ch;
                maskMetric = unmask;
            }
        }

        var isTransient = maskMetric > 200;
        if (toneishness > .98f && toneFreq < 0.026f)
        {
            isTransient = false;
            maskMetric = 0;
        }

        if (allowWeakTransients && isTransient && maskMetric < 600)
        {
            isTransient = false;
            weakTransient = true;
        }

        var tfMaxRaw = (float)Math.Sqrt(27 * maskMetric) - 42;
        var tfMax = 0 > tfMaxRaw ? 0 : tfMaxRaw;
        var arg = (double)((float)0.0069 * (163 < tfMax ? 163 : tfMax)) - 0.139;
        tfEstimate = (float)Math.Sqrt(0 > arg ? 0 : arg);
        return isTransient ? 1 : 0;
    }

    private static bool PatchTransientDecision(float[] newE, float[] oldE, int nbEBands, int start, int end, int c)
    {
        Span<float> spreadOld = stackalloc float[26];
        if (c == 1)
        {
            spreadOld[start] = oldE[start];
            for (var i = start + 1; i < end; i++)
            {
                spreadOld[i] = CMax(spreadOld[i - 1] - 1.0f, oldE[i]);
            }
        }
        else
        {
            spreadOld[start] = CMax(oldE[start], oldE[start + nbEBands]);
            for (var i = start + 1; i < end; i++)
            {
                spreadOld[i] = CMax(spreadOld[i - 1] - 1.0f, CMax(oldE[i], oldE[i + nbEBands]));
            }
        }

        for (var i = end - 2; i >= start; i--)
        {
            spreadOld[i] = CMax(spreadOld[i], spreadOld[i + 1] - 1.0f);
        }

        float meanDiff = 0;
        var ch = 0;
        do
        {
            for (var i = Math.Max(2, start); i < end - 1; i++)
            {
                var x1 = CMax(0, newE[i + (ch * nbEBands)]);
                var x2 = CMax(0, spreadOld[i]);
                meanDiff += CMax(0, x1 - x2);
            }
        }
        while (++ch < c);
        meanDiff /= (float)(c * (end - 1 - Math.Max(2, start)));
        return meanDiff > 1f;
    }

    private void ComputeMdcts(int shortBlocks, float* input, float* output, int c, int cc, int lm, int upsample)
    {
        var overlap = _mode.Overlap;
        int n, b, shift;
        if (shortBlocks != 0)
        {
            b = shortBlocks;
            n = _mode.ShortMdctSize;
            shift = _mode.MaxLM;
        }
        else
        {
            b = 1;
            n = _mode.ShortMdctSize << lm;
            shift = _mode.MaxLM - lm;
        }

        var ch = 0;
        do
        {
            for (var block = 0; block < b; block++)
            {
                _mode.Mdct.Forward(input + (ch * ((b * n) + overlap)) + (block * n), output + block + (ch * n * b), _mode.Window, overlap, shift, b);
            }
        }
        while (++ch < cc);
        if (cc == 2 && c == 1)
        {
            for (var i = 0; i < b * n; i++)
            {
                output[i] = (.5f * output[i]) + (.5f * output[(b * n) + i]);
            }
        }

        if (upsample != 1)
        {
            ch = 0;
            do
            {
                var bound = b * n / upsample;
                for (var i = 0; i < bound; i++)
                {
                    output[(ch * b * n) + i] *= upsample;
                }

                new Span<float>(output + (ch * b * n) + bound, (b * n) - bound).Clear();
            }
            while (++ch < c);
        }
    }

    /// <summary>celt_preemphasis: <paramref name="pcm"/> is interleaved opus_res (±1 floats) with <paramref name="cc"/> channels.</summary>
    internal static void Preemphasis(float* pcm, float* inp, int n, int cc, int upsample, float[] coef, ref float mem, bool clip)
    {
        var coef0 = coef[0];
        var m = mem;
        if (coef[1] == 0 && upsample == 1 && !clip)
        {
            for (var i = 0; i < n; i++)
            {
                var x = 32768f * pcm[cc * i];
                inp[i] = x - m;
                m = coef0 * x;
            }

            mem = m;
            return;
        }

        var nu = n / upsample;
        if (upsample != 1)
        {
            new Span<float>(inp, n).Clear();
        }

        for (var i = 0; i < nu; i++)
        {
            inp[i * upsample] = 32768f * pcm[cc * i];
        }

        if (clip)
        {
            for (var i = 0; i < nu; i++)
            {
                var v = inp[i * upsample];
                inp[i * upsample] = CMax(-65536f, CMin(65536f, v));
            }
        }

        for (var i = 0; i < n; i++)
        {
            var x = inp[i];
            inp[i] = x - m;
            m = coef0 * x;
        }

        mem = m;
    }

    private static float L1Metric(float* tmp, int n, int lm, float bias)
    {
        float l1 = 0;
        for (var i = 0; i < n; i++)
        {
            l1 += MathF.Abs(tmp[i]);
        }

        return l1 + (lm * bias * l1);
    }

    private int TfAnalysis(int len, int isTransient, int[] tfRes, int lambda, float* x, int n0, int lm, float tfEstimate, int tfChan, int[] importance)
    {
        var m = _mode;
        var eBands = m.EBands;
        var bias = .04f * CMax(-.25f, .5f - tfEstimate);
        var metric = _metric;
        var path0 = _path0;
        var path1 = _path1;
        fixed (float* tmp = _tfTmp)
        fixed (float* tmp1 = _tfTmp1)
        {
            for (var i = 0; i < len; i++)
            {
                var bestLevel = 0;
                var n = (eBands[i + 1] - eBands[i]) << lm;
                var narrow = eBands[i + 1] - eBands[i] == 1;
                Buffer.MemoryCopy(x + (tfChan * n0) + (eBands[i] << lm), tmp, n * sizeof(float), n * sizeof(float));
                var l1 = L1Metric(tmp, n, isTransient != 0 ? lm : 0, bias);
                var bestL1 = l1;
                if (isTransient != 0 && !narrow)
                {
                    Buffer.MemoryCopy(tmp, tmp1, n * sizeof(float), n * sizeof(float));
                    Bands.Haar1(tmp1, n >> lm, 1 << lm);
                    l1 = L1Metric(tmp1, n, lm + 1, bias);
                    if (l1 < bestL1)
                    {
                        bestL1 = l1;
                        bestLevel = -1;
                    }
                }

                for (var k = 0; k < lm + ((isTransient != 0 || narrow) ? 0 : 1); k++)
                {
                    var b = isTransient != 0 ? lm - k - 1 : k + 1;
                    Bands.Haar1(tmp, n >> k, 1 << k);
                    l1 = L1Metric(tmp, n, b, bias);
                    if (l1 < bestL1)
                    {
                        bestL1 = l1;
                        bestLevel = k + 1;
                    }
                }

                metric[i] = isTransient != 0 ? 2 * bestLevel : -2 * bestLevel;
                if (narrow && (metric[i] == 0 || metric[i] == -2 * lm))
                {
                    metric[i] -= 1;
                }
            }
        }

        var table = CeltCommon.TfSelectTable;
        var row = lm * 8;
        var tfSelect = 0;
        Span<int> selcost = stackalloc int[2];
        for (var sel = 0; sel < 2; sel++)
        {
            var cost0 = importance[0] * Math.Abs(metric[0] - (2 * table[row + (4 * isTransient) + (2 * sel) + 0]));
            var cost1 = (importance[0] * Math.Abs(metric[0] - (2 * table[row + (4 * isTransient) + (2 * sel) + 1]))) + (isTransient != 0 ? 0 : lambda);
            for (var i = 1; i < len; i++)
            {
                var curr0 = Math.Min(cost0, cost1 + lambda);
                var curr1 = Math.Min(cost0 + lambda, cost1);
                cost0 = curr0 + (importance[i] * Math.Abs(metric[i] - (2 * table[row + (4 * isTransient) + (2 * sel) + 0])));
                cost1 = curr1 + (importance[i] * Math.Abs(metric[i] - (2 * table[row + (4 * isTransient) + (2 * sel) + 1])));
            }

            cost0 = Math.Min(cost0, cost1);
            selcost[sel] = cost0;
        }

        if (selcost[1] < selcost[0] && isTransient != 0)
        {
            tfSelect = 1;
        }

        {
            var cost0 = importance[0] * Math.Abs(metric[0] - (2 * table[row + (4 * isTransient) + (2 * tfSelect) + 0]));
            var cost1 = (importance[0] * Math.Abs(metric[0] - (2 * table[row + (4 * isTransient) + (2 * tfSelect) + 1]))) + (isTransient != 0 ? 0 : lambda);
            for (var i = 1; i < len; i++)
            {
                int curr0, curr1;
                var from0 = cost0;
                var from1 = cost1 + lambda;
                if (from0 < from1)
                {
                    curr0 = from0;
                    path0[i] = 0;
                }
                else
                {
                    curr0 = from1;
                    path0[i] = 1;
                }

                from0 = cost0 + lambda;
                from1 = cost1;
                if (from0 < from1)
                {
                    curr1 = from0;
                    path1[i] = 0;
                }
                else
                {
                    curr1 = from1;
                    path1[i] = 1;
                }

                cost0 = curr0 + (importance[i] * Math.Abs(metric[i] - (2 * table[row + (4 * isTransient) + (2 * tfSelect) + 0])));
                cost1 = curr1 + (importance[i] * Math.Abs(metric[i] - (2 * table[row + (4 * isTransient) + (2 * tfSelect) + 1])));
            }

            tfRes[len - 1] = cost0 < cost1 ? 0 : 1;
        }

        for (var i = len - 2; i >= 0; i--)
        {
            tfRes[i] = tfRes[i + 1] == 1 ? path1[i + 1] : path0[i + 1];
        }

        return tfSelect;
    }

    private static void TfEncode(int start, int end, int isTransient, int[] tfRes, int lm, int tfSelect, RangeCoder enc)
    {
        var budget = enc.Storage * 8;
        var tell = (uint)enc.Tell();
        var logp = isTransient != 0 ? 2 : 4;
        var tfSelectRsv = lm > 0 && tell + logp + 1 <= budget ? 1 : 0;
        budget -= (uint)tfSelectRsv;
        var curr = 0;
        var tfChanged = 0;
        for (var i = start; i < end; i++)
        {
            if (tell + logp <= budget)
            {
                enc.EncodeBitLogp((tfRes[i] ^ curr) != 0, logp);
                tell = (uint)enc.Tell();
                curr = tfRes[i];
                tfChanged |= curr;
            }
            else
            {
                tfRes[i] = curr;
            }

            logp = isTransient != 0 ? 4 : 5;
        }

        var table = CeltCommon.TfSelectTable;
        var row = lm * 8;
        if (tfSelectRsv != 0 && table[row + (4 * isTransient) + 0 + tfChanged] != table[row + (4 * isTransient) + 2 + tfChanged])
        {
            enc.EncodeBitLogp(tfSelect != 0, 1);
        }
        else
        {
            tfSelect = 0;
        }

        for (var i = start; i < end; i++)
        {
            tfRes[i] = table[row + (4 * isTransient) + (2 * tfSelect) + tfRes[i]];
        }
    }

    private int AllocTrimAnalysis(float* x, float[] bandLogE, int end, int lm, int c, int n0, ref float stereoSaving, float tfEstimate,
        int intensity, float surroundTrim, int equivRate)
    {
        var m = _mode;
        var eBands = m.EBands;
        float diff = 0;
        var trim = 5f;
        if (equivRate < 64000)
        {
            trim = 4f;
        }
        else if (equivRate < 80000)
        {
            var frac = (equivRate - 64000) >> 10;
            trim = 4f + (1f / 16f * frac);
        }

        if (c == 2)
        {
            float sum = 0;
            for (var i = 0; i < 8; i++)
            {
                var partial = Pitch.InnerProd(x + (eBands[i] << lm), x + n0 + (eBands[i] << lm), (eBands[i + 1] - eBands[i]) << lm);
                sum += partial;
            }

            sum = 1f / 8 * sum;
            sum = CMin(1f, MathF.Abs(sum));
            var minXc = sum;
            for (var i = 8; i < intensity; i++)
            {
                var partial = Pitch.InnerProd(x + (eBands[i] << lm), x + n0 + (eBands[i] << lm), (eBands[i + 1] - eBands[i]) << lm);
                minXc = CMin(minXc, MathF.Abs(partial));
            }

            minXc = CMin(1f, MathF.Abs(minXc));
            var logXc = MathOps.Log2(1.001f - (sum * sum));
            var logXc2 = CMax(.5f * logXc, MathOps.Log2(1.001f - (minXc * minXc)));
            trim += CMax(-4f, .75f * logXc);
            stereoSaving = CMin(stereoSaving + 0.25f, -(.5f * logXc2));
        }

        var ch = 0;
        do
        {
            for (var i = 0; i < end - 1; i++)
            {
                diff += bandLogE[i + (ch * m.NbEBands)] * (2 + (2 * i) - end);
            }
        }
        while (++ch < c);
        diff /= c * (end - 1);
        trim -= CMax(-2f, CMin(2f, (diff + 1f) / 6));
        trim -= surroundTrim;
        trim -= 2 * tfEstimate;
        if (_analysis.Valid)
        {
            trim -= CMax(-2f, CMin(2f, 2f * (_analysis.TonalitySlope + .05f)));
        }

        var trimIndex = (int)MathF.Floor(.5f + trim);
        return Math.Max(0, Math.Min(10, trimIndex));
    }

    private bool StereoAnalysis(float* x, int lm, int n0)
    {
        var eBands = _mode.EBands;
        float sumLr = Epsilon, sumMs = Epsilon;
        for (var i = 0; i < 13; i++)
        {
            for (var j = eBands[i] << lm; j < eBands[i + 1] << lm; j++)
            {
                var l = x[j];
                var r = x[n0 + j];
                var mid = l + r;
                var side = l - r;
                sumLr += MathF.Abs(l) + MathF.Abs(r);
                sumMs += MathF.Abs(mid) + MathF.Abs(side);
            }
        }

        sumMs = 0.707107f * sumMs;
        var thetas = 13;
        if (lm <= 1)
        {
            thetas -= 8;
        }

        return ((eBands[13] << (lm + 1)) + thetas) * sumMs > (eBands[13] << (lm + 1)) * sumLr;
    }

    private static float MedianOf5(float[] x, int o)
    {
        float t0, t1, t3, t4;
        var t2 = x[o + 2];
        if (x[o] > x[o + 1])
        {
            t0 = x[o + 1];
            t1 = x[o];
        }
        else
        {
            t0 = x[o];
            t1 = x[o + 1];
        }

        if (x[o + 3] > x[o + 4])
        {
            t3 = x[o + 4];
            t4 = x[o + 3];
        }
        else
        {
            t3 = x[o + 3];
            t4 = x[o + 4];
        }

        if (t0 > t3)
        {
            (t0, t3) = (t3, t0);
            (t1, t4) = (t4, t1);
        }

        if (t2 > t1)
        {
            return t1 < t3 ? CMin(t2, t3) : CMin(t4, t1);
        }

        return t2 < t3 ? CMin(t1, t3) : CMin(t2, t4);
    }

    private static float MedianOf3(float[] x, int o)
    {
        float t0, t1;
        if (x[o] > x[o + 1])
        {
            t0 = x[o + 1];
            t1 = x[o];
        }
        else
        {
            t0 = x[o];
            t1 = x[o + 1];
        }

        var t2 = x[o + 2];
        if (t1 < t2)
        {
            return t1;
        }

        return t0 < t2 ? t2 : t0;
    }

    private float DynallocAnalysis(float[] bandLogE, float[] bandLogE2, float[] oldBandE, int nbEBands, int start, int end, int c, int[] offsets,
        int lsbDepth, short[] logN, int isTransient, bool vbr, bool constrainedVbr, short[] eBands, int lm, int effectiveBytes, out int totBoostOut,
        bool lfe, float[] surroundDynalloc, int[] importance, int[] spreadWeight, float toneFreq, float toneishness)
    {
        var totBoost = 0;
        var follower = _follower;
        var noiseFloor = _noiseFloor;
        var bandLogE3 = _bandLogE3;
        Array.Clear(offsets, 0, nbEBands);
        var maxDepth = -31.9f;
        for (var i = 0; i < end; i++)
        {
            noiseFloor[i] = (0.0625f * logN[i]) + .5f + (9 - lsbDepth) - CeltEnergy.EMeans[i] + (.0062f * (i + 5) * (i + 5));
        }

        var ch = 0;
        do
        {
            for (var i = 0; i < end; i++)
            {
                maxDepth = CMax(maxDepth, bandLogE[(ch * nbEBands) + i] - noiseFloor[i]);
            }
        }
        while (++ch < c);
        {
            var mask = _mask;
            var sig = _sig;
            for (var i = 0; i < end; i++)
            {
                mask[i] = bandLogE[i] - noiseFloor[i];
            }

            if (c == 2)
            {
                for (var i = 0; i < end; i++)
                {
                    mask[i] = CMax(mask[i], bandLogE[nbEBands + i] - noiseFloor[i]);
                }
            }

            Array.Copy(mask, sig, end);
            for (var i = 1; i < end; i++)
            {
                mask[i] = CMax(mask[i], mask[i - 1] - 2f);
            }

            for (var i = end - 2; i >= 0; i--)
            {
                mask[i] = CMax(mask[i], mask[i + 1] - 3f);
            }

            for (var i = 0; i < end; i++)
            {
                var smr = sig[i] - CMax(CMax(0, maxDepth - 12f), mask[i]);
                var shift = Math.Min(5, Math.Max(0, -(int)MathF.Floor(.5f + smr)));
                spreadWeight[i] = 32 >> shift;
            }
        }

        if (effectiveBytes >= 30 + (5 * lm) && !lfe)
        {
            var last = 0;
            ch = 0;
            do
            {
                Array.Copy(bandLogE2, ch * nbEBands, bandLogE3, 0, end);
                if (lm == 0)
                {
                    for (var i = 0; i < Math.Min(8, end); i++)
                    {
                        bandLogE3[i] = CMax(bandLogE2[(ch * nbEBands) + i], oldBandE[(ch * nbEBands) + i]);
                    }
                }

                var f = ch * nbEBands;
                follower[f] = bandLogE3[0];
                for (var i = 1; i < end; i++)
                {
                    if (bandLogE3[i] > bandLogE3[i - 1] + .5f)
                    {
                        last = i;
                    }

                    follower[f + i] = CMin(follower[f + i - 1] + 1.5f, bandLogE3[i]);
                }

                for (var i = last - 1; i >= 0; i--)
                {
                    follower[f + i] = CMin(follower[f + i], CMin(follower[f + i + 1] + 2f, bandLogE3[i]));
                }

                const float offset = 1f;
                for (var i = 2; i < end - 2; i++)
                {
                    follower[f + i] = CMax(follower[f + i], MedianOf5(bandLogE3, i - 2) - offset);
                }

                var tmp = MedianOf3(bandLogE3, 0) - offset;
                follower[f] = CMax(follower[f], tmp);
                follower[f + 1] = CMax(follower[f + 1], tmp);
                tmp = MedianOf3(bandLogE3, end - 3) - offset;
                follower[f + end - 2] = CMax(follower[f + end - 2], tmp);
                follower[f + end - 1] = CMax(follower[f + end - 1], tmp);
                for (var i = 0; i < end; i++)
                {
                    follower[f + i] = CMax(follower[f + i], noiseFloor[i]);
                }
            }
            while (++ch < c);
            if (c == 2)
            {
                for (var i = start; i < end; i++)
                {
                    follower[nbEBands + i] = CMax(follower[nbEBands + i], follower[i] - 4f);
                    follower[i] = CMax(follower[i], follower[nbEBands + i] - 4f);
                    follower[i] = .5f * (CMax(0, bandLogE[i] - follower[i]) + CMax(0, bandLogE[nbEBands + i] - follower[nbEBands + i]));
                }
            }
            else
            {
                for (var i = start; i < end; i++)
                {
                    follower[i] = CMax(0, bandLogE[i] - follower[i]);
                }
            }

            for (var i = start; i < end; i++)
            {
                follower[i] = CMax(follower[i], surroundDynalloc[i]);
            }

            for (var i = start; i < end; i++)
            {
                importance[i] = (int)MathF.Floor(.5f + (13 * MathOps.Exp2(CMin(follower[i], 4f))));
            }

            if ((!vbr || constrainedVbr) && isTransient == 0)
            {
                for (var i = start; i < end; i++)
                {
                    follower[i] = .5f * follower[i];
                }
            }

            for (var i = start; i < end; i++)
            {
                if (i < 8)
                {
                    follower[i] *= 2;
                }

                if (i >= 12)
                {
                    follower[i] = .5f * follower[i];
                }
            }

            if (toneishness > .98f)
            {
                var freqBin = (int)Math.Floor(.5 + (toneFreq * 120 / MPi));
                for (var i = start; i < end; i++)
                {
                    if (freqBin >= eBands[i] && freqBin <= eBands[i + 1])
                    {
                        follower[i] += 2f;
                    }

                    if (freqBin >= eBands[i] - 1 && freqBin <= eBands[i + 1] + 1)
                    {
                        follower[i] += 1f;
                    }

                    if (freqBin >= eBands[i] - 2 && freqBin <= eBands[i + 1] + 2)
                    {
                        follower[i] += 1f;
                    }

                    if (freqBin >= eBands[i] - 3 && freqBin <= eBands[i + 1] + 3)
                    {
                        follower[i] += .5f;
                    }
                }

                if (freqBin >= eBands[end])
                {
                    follower[end - 1] += 2f;
                    follower[end - 2] += 1f;
                }
            }

            if (_analysis.Valid)
            {
                for (var i = start; i < Math.Min(AnalysisInfo.LeakBands, end); i++)
                {
                    follower[i] = follower[i] + (1f / 64f * _analysis.LeakBoost[i]);
                }
            }

            for (var i = start; i < end; i++)
            {
                int boost, boostBits;
                follower[i] = CMin(follower[i], 4);
                var width = (c * (eBands[i + 1] - eBands[i])) << lm;
                if (width < 6)
                {
                    boost = (int)follower[i];
                    boostBits = (boost * width) << BitRes;
                }
                else if (width > 48)
                {
                    boost = (int)(follower[i] * 8);
                    boostBits = ((boost * width) << BitRes) / 8;
                }
                else
                {
                    boost = (int)(follower[i] * width / 6);
                    boostBits = (boost * 6) << BitRes;
                }

                if ((!vbr || (constrainedVbr && isTransient == 0)) && (totBoost + boostBits) >> BitRes >> 3 > 2 * effectiveBytes / 3)
                {
                    var cap = (2 * effectiveBytes / 3) << BitRes << 3;
                    offsets[i] = cap - totBoost;
                    totBoost = cap;
                    break;
                }

                offsets[i] = boost;
                totBoost += boostBits;
            }
        }
        else
        {
            for (var i = start; i < end; i++)
            {
                importance[i] = 13;
            }
        }

        totBoostOut = totBoost;
        return maxDepth;
    }

    private static bool ToneLpc(float* x, int len, int delay, float* lpc)
    {
        float r00 = 0, r01 = 0, r02 = 0;
        for (var i = 0; i < len - (2 * delay); i++)
        {
            r00 += x[i] * x[i];
            r01 += x[i] * x[i + delay];
            r02 += x[i] * x[i + (2 * delay)];
        }

        float edges = 0;
        for (var i = 0; i < delay; i++)
        {
            edges += (x[len + i - (2 * delay)] * x[len + i - (2 * delay)]) - (x[i] * x[i]);
        }

        var r11 = r00 + edges;
        edges = 0;
        for (var i = 0; i < delay; i++)
        {
            edges += (x[len + i - delay] * x[len + i - delay]) - (x[i + delay] * x[i + delay]);
        }

        var r22 = r11 + edges;
        edges = 0;
        for (var i = 0; i < delay; i++)
        {
            edges += (x[len + i - (2 * delay)] * x[len + i - delay]) - (x[i] * x[i + delay]);
        }

        var r12 = r01 + edges;
        {
            var rr00 = r00 + r22;
            var rr01 = r01 + r12;
            var rr11 = 2 * r11;
            var rr02 = 2 * r02;
            var rr12 = r12 + r01;
            var rr22 = r00 + r22;
            r00 = rr00;
            r01 = rr01;
            r11 = rr11;
            r02 = rr02;
            r12 = rr12;
            _ = rr22;
        }

        var den = (r00 * r11) - (r01 * r01);
        if (den < .001f * (r00 * r11))
        {
            return true;
        }

        var num1 = (r02 * r11) - (r01 * r12);
        if (num1 >= den)
        {
            lpc[1] = 1f;
        }
        else if (num1 <= -den)
        {
            lpc[1] = -1f;
        }
        else
        {
            lpc[1] = num1 / den;
        }

        var num0 = (r00 * r12) - (r02 * r01);
        if (.5f * num0 >= den)
        {
            lpc[0] = 1.999999f;
        }
        else if (.5f * num0 <= -den)
        {
            lpc[0] = -1.999999f;
        }
        else
        {
            lpc[0] = num0 / den;
        }

        return false;
    }

    private float ToneDetect(float* input, int cc, int n, out float toneishness, int fs)
    {
        var delay = 1;
        var lpc = stackalloc float[2];
        fixed (float* x = _toneX)
        {
            if (cc == 2)
            {
                for (var i = 0; i < n; i++)
                {
                    x[i] = input[i] + input[i + n];
                }
            }
            else
            {
                for (var i = 0; i < n; i++)
                {
                    x[i] = input[i];
                }
            }

            var fail = ToneLpc(x, n, delay, lpc);
            while (delay <= fs / 3000 && (fail || (lpc[0] > 1f && lpc[1] < 0)))
            {
                delay *= 2;
                fail = ToneLpc(x, n, delay, lpc);
            }

            if (!fail && (lpc[0] * lpc[0]) + (3.999999 * lpc[1]) < 0)
            {
                toneishness = -lpc[1];
                return (float)(Math.Acos(.5f * lpc[0]) / delay);
            }

            toneishness = 0;
            return -1;
        }
    }

    private bool RunPrefilter(float* input, int cc, int n, int prefilterTapset, out int pitch, out float gain, out int qgain, bool enabled, int complexity,
        float tfEstimate, int nbAvailableBytes, float toneFreq, float toneishness)
    {
        var mode = _mode;
        var overlap = mode.Overlap;
        int pitchIndex;
        float gain1;
        int qg;
        bool pfOn;
        Span<float> before = stackalloc float[2];
        Span<float> after = stackalloc float[2];
        before.Clear();
        after.Clear();
        var cancelPitch = false;
        fixed (float* preBase = _pre)
        fixed (float* prefilterMem = _prefilterMem)
        fixed (float* inMem = _inMem)
        fixed (float* window = mode.Window)
        {
            var pre = stackalloc float*[2];
            pre[0] = preBase;
            pre[1] = preBase + (n + MaxPeriod);
            var ch = 0;
            do
            {
                Buffer.MemoryCopy(prefilterMem + (ch * MaxPeriod), pre[ch], MaxPeriod * sizeof(float), MaxPeriod * sizeof(float));
                Buffer.MemoryCopy(input + (ch * (n + overlap)) + overlap, pre[ch] + MaxPeriod, n * sizeof(float), n * sizeof(float));
            }
            while (++ch < cc);

            if (enabled && toneishness > .99f)
            {
                var multiple = 1;
                if (toneFreq >= 3.1416f)
                {
                    toneFreq = 3.141593f - toneFreq;
                }

                while (toneFreq >= multiple * 0.39f)
                {
                    multiple++;
                }

                pitchIndex = toneFreq > 0.006148f
                    ? Math.Min((int)Math.Floor(.5 + (2f * MPi * multiple / toneFreq)), MaxPeriod - 2)
                    : MinPeriod;
                gain1 = .75f;
            }
            else if (enabled && complexity >= 5)
            {
                fixed (float* pitchBuf = _pitchBuf)
                {
                    Pitch.PitchDownsample(pre, pitchBuf, (MaxPeriod + n) >> 1, cc, 2);
                    Pitch.PitchSearch(pitchBuf + (MaxPeriod >> 1), pitchBuf, n, MaxPeriod - (3 * MinPeriod), out pitchIndex);
                    pitchIndex = MaxPeriod - pitchIndex;
                    gain1 = Pitch.RemoveDoubling(pitchBuf, MaxPeriod, MinPeriod, n, ref pitchIndex, _prefilterPeriod, _prefilterGain);
                }

                if (pitchIndex > MaxPeriod - 2)
                {
                    pitchIndex = MaxPeriod - 2;
                }

                gain1 = .7f * gain1;
                if (LossRate > 2)
                {
                    gain1 = .5f * gain1;
                }

                if (LossRate > 4)
                {
                    gain1 = .5f * gain1;
                }

                if (LossRate > 8)
                {
                    gain1 = 0;
                }
            }
            else
            {
                gain1 = 0;
                pitchIndex = MinPeriod;
            }

            if (_analysis.Valid)
            {
                gain1 = gain1 * _analysis.MaxPitchRatio;
            }

            var pfThreshold = .2f;
            if (Math.Abs(pitchIndex - _prefilterPeriod) * 10 > pitchIndex)
            {
                pfThreshold += .2f;
                if (tfEstimate > .98f)
                {
                    gain1 = 0;
                }
            }

            if (nbAvailableBytes < 25)
            {
                pfThreshold += .1f;
            }

            if (nbAvailableBytes < 35)
            {
                pfThreshold += .1f;
            }

            if (_prefilterGain > .4f)
            {
                pfThreshold -= .1f;
            }

            if (_prefilterGain > .55f)
            {
                pfThreshold -= .1f;
            }

            pfThreshold = CMax(pfThreshold, .2f);
            if (gain1 < pfThreshold)
            {
                gain1 = 0;
                pfOn = false;
                qg = 0;
            }
            else
            {
                if (MathF.Abs(gain1 - _prefilterGain) < .1f)
                {
                    gain1 = _prefilterGain;
                }

                qg = (int)MathF.Floor(.5f + (gain1 * 32 / 3)) - 1;
                qg = Math.Max(0, Math.Min(7, qg));
                gain1 = 0.09375f * (qg + 1);
                pfOn = true;
            }

            ch = 0;
            do
            {
                var offset = mode.ShortMdctSize - overlap;
                _prefilterPeriod = Math.Max(_prefilterPeriod, MinPeriod);
                Buffer.MemoryCopy(inMem + (ch * overlap), input + (ch * (n + overlap)), overlap * sizeof(float), overlap * sizeof(float));
                for (var i = 0; i < n; i++)
                {
                    before[ch] += MathF.Abs(input[(ch * (n + overlap)) + overlap + i]);
                }

                if (offset != 0)
                {
                    CeltCommon.CombFilter(input + (ch * (n + overlap)) + overlap, pre[ch] + MaxPeriod, _prefilterPeriod, _prefilterPeriod, offset,
                        -_prefilterGain, -_prefilterGain, _prefilterTapset, _prefilterTapset, null, 0);
                }

                CeltCommon.CombFilter(input + (ch * (n + overlap)) + overlap + offset, pre[ch] + MaxPeriod + offset, _prefilterPeriod, pitchIndex, n - offset,
                    -_prefilterGain, -gain1, _prefilterTapset, prefilterTapset, mode.Window, overlap);
                for (var i = 0; i < n; i++)
                {
                    after[ch] += MathF.Abs(input[(ch * (n + overlap)) + overlap + i]);
                }
            }
            while (++ch < cc);

            if (cc == 2)
            {
                var thresh0 = (.25f * gain1 * before[0]) + (.01f * before[1]);
                var thresh1 = (.25f * gain1 * before[1]) + (.01f * before[0]);
                if (after[0] - before[0] > thresh0 || after[1] - before[1] > thresh1)
                {
                    cancelPitch = true;
                }

                if (before[0] - after[0] < thresh0 && before[1] - after[1] < thresh1)
                {
                    cancelPitch = true;
                }
            }
            else if (after[0] > before[0])
            {
                cancelPitch = true;
            }

            if (cancelPitch)
            {
                ch = 0;
                do
                {
                    var offset = mode.ShortMdctSize - overlap;
                    Buffer.MemoryCopy(pre[ch] + MaxPeriod, input + (ch * (n + overlap)) + overlap, n * sizeof(float), n * sizeof(float));
                    CeltCommon.CombFilter(input + (ch * (n + overlap)) + overlap + offset, pre[ch] + MaxPeriod + offset, _prefilterPeriod, pitchIndex, overlap,
                        -_prefilterGain, 0, _prefilterTapset, prefilterTapset, mode.Window, overlap);
                }
                while (++ch < cc);
                gain1 = 0;
                pfOn = false;
                qg = 0;
            }

            ch = 0;
            do
            {
                Buffer.MemoryCopy(input + (ch * (n + overlap)) + n, inMem + (ch * overlap), overlap * sizeof(float), overlap * sizeof(float));
                if (n > MaxPeriod)
                {
                    Buffer.MemoryCopy(pre[ch] + n, prefilterMem + (ch * MaxPeriod), MaxPeriod * sizeof(float), MaxPeriod * sizeof(float));
                }
                else
                {
                    Buffer.MemoryCopy(prefilterMem + (ch * MaxPeriod) + n, prefilterMem + (ch * MaxPeriod), (MaxPeriod - n) * sizeof(float), (MaxPeriod - n) * sizeof(float));
                    Buffer.MemoryCopy(pre[ch] + MaxPeriod, prefilterMem + (ch * MaxPeriod) + MaxPeriod - n, n * sizeof(float), n * sizeof(float));
                }
            }
            while (++ch < cc);
        }

        gain = gain1;
        pitch = pitchIndex;
        qgain = qg;
        return pfOn;
    }

    private int ComputeVbr(int baseTarget, int lm, int bitrate, int lastCodedBands, int c, int intensity, bool constrainedVbr, float stereoSaving,
        int totBoost, float tfEstimate, bool pitchChange, float maxDepth, bool lfe, float temporalVbr)
    {
        var nbEBands = _mode.NbEBands;
        var eBands = _mode.EBands;
        var codedBands = lastCodedBands != 0 ? lastCodedBands : nbEBands;
        var codedBins = eBands[codedBands] << lm;
        if (c == 2)
        {
            codedBins += eBands[Math.Min(intensity, codedBands)] << lm;
        }

        var target = baseTarget;
        if (_analysis.Valid && _analysis.Activity < .4)
        {
            target -= (int)((codedBins << BitRes) * (.4f - _analysis.Activity));
        }

        if (c == 2)
        {
            var codedStereoBands = Math.Min(intensity, codedBands);
            var codedStereoDof = (eBands[codedStereoBands] << lm) - codedStereoBands;
            var maxFrac = 0.8f * codedStereoDof / codedBins;
            stereoSaving = CMin(stereoSaving, 1f);
            target -= (int)CMin(maxFrac * target, (stereoSaving - 0.1f) * (float)(codedStereoDof << BitRes));
        }

        target += totBoost - (19 << lm);
        const float tfCalibration = 0.044f;
        target += (int)((tfEstimate - tfCalibration) * target);
        if (_analysis.Valid && !lfe)
        {
            var tonal = CMax(0f, _analysis.Tonality - .15f) - 0.12f;
            var tonalTarget = target + (int)((codedBins << BitRes) * 1.2f * tonal);
            if (pitchChange)
            {
                tonalTarget += (int)((codedBins << BitRes) * .8f);
            }

            target = tonalTarget;
        }

        {
            var bins = eBands[nbEBands - 2] << lm;
            var floorDepth = (int)(((c * bins) << BitRes) * maxDepth);
            floorDepth = Math.Max(floorDepth, target >> 2);
            target = Math.Min(target, floorDepth);
        }

        if (constrainedVbr)
        {
            target = baseTarget + (int)(0.67f * (target - baseTarget));
        }

        if (tfEstimate < .2f)
        {
            var amount = .0000031f * Math.Max(0, Math.Min(32000, 96000 - bitrate));
            var tvbrFactor = temporalVbr * amount;
            target += (int)(tvbrFactor * target);
        }

        return Math.Min(2 * baseTarget, target);
    }

    /// <summary>
    /// celt_encode_with_ec: <paramref name="pcm"/> holds <paramref name="frameSize"/> interleaved opus_res samples per channel.
    /// With <paramref name="enc"/> null the encoder owns the range coder over <paramref name="compressed"/>.
    /// Returns the byte count or a negative Opus error.
    /// </summary>
    public int Encode(float* pcm, int frameSize, byte[] compressed, int compressedOffset, int nbCompressedBytes, RangeCoder? enc)
    {
        var mode = _mode;
        var nbEBands = mode.NbEBands;
        var overlap = mode.Overlap;
        var eBands = mode.EBands;
        var start = Start;
        var end = End;
        var hybrid = start != 0;
        var cc = _channels;
        var c = StreamChannels;
        float tfEstimate = 0;
        if (nbCompressedBytes < 2 || pcm == null)
        {
            return OpusError.BadArg;
        }

        frameSize *= Upsample;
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

        var m = 1 << lm;
        var n = m * mode.ShortMdctSize;
        int tell0Frac, tell, nbFilledBytes;
        if (enc is null)
        {
            tell0Frac = tell = 1;
            nbFilledBytes = 0;
        }
        else
        {
            tell0Frac = (int)enc.TellFrac();
            tell = enc.Tell();
            nbFilledBytes = (tell + 4) >> 3;
        }

        const int packetSizeCap = 1275;
        nbCompressedBytes = Math.Min(nbCompressedBytes, packetSizeCap);
        int vbrRate, effectiveBytes;
        if (Vbr && Bitrate != BitrateMax)
        {
            vbrRate = (Bitrate * 6 / (6 * mode.Fs / frameSize)) << BitRes;
            effectiveBytes = vbrRate >> (3 + BitRes);
        }
        else
        {
            vbrRate = 0;
            var tmp = Bitrate * frameSize;
            if (tell > 1)
            {
                tmp += tell * mode.Fs;
            }

            if (Bitrate != BitrateMax)
            {
                nbCompressedBytes = Math.Max(2, Math.Min(nbCompressedBytes, (tmp + (4 * mode.Fs)) / (8 * mode.Fs)));
                enc?.Shrink((uint)nbCompressedBytes);
            }

            effectiveBytes = nbCompressedBytes - nbFilledBytes;
        }

        var nbAvailableBytes = nbCompressedBytes - nbFilledBytes;
        var equivRate = ((nbCompressedBytes * 8 * 50) << (3 - lm)) - (((40 * c) + 20) * ((400 >> lm) - 50));
        if (Bitrate != BitrateMax)
        {
            equivRate = Math.Min(equivRate, Bitrate - (((40 * c) + 20) * ((400 >> lm) - 50)));
        }

        if (enc is null)
        {
            _ownEnc.InitEncoder(compressed, compressedOffset, nbCompressedBytes);
            enc = _ownEnc;
        }

        if (vbrRate > 0 && ConstrainedVbr)
        {
            var vbrBound = vbrRate;
            var maxAllowed = Math.Min(Math.Max(tell == 1 ? 2 : 0, (vbrRate + vbrBound - _vbrReservoir) >> (BitRes + 3)), nbAvailableBytes);
            if (maxAllowed < nbAvailableBytes)
            {
                nbCompressedBytes = nbFilledBytes + maxAllowed;
                nbAvailableBytes = maxAllowed;
                enc.Shrink((uint)nbCompressedBytes);
            }
        }

        var totalBits = nbCompressedBytes * 8;
        var effEnd = end;
        if (effEnd > mode.EffEBands)
        {
            effEnd = mode.EffEBands;
        }

        fixed (float* inBase = _in)
        fixed (float* freq = _freq)
        fixed (float* x = _x)
        fixed (float* bandE = _bandE)
        fixed (float* prefilterMem = _prefilterMem)
        fixed (int* pulses = _pulses)
        fixed (int* tfRes = _tfRes)
        fixed (byte* collapseMasks = _collapseMasks)
        fixed (int* spreadWeight = _spreadWeight)
        {
            var input = inBase;
            var sampleMax = CMax(_overlapMax, MaxAbs(pcm, c * (n - overlap) / Upsample));
            _overlapMax = MaxAbs(pcm + (c * (n - overlap) / Upsample), c * overlap / Upsample);
            sampleMax = CMax(sampleMax, _overlapMax);
            var silence = sampleMax <= (float)1 / (1 << LsbDepth);
            if (tell == 1)
            {
                enc.EncodeBitLogp(silence, 15);
            }
            else
            {
                silence = false;
            }

            if (silence)
            {
                if (vbrRate > 0)
                {
                    effectiveBytes = nbCompressedBytes = Math.Min(nbCompressedBytes, nbFilledBytes + 2);
                    totalBits = nbCompressedBytes * 8;
                    nbAvailableBytes = 2;
                    enc.Shrink((uint)nbCompressedBytes);
                }

                tell = nbCompressedBytes * 8;
                enc.AddBitsTotal(tell - enc.Tell());
            }

            var ch = 0;
            do
            {
                var needClip = Clip && sampleMax > 65536f;
                Preemphasis(pcm + ch, input + (ch * (n + overlap)) + overlap, n, cc, Upsample, mode.Preemph, ref _preemphMemE[ch], needClip);
                Buffer.MemoryCopy(prefilterMem + ((1 + ch) * MaxPeriod) - overlap, input + (ch * (n + overlap)), overlap * sizeof(float), overlap * sizeof(float));
            }
            while (++ch < cc);

            var toneFreq = ToneDetect(input, cc, n + overlap, out var toneishness, mode.Fs);
            var isTransient = 0;
            var shortBlocks = 0;
            var tfChan = 0;
            var weakTransient = false;
            if (Complexity >= 1 && !Lfe)
            {
                var allowWeakTransients = hybrid && effectiveBytes < 15 && SilkSignalType != 2;
                fixed (float* tmp = _transientTmp)
                {
                    isTransient = TransientAnalysis(input, n + overlap, cc, tmp, out tfEstimate, ref tfChan, allowWeakTransients, out weakTransient, toneFreq, toneishness);
                }
            }

            toneishness = CMin(toneishness, 1f - tfEstimate);
            var pitchIndex = MinPeriod;
            float gain1;
            var prefilterTapset = _tapsetDecision;
            var pitchChange = false;
            bool pfOn;
            {
                var enabled = ((Lfe && nbAvailableBytes > 3) || nbAvailableBytes > 12 * c) && !hybrid && !silence && tell + 16 <= totalBits && !DisablePf;
                pfOn = RunPrefilter(input, cc, n, prefilterTapset, out pitchIndex, out gain1, out var qg, enabled, Complexity, tfEstimate, nbAvailableBytes, toneFreq, toneishness);
                if ((gain1 > .4f || _prefilterGain > .4f) && (!_analysis.Valid || _analysis.Tonality > .3)
                    && (pitchIndex > 1.26 * _prefilterPeriod || pitchIndex < .79 * _prefilterPeriod))
                {
                    pitchChange = true;
                }

                if (!pfOn)
                {
                    if (!hybrid && tell + 16 <= totalBits)
                    {
                        enc.EncodeBitLogp(false, 1);
                    }
                }
                else
                {
                    enc.EncodeBitLogp(true, 1);
                    pitchIndex += 1;
                    var octave = RangeCoder.Ilog((uint)pitchIndex) - 5;
                    enc.EncodeUInt((uint)octave, 6);
                    enc.EncodeBits((uint)(pitchIndex - (16 << octave)), 4 + octave);
                    pitchIndex -= 1;
                    enc.EncodeBits((uint)qg, 3);
                    enc.EncodeIcdf(prefilterTapset, CeltCommon.TapsetIcdf, 2);
                }
            }

            var transientGotDisabled = false;
            if (lm > 0 && enc.Tell() + 3 <= totalBits)
            {
                if (isTransient != 0)
                {
                    shortBlocks = m;
                }
            }
            else
            {
                isTransient = 0;
                transientGotDisabled = true;
            }

            var bandLogE = _bandLogE;
            var bandLogE2 = _bandLogE2;
            var secondMdct = shortBlocks != 0 && Complexity >= 8;
            if (secondMdct)
            {
                ComputeMdcts(0, input, freq, c, cc, lm, Upsample);
                Bands.ComputeBandEnergies(mode, freq, bandE, effEnd, c, lm);
                CeltEnergy.Amp2Log2(mode, effEnd, end, _bandE, bandLogE2, c);
                for (var cc2 = 0; cc2 < c; cc2++)
                {
                    for (var i = 0; i < end; i++)
                    {
                        bandLogE2[(nbEBands * cc2) + i] += .5f * lm;
                    }
                }
            }

            ComputeMdcts(shortBlocks, input, freq, c, cc, lm, Upsample);
            if (cc == 2 && c == 1)
            {
                tfChan = 0;
            }

            Bands.ComputeBandEnergies(mode, freq, bandE, effEnd, c, lm);
            if (Lfe)
            {
                for (var i = 2; i < end; i++)
                {
                    bandE[i] = CMin(bandE[i], 1e-4f * bandE[0]);
                    bandE[i] = CMax(bandE[i], Epsilon);
                }
            }

            CeltEnergy.Amp2Log2(mode, effEnd, end, _bandE, bandLogE, c);
            Array.Clear(_surroundDynalloc, 0, end);
            float temporalVbr = 0;
            if (!Lfe)
            {
                var follow = -10.0f;
                float frameAvg = 0;
                var offset = shortBlocks != 0 ? .5f * lm : 0;
                for (var i = start; i < end; i++)
                {
                    follow = CMax(follow - 1.0f, bandLogE[i] - offset);
                    if (c == 2)
                    {
                        follow = CMax(follow, bandLogE[i + nbEBands] - offset);
                    }

                    frameAvg += follow;
                }

                frameAvg /= end - start;
                temporalVbr = frameAvg - _specAvg;
                temporalVbr = CMin(3f, CMax(-1.5f, temporalVbr));
                _specAvg += .02f * temporalVbr;
            }

            if (!secondMdct)
            {
                Array.Copy(bandLogE, bandLogE2, c * nbEBands);
            }

            if (lm > 0 && enc.Tell() + 3 <= totalBits && isTransient == 0 && Complexity >= 5 && !Lfe && !hybrid)
            {
                if (PatchTransientDecision(bandLogE, _oldBandE, nbEBands, start, end, c))
                {
                    isTransient = 1;
                    shortBlocks = m;
                    ComputeMdcts(shortBlocks, input, freq, c, cc, lm, Upsample);
                    Bands.ComputeBandEnergies(mode, freq, bandE, effEnd, c, lm);
                    CeltEnergy.Amp2Log2(mode, effEnd, end, _bandE, bandLogE, c);
                    for (var cc2 = 0; cc2 < c; cc2++)
                    {
                        for (var i = 0; i < end; i++)
                        {
                            bandLogE2[(nbEBands * cc2) + i] += .5f * lm;
                        }
                    }

                    tfEstimate = .2f;
                }
            }

            if (lm > 0 && enc.Tell() + 3 <= totalBits)
            {
                enc.EncodeBitLogp(isTransient != 0, 3);
            }

            Bands.NormaliseBands(mode, freq, x, bandE, effEnd, c, m);
            var enableTfAnalysis = effectiveBytes >= 15 * c && !hybrid && Complexity >= 2 && !Lfe && toneishness < .98f;
            var offsets = _offsets;
            var importance = _importance;
            var maxDepth = DynallocAnalysis(bandLogE, bandLogE2, _oldBandE, nbEBands, start, end, c, offsets, LsbDepth, mode.LogN, isTransient, Vbr,
                ConstrainedVbr, eBands, lm, effectiveBytes, out var totBoost, Lfe, _surroundDynalloc, importance, _spreadWeight, toneFreq, toneishness);
            int tfSelect;
            if (enableTfAnalysis)
            {
                var lambda = Math.Max(80, (20480 / effectiveBytes) + 2);
                tfSelect = TfAnalysis(effEnd, isTransient, _tfRes, lambda, x, n, lm, tfEstimate, tfChan, importance);
                for (var i = effEnd; i < end; i++)
                {
                    tfRes[i] = tfRes[effEnd - 1];
                }
            }
            else if (hybrid && weakTransient)
            {
                for (var i = 0; i < end; i++)
                {
                    tfRes[i] = 1;
                }

                tfSelect = 0;
            }
            else if (hybrid && effectiveBytes < 15 && SilkSignalType != 2)
            {
                for (var i = 0; i < end; i++)
                {
                    tfRes[i] = 0;
                }

                tfSelect = isTransient;
            }
            else
            {
                for (var i = 0; i < end; i++)
                {
                    tfRes[i] = isTransient;
                }

                tfSelect = 0;
            }

            var error = _error;
            ch = 0;
            do
            {
                for (var i = start; i < end; i++)
                {
                    if (MathF.Abs(bandLogE[i + (ch * nbEBands)] - _oldBandE[i + (ch * nbEBands)]) < 2f)
                    {
                        bandLogE[i + (ch * nbEBands)] -= 0.25f * _energyError[i + (ch * nbEBands)];
                    }
                }
            }
            while (++ch < c);
            CeltEnergy.QuantCoarseEnergy(mode, start, end, effEnd, bandLogE, _oldBandE, (uint)totalBits, error, enc, c, lm, nbAvailableBytes, ForceIntra,
                ref _delayedIntra, Complexity >= 4, LossRate, Lfe, _energyScratch);
            TfEncode(start, end, isTransient, _tfRes, lm, tfSelect, enc);
            if (enc.Tell() + 4 <= totalBits)
            {
                if (Lfe)
                {
                    _tapsetDecision = 0;
                    _spreadDecision = Vq.SpreadNormal;
                }
                else if (hybrid)
                {
                    _spreadDecision = Complexity == 0 ? Vq.SpreadNone : isTransient != 0 ? Vq.SpreadNormal : Vq.SpreadAggressive;
                }
                else if (shortBlocks != 0 || Complexity < 3 || nbAvailableBytes < 10 * c)
                {
                    _spreadDecision = Complexity == 0 ? Vq.SpreadNone : Vq.SpreadNormal;
                }
                else
                {
                    _spreadDecision = Bands.SpreadingDecision(mode, x, ref _tonalAverage, _spreadDecision, ref _hfAverage, ref _tapsetDecision,
                        pfOn && shortBlocks == 0, effEnd, c, m, spreadWeight);
                }

                enc.EncodeIcdf(_spreadDecision, CeltCommon.SpreadIcdf, 5);
            }
            else
            {
                _spreadDecision = Vq.SpreadNormal;
            }

            if (Lfe)
            {
                offsets[0] = Math.Min(8, effectiveBytes / 3);
            }

            var cap = _cap;
            CeltCommon.InitCaps(mode, cap, lm, c);
            var dynallocLogp = 6;
            totalBits <<= BitRes;
            var totalBoost = 0;
            tell = (int)enc.TellFrac();
            for (var i = start; i < end; i++)
            {
                var width = (c * (eBands[i + 1] - eBands[i])) << lm;
                var quanta = Math.Min(width << BitRes, Math.Max(6 << BitRes, width));
                var dynallocLoopLogp = dynallocLogp;
                var boost = 0;
                int j;
                for (j = 0; tell + (dynallocLoopLogp << BitRes) < totalBits - totalBoost && boost < cap[i]; j++)
                {
                    var flag = j < offsets[i];
                    enc.EncodeBitLogp(flag, dynallocLoopLogp);
                    tell = (int)enc.TellFrac();
                    if (!flag)
                    {
                        break;
                    }

                    boost += quanta;
                    totalBoost += quanta;
                    dynallocLoopLogp = 1;
                }

                if (j != 0)
                {
                    dynallocLogp = Math.Max(2, dynallocLogp - 1);
                }

                offsets[i] = boost;
            }

            var dualStereo = 0;
            if (c == 2)
            {
                if (lm != 0)
                {
                    dualStereo = StereoAnalysis(x, lm, n) ? 1 : 0;
                }

                _intensity = Bands.HysteresisDecision(equivRate / 1000, IntensityThresholds, IntensityHysteresis, 21, _intensity);
                _intensity = Math.Min(end, Math.Max(start, _intensity));
            }

            var allocTrim = 5;
            if (tell + (6 << BitRes) <= totalBits - totalBoost)
            {
                if (start > 0 || Lfe)
                {
                    _stereoSaving = 0;
                    allocTrim = 5;
                }
                else
                {
                    allocTrim = AllocTrimAnalysis(x, bandLogE, end, lm, c, n, ref _stereoSaving, tfEstimate, _intensity, 0, equivRate);
                }

                enc.EncodeIcdf(allocTrim, CeltCommon.TrimIcdf, 7);
                tell = (int)enc.TellFrac();
            }

            var minAllowed = ((tell + totalBoost + (1 << (BitRes + 3)) - 1) >> (BitRes + 3)) + 2;
            if (hybrid)
            {
                minAllowed = Math.Max(minAllowed, (tell0Frac + (37 << BitRes) + totalBoost + (1 << (BitRes + 3)) - 1) >> (BitRes + 3));
            }

            if (vbrRate > 0)
            {
                var lmDiff = mode.MaxLM - lm;
                nbCompressedBytes = Math.Min(nbCompressedBytes, packetSizeCap >> (3 - lm));
                var baseTarget = !hybrid ? vbrRate - (((40 * c) + 20) << BitRes) : Math.Max(0, vbrRate - (((9 * c) + 4) << BitRes));
                if (ConstrainedVbr)
                {
                    baseTarget += _vbrOffset >> lmDiff;
                }

                int target;
                if (!hybrid)
                {
                    target = ComputeVbr(baseTarget, lm, equivRate, _lastCodedBands, c, _intensity, ConstrainedVbr, _stereoSaving, totBoost, tfEstimate,
                        pitchChange, maxDepth, Lfe, temporalVbr);
                }
                else
                {
                    target = baseTarget;
                    if (SilkOffset < 100)
                    {
                        target += 12 << BitRes >> (3 - lm);
                    }

                    if (SilkOffset > 100)
                    {
                        target -= 18 << BitRes >> (3 - lm);
                    }

                    target += (int)((tfEstimate - .25f) * (50 << BitRes));
                    if (tfEstimate > .7f)
                    {
                        target = Math.Max(target, 50 << BitRes);
                    }
                }

                target += tell;
                nbAvailableBytes = (target + (1 << (BitRes + 2))) >> (BitRes + 3);
                nbAvailableBytes = Math.Max(minAllowed, nbAvailableBytes);
                nbAvailableBytes = Math.Min(nbCompressedBytes, nbAvailableBytes);
                var delta = target - vbrRate;
                target = nbAvailableBytes << (BitRes + 3);
                if (silence)
                {
                    nbAvailableBytes = 2;
                    target = 2 * 8 << BitRes;
                    delta = 0;
                }

                float alpha;
                if (_vbrCount < 970)
                {
                    _vbrCount++;
                    alpha = 1f / (_vbrCount + 20);
                }
                else
                {
                    alpha = .001f;
                }

                if (ConstrainedVbr)
                {
                    _vbrReservoir += target - vbrRate;
                }

                if (ConstrainedVbr)
                {
                    _vbrDrift += (int)(alpha * ((delta * (1 << lmDiff)) - _vbrOffset - _vbrDrift));
                    _vbrOffset = -_vbrDrift;
                }

                if (ConstrainedVbr && _vbrReservoir < 0)
                {
                    var adjust = -_vbrReservoir / (8 << BitRes);
                    nbAvailableBytes += silence ? 0 : adjust;
                    _vbrReservoir = 0;
                }

                nbCompressedBytes = Math.Min(nbCompressedBytes, nbAvailableBytes);
                enc.Shrink((uint)nbCompressedBytes);
            }

            var bits = ((nbCompressedBytes * 8) << BitRes) - (int)enc.TellFrac() - 1;
            var antiCollapseRsv = isTransient != 0 && lm >= 2 && bits >= (lm + 2) << BitRes ? 1 << BitRes : 0;
            bits -= antiCollapseRsv;
            var signalBandwidth = end - 1;
            if (_analysis.Valid)
            {
                int minBandwidth;
                if (equivRate < 32000 * c)
                {
                    minBandwidth = 13;
                }
                else if (equivRate < 48000 * c)
                {
                    minBandwidth = 16;
                }
                else if (equivRate < 60000 * c)
                {
                    minBandwidth = 18;
                }
                else if (equivRate < 80000 * c)
                {
                    minBandwidth = 19;
                }
                else
                {
                    minBandwidth = 20;
                }

                signalBandwidth = Math.Max(_analysis.Bandwidth, minBandwidth);
            }

            if (Lfe)
            {
                signalBandwidth = 1;
            }

            var codedBands = CeltRate.ComputeAllocation(mode, start, end, offsets, cap, allocTrim, ref _intensity, ref dualStereo, bits, out var balance, _pulses,
                _fineQuant, _finePriority, c, lm, enc, true, _lastCodedBands, signalBandwidth);
            _lastCodedBands = _lastCodedBands != 0 ? Math.Min(_lastCodedBands + 1, Math.Max(_lastCodedBands - 1, codedBands)) : codedBands;
            CeltEnergy.QuantFineEnergy(mode, start, end, _oldBandE, error, null, _fineQuant, enc, c);
            Array.Clear(_energyError, 0, nbEBands * cc);
            Bands.QuantAllBands(true, mode, start, end, x, c == 2 ? x + n : null, collapseMasks, bandE, pulses, shortBlocks != 0, _spreadDecision,
                dualStereo != 0, _intensity, tfRes, (nbCompressedBytes * (8 << BitRes)) - antiCollapseRsv, balance, enc, lm, codedBands, ref _rng,
                Complexity, DisableInv);
            if (antiCollapseRsv > 0)
            {
                var antiCollapseOn = _consecTransient < 2;
                enc.EncodeBits(antiCollapseOn ? 1u : 0u, 1);
            }

            CeltEnergy.QuantEnergyFinalise(mode, start, end, _oldBandE, error, _fineQuant, _finePriority, (nbCompressedBytes * 8) - enc.Tell(), enc, c);
            ch = 0;
            do
            {
                for (var i = start; i < end; i++)
                {
                    _energyError[i + (ch * nbEBands)] = CMax(-0.5f, CMin(0.5f, error[i + (ch * nbEBands)]));
                }
            }
            while (++ch < c);
            if (silence)
            {
                for (var i = 0; i < c * nbEBands; i++)
                {
                    _oldBandE[i] = -28f;
                }
            }

            _prefilterPeriod = pitchIndex;
            _prefilterGain = gain1;
            _prefilterTapset = prefilterTapset;
            if (cc == 2 && c == 1)
            {
                Array.Copy(_oldBandE, 0, _oldBandE, nbEBands, nbEBands);
            }

            if (isTransient == 0)
            {
                Array.Copy(_oldLogE, _oldLogE2, cc * nbEBands);
                Array.Copy(_oldBandE, _oldLogE, cc * nbEBands);
            }
            else
            {
                for (var i = 0; i < cc * nbEBands; i++)
                {
                    _oldLogE[i] = CMin(_oldLogE[i], _oldBandE[i]);
                }
            }

            ch = 0;
            do
            {
                for (var i = 0; i < start; i++)
                {
                    _oldBandE[(ch * nbEBands) + i] = 0;
                    _oldLogE[(ch * nbEBands) + i] = _oldLogE2[(ch * nbEBands) + i] = -28f;
                }

                for (var i = end; i < nbEBands; i++)
                {
                    _oldBandE[(ch * nbEBands) + i] = 0;
                    _oldLogE[(ch * nbEBands) + i] = _oldLogE2[(ch * nbEBands) + i] = -28f;
                }
            }
            while (++ch < cc);
            if (isTransient != 0 || transientGotDisabled)
            {
                _consecTransient++;
            }
            else
            {
                _consecTransient = 0;
            }

            _rng = enc.Range;
            enc.Done();
            return enc.Error != 0 ? OpusError.InternalError : nbCompressedBytes;
        }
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
}
