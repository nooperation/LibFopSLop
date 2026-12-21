// Port of libopus 1.6.1 src/analysis.c and src/mlp.c (float build) (see docs/opus-upstream.md).
// Copyright (c) 2011 Xiph.Org Foundation. Written by Jean-Marc Valin.
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE-Opus.txt)

namespace LibFopSLop.Opus;

/// <summary>TonalityAnalysisState: speech/music, bandwidth and tonality estimation feeding the encoder decisions.</summary>
internal sealed unsafe class TonalityAnalysis
{
    private const int NbFrames = 8;
    private const int NbTBands = 18;
    private const int AnalysisBufSize = 720;
    private const int AnalysisCountMax = 10000;
    private const int DetectSize = 100;
    private const int NbTonalSkipBands = 9;
    private const int TransitionPenalty = 10;
    private const float LeakageOffset = 2.5f;
    private const float LeakageSlope = 2f;
    private const int MaxNeurons = 32;
    private const float WeightsScale = 1f / 128;
    private const double MPi = 3.141592653; // analysis.c's fallback M_PI (MSVC does not define it)

    private readonly int _fs;
    private readonly float[] _angle = new float[240];
    private readonly float[] _dAngle = new float[240];
    private readonly float[] _d2Angle = new float[240];
    private readonly float[] _inmem = new float[AnalysisBufSize];
    private int _memFill;
    private readonly float[] _prevBandTonality = new float[NbTBands];
    private float _prevTonality;
    private int _prevBandwidth;
    private readonly float[] _e = new float[NbFrames * NbTBands];
    private readonly float[] _logE = new float[NbFrames * NbTBands];
    private readonly float[] _lowE = new float[NbTBands];
    private readonly float[] _highE = new float[NbTBands];
    private readonly float[] _meanE = new float[NbTBands + 1];
    private readonly float[] _mem = new float[32];
    private readonly float[] _cmean = new float[8];
    private readonly float[] _std = new float[9];
    private float _etracker;
    private float _lowECount;
    private int _eCount;
    private int _count;
    private int _analysisOffset;
    private int _writePos;
    private int _readPos;
    private int _readSubframe;
    private float _hpEnerAccum;
    private bool _initialized;
    private readonly float[] _rnnState = new float[MaxNeurons];
    private readonly float[] _downmixState = new float[3];
    private readonly AnalysisInfo[] _info = new AnalysisInfo[DetectSize];

    // Scratch.
    private readonly float[] _fftIn = new float[960];
    private readonly float[] _fftOut = new float[960];
    private readonly float[] _tmp = new float[1440];
    private readonly float[] _tmp3x = new float[1440];

    public TonalityAnalysis(int fs)
    {
        _fs = fs;
        for (var i = 0; i < DetectSize; i++)
        {
            _info[i] = new AnalysisInfo();
        }

        Reset();
    }

    public bool Initialized => _initialized;

    public int ReadPos
    {
        get => _readPos;
        set => _readPos = value;
    }

    public int ReadSubframe
    {
        get => _readSubframe;
        set => _readSubframe = value;
    }

    private static float Max(float a, float b) => a > b ? a : b;

    private static float Min(float a, float b) => a < b ? a : b;

    /// <summary>tonality_analysis_reset.</summary>
    public void Reset()
    {
        Array.Clear(_angle);
        Array.Clear(_dAngle);
        Array.Clear(_d2Angle);
        Array.Clear(_inmem);
        _memFill = 0;
        Array.Clear(_prevBandTonality);
        _prevTonality = 0;
        _prevBandwidth = 0;
        Array.Clear(_e);
        Array.Clear(_logE);
        Array.Clear(_lowE);
        Array.Clear(_highE);
        Array.Clear(_meanE);
        Array.Clear(_mem);
        Array.Clear(_cmean);
        Array.Clear(_std);
        _etracker = 0;
        _lowECount = 0;
        _eCount = 0;
        _count = 0;
        _analysisOffset = 0;
        _writePos = 0;
        _readPos = 0;
        _readSubframe = 0;
        _hpEnerAccum = 0;
        _initialized = false;
        Array.Clear(_rnnState);
        Array.Clear(_downmixState);
        foreach (var info in _info)
        {
            info.Clear();
        }
    }

    /// <summary>tonality_get_info.</summary>
    public void GetInfo(AnalysisInfo infoOut, int len)
    {
        var pos = _readPos;
        var currLookahead = _writePos - _readPos;
        if (currLookahead < 0)
        {
            currLookahead += DetectSize;
        }

        _readSubframe += len / (_fs / 400);
        while (_readSubframe >= 8)
        {
            _readSubframe -= 8;
            _readPos++;
        }

        if (_readPos >= DetectSize)
        {
            _readPos -= DetectSize;
        }

        if (len > _fs / 50 && pos != _writePos)
        {
            pos++;
            if (pos == DetectSize)
            {
                pos = 0;
            }
        }

        if (pos == _writePos)
        {
            pos--;
        }

        if (pos < 0)
        {
            pos = DetectSize - 1;
        }

        var pos0 = pos;
        infoOut.CopyFrom(_info[pos]);
        if (!infoOut.Valid)
        {
            return;
        }

        float tonalityMax, tonalityAvg;
        tonalityMax = tonalityAvg = infoOut.Tonality;
        var tonalityCount = 1;
        var bandwidthSpan = 6;
        int i;
        for (i = 0; i < 3; i++)
        {
            pos++;
            if (pos == DetectSize)
            {
                pos = 0;
            }

            if (pos == _writePos)
            {
                break;
            }

            tonalityMax = Max(tonalityMax, _info[pos].Tonality);
            tonalityAvg += _info[pos].Tonality;
            tonalityCount++;
            infoOut.Bandwidth = Math.Max(infoOut.Bandwidth, _info[pos].Bandwidth);
            bandwidthSpan--;
        }

        pos = pos0;
        for (i = 0; i < bandwidthSpan; i++)
        {
            pos--;
            if (pos < 0)
            {
                pos = DetectSize - 1;
            }

            if (pos == _writePos)
            {
                break;
            }

            infoOut.Bandwidth = Math.Max(infoOut.Bandwidth, _info[pos].Bandwidth);
        }

        infoOut.Tonality = Max(tonalityAvg / tonalityCount, tonalityMax - .2f);

        int mpos, vpos;
        mpos = vpos = pos0;
        if (currLookahead > 15)
        {
            mpos += 5;
            if (mpos >= DetectSize)
            {
                mpos -= DetectSize;
            }

            vpos += 1;
            if (vpos >= DetectSize)
            {
                vpos -= DetectSize;
            }
        }

        var probMin = 1f;
        var probMax = 0f;
        var vadProb = _info[vpos].ActivityProbability;
        var probCount = Max(.1f, vadProb);
        var probAvg = Max(.1f, vadProb) * _info[mpos].MusicProb;
        while (true)
        {
            mpos++;
            if (mpos == DetectSize)
            {
                mpos = 0;
            }

            if (mpos == _writePos)
            {
                break;
            }

            vpos++;
            if (vpos == DetectSize)
            {
                vpos = 0;
            }

            if (vpos == _writePos)
            {
                break;
            }

            var posVad = _info[vpos].ActivityProbability;
            probMin = Min((probAvg - (TransitionPenalty * (vadProb - posVad))) / probCount, probMin);
            probMax = Max((probAvg + (TransitionPenalty * (vadProb - posVad))) / probCount, probMax);
            probCount += Max(.1f, posVad);
            probAvg += Max(.1f, posVad) * _info[mpos].MusicProb;
        }

        infoOut.MusicProb = probAvg / probCount;
        probMin = Min(probAvg / probCount, probMin);
        probMax = Max(probAvg / probCount, probMax);
        probMin = Max(probMin, 0f);
        probMax = Min(probMax, 1f);

        if (currLookahead < 10)
        {
            var pmin = probMin;
            var pmax = probMax;
            pos = pos0;
            for (i = 0; i < Math.Min(_count - 1, 15); i++)
            {
                pos--;
                if (pos < 0)
                {
                    pos = DetectSize - 1;
                }

                pmin = Min(pmin, _info[pos].MusicProb);
                pmax = Max(pmax, _info[pos].MusicProb);
            }

            pmin = Max(0f, pmin - (.1f * vadProb));
            pmax = Min(1f, pmax + (.1f * vadProb));
            probMin += (1f - (.1f * currLookahead)) * (pmin - probMin);
            probMax += (1f - (.1f * currLookahead)) * (pmax - probMax);
        }

        infoOut.MusicProbMin = probMin;
        infoOut.MusicProbMax = probMax;
    }

    /// <summary>
    /// run_analysis. Exactly one of <paramref name="pcm16"/> (opus_encode, downmix_int) or <paramref name="pcmFloat"/>
    /// (opus_encode_float, downmix_float) is non-null; both hold interleaved <paramref name="channels"/>-channel audio.
    /// </summary>
    public void Run(CeltMode celtMode, short* pcm16, float* pcmFloat, int analysisFrameSize, int frameSize, int c1, int c2, int channels, int lsbDepth,
        AnalysisInfo analysisInfo)
    {
        analysisFrameSize -= analysisFrameSize & 1;
        if (pcm16 != null || pcmFloat != null)
        {
            analysisFrameSize = Math.Min((DetectSize - 5) * _fs / 50, analysisFrameSize);
            var pcmLen = analysisFrameSize - _analysisOffset;
            var offset = _analysisOffset;
            while (pcmLen > 0)
            {
                Analyze(celtMode, pcm16, pcmFloat, Math.Min(_fs / 50, pcmLen), offset, c1, c2, channels, lsbDepth);
                offset += _fs / 50;
                pcmLen -= _fs / 50;
            }

            _analysisOffset = analysisFrameSize;
            _analysisOffset -= frameSize;
        }

        GetInfo(analysisInfo, frameSize);
    }

    private static void Downmix(short* x16, float* xf, float* y, int subframe, int offset, int c1, int c2, int c)
    {
        int j;
        if (x16 != null)
        {
            for (j = 0; j < subframe; j++)
            {
                y[j] = x16[((j + offset) * c) + c1];
            }

            if (c2 > -1)
            {
                for (j = 0; j < subframe; j++)
                {
                    y[j] += x16[((j + offset) * c) + c2];
                }
            }
            else if (c2 == -2)
            {
                for (var ch = 1; ch < c; ch++)
                {
                    for (j = 0; j < subframe; j++)
                    {
                        y[j] += x16[((j + offset) * c) + ch];
                    }
                }
            }

            return;
        }

        for (j = 0; j < subframe; j++)
        {
            y[j] = xf[((j + offset) * c) + c1] * 32768f;
        }

        if (c2 > -1)
        {
            for (j = 0; j < subframe; j++)
            {
                y[j] += xf[((j + offset) * c) + c2] * 32768f;
            }
        }
        else if (c2 == -2)
        {
            for (var ch = 1; ch < c; ch++)
            {
                for (j = 0; j < subframe; j++)
                {
                    y[j] += xf[((j + offset) * c) + ch] * 32768f;
                }
            }
        }

        for (j = 0; j < subframe; j++)
        {
            if (y[j] < -65536f)
            {
                y[j] = -65536f;
            }

            if (y[j] > 65536f)
            {
                y[j] = 65536f;
            }

            if (float.IsNaN(y[j]))
            {
                y[j] = 0;
            }
        }
    }

    private static float ResamplerDown2Hp(float* s, float* output, float* input, int inLen)
    {
        var len2 = inLen / 2;
        float hpEner = 0;
        for (var k = 0; k < len2; k++)
        {
            var in32 = input[2 * k];
            var y = in32 - s[0];
            var x = 0.6074371f * y;
            var out32 = s[0] + x;
            s[0] = in32 + x;
            var out32Hp = out32;
            in32 = input[(2 * k) + 1];
            y = in32 - s[1];
            x = 0.15063f * y;
            out32 += s[1];
            out32 += x;
            s[1] = in32 + x;
            y = -in32 - s[2];
            x = 0.15063f * y;
            out32Hp += s[2];
            out32Hp += x;
            s[2] = -in32 + x;
            hpEner += out32Hp * out32Hp;
            output[k] = .5f * out32;
        }

        return hpEner;
    }

    private float DownmixAndResample(short* x16, float* xf, float* y, int subframe, int offset, int c1, int c2, int c)
    {
        float ret = 0;
        if (subframe == 0)
        {
            return 0;
        }

        if (_fs == 48000)
        {
            subframe *= 2;
            offset *= 2;
        }
        else if (_fs == 16000)
        {
            subframe = subframe * 2 / 3;
            offset = offset * 2 / 3;
        }

        fixed (float* tmp = _tmp)
        fixed (float* s = _downmixState)
        {
            Downmix(x16, xf, tmp, subframe, offset, c1, c2, c);
            if ((c2 == -2 && c == 2) || c2 > -1)
            {
                for (var j = 0; j < subframe; j++)
                {
                    tmp[j] = .5f * tmp[j];
                }
            }

            if (_fs == 48000)
            {
                ret = ResamplerDown2Hp(s, y, tmp, subframe);
            }
            else if (_fs == 24000)
            {
                Buffer.MemoryCopy(tmp, y, subframe * sizeof(float), subframe * sizeof(float));
            }
            else if (_fs == 16000)
            {
                fixed (float* tmp3x = _tmp3x)
                {
                    for (var j = 0; j < subframe; j++)
                    {
                        tmp3x[3 * j] = tmp[j];
                        tmp3x[(3 * j) + 1] = tmp[j];
                        tmp3x[(3 * j) + 2] = tmp[j];
                    }

                    ResamplerDown2Hp(s, y, tmp3x, 3 * subframe);
                }
            }
        }

        ret *= 1f / 32768 / 32768;
        return ret;
    }

    private void Analyze(CeltMode celtMode, short* x16, float* xf, int len, int offset, int c1, int c2, int c, int lsbDepth)
    {
        const int n = 480, n2 = 240;
        const float pi4 = (float)(MPi * MPi * MPi * MPi);
        const float scale = 1f / 32768 / 32768;
        var bandTonality = stackalloc float[NbTBands];
        var logE = stackalloc float[NbTBands];
        var bfcc = stackalloc float[8];
        var features = stackalloc float[25];
        var frameProbs = stackalloc float[2];
        var isMasked = stackalloc bool[NbTBands + 1];
        var tonality = stackalloc float[240];
        var noisiness = stackalloc float[240];
        var tonality2 = stackalloc float[240];
        var midE = stackalloc float[8];
        var bandLog2 = stackalloc float[NbTBands + 1];
        var leakageFrom = stackalloc float[NbTBands + 1];
        var leakageTo = stackalloc float[NbTBands + 1];
        var layerOut = stackalloc float[MaxNeurons];
        var tbands = AnalysisTables.TBands;
        int i, b;
        float slope = 0;
        var bandwidth = 0;
        float maxE = 0;
        float specVariability = 0;

        if (!_initialized)
        {
            _memFill = 240;
            _initialized = true;
        }

        var alpha = 1f / Math.Min(10, 1 + _count);
        var alphaE = 1f / Math.Min(25, 1 + _count);
        var alphaE2 = 1f / Math.Min(100, 1 + _count);
        if (_count <= 1)
        {
            alphaE2 = 1;
        }

        if (_fs == 48000)
        {
            len /= 2;
            offset /= 2;
        }
        else if (_fs == 16000)
        {
            len = 3 * len / 2;
            offset = 3 * offset / 2;
        }

        var kfft = celtMode.Mdct.Kfft[0];
        fixed (float* inmem = _inmem)
        fixed (float* fin = _fftIn)
        fixed (float* fout = _fftOut)
        fixed (float* a = _angle)
        fixed (float* dA = _dAngle)
        fixed (float* d2A = _d2Angle)
        {
            _hpEnerAccum += DownmixAndResample(x16, xf, inmem + _memFill, Math.Min(len, AnalysisBufSize - _memFill), offset, c1, c2, c);
            if (_memFill + len < AnalysisBufSize)
            {
                _memFill += len;
                return;
            }

            var hpEner = _hpEnerAccum;
            var info = _info[_writePos++];
            if (_writePos >= DetectSize)
            {
                _writePos -= DetectSize;
            }

            var isSilence = IsDigitalSilence(inmem, AnalysisBufSize, lsbDepth);
            for (i = 0; i < n2; i++)
            {
                var w = AnalysisTables.AnalysisWindow[i];
                fin[2 * i] = w * inmem[i];
                fin[(2 * i) + 1] = w * inmem[n2 + i];
                fin[2 * (n - i - 1)] = w * inmem[n - i - 1];
                fin[(2 * (n - i - 1)) + 1] = w * inmem[n + n2 - i - 1];
            }

            Buffer.MemoryCopy(inmem + AnalysisBufSize - 240, inmem, 240 * sizeof(float), 240 * sizeof(float));
            var remaining = len - (AnalysisBufSize - _memFill);
            _hpEnerAccum = DownmixAndResample(x16, xf, inmem + 240, remaining, offset + AnalysisBufSize - _memFill, c1, c2, c);
            _memFill = 240 + remaining;
            if (isSilence)
            {
                var prevPos = _writePos - 2;
                if (prevPos < 0)
                {
                    prevPos += DetectSize;
                }

                info.CopyFrom(_info[prevPos]);
                return;
            }

            KissFft.Fft(kfft, fin, fout);
            if (float.IsNaN(fout[0]))
            {
                info.Valid = false;
                return;
            }

            for (i = 1; i < n2; i++)
            {
                var x1r = fout[2 * i] + fout[2 * (n - i)];
                var x1i = fout[(2 * i) + 1] - fout[(2 * (n - i)) + 1];
                var x2r = fout[(2 * i) + 1] + fout[(2 * (n - i)) + 1];
                var x2i = fout[2 * (n - i)] - fout[2 * i];

                var angle = (float)(.5f / MPi) * MathOps.FastAtan2(x1i, x1r);
                var dAngle = angle - a[i];
                var d2Angle = dAngle - dA[i];

                var angle2 = (float)(.5f / MPi) * MathOps.FastAtan2(x2i, x2r);
                var dAngle2 = angle2 - angle;
                var d2Angle2 = dAngle2 - dAngle;

                var mod1 = d2Angle - (float)(int)MathF.Round(d2Angle);
                noisiness[i] = MathF.Abs(mod1);
                mod1 *= mod1;
                mod1 *= mod1;

                var mod2 = d2Angle2 - (float)(int)MathF.Round(d2Angle2);
                noisiness[i] += MathF.Abs(mod2);
                mod2 *= mod2;
                mod2 *= mod2;

                var avgMod = .25f * (d2A[i] + mod1 + (2 * mod2));
                tonality[i] = (1f / (1f + (40f * 16f * pi4 * avgMod))) - .015f;
                tonality2[i] = (1f / (1f + (40f * 16f * pi4 * mod2))) - .015f;

                a[i] = angle2;
                dA[i] = dAngle2;
                d2A[i] = mod2;
            }

            for (i = 2; i < n2 - 1; i++)
            {
                var tt = Min(tonality2[i], Max(tonality2[i - 1], tonality2[i + 1]));
                tonality[i] = .9f * Max(tonality[i], tt - .1f);
            }

            float frameTonality = 0;
            float maxFrameTonality = 0;
            info.Activity = 0;
            float frameNoisiness = 0;
            float frameStationarity = 0;
            if (_count == 0)
            {
                for (b = 0; b < NbTBands; b++)
                {
                    _lowE[b] = 1e10f;
                    _highE[b] = -1e10f;
                }
            }

            float relativeE = 0;
            float frameLoudness = 0;
            {
                var x1r = 2 * fout[0];
                var x2r = 2 * fout[1];
                var e = (x1r * x1r) + (x2r * x2r);
                for (i = 1; i < 4; i++)
                {
                    var binE = (fout[2 * i] * fout[2 * i]) + (fout[2 * (n - i)] * fout[2 * (n - i)])
                               + (fout[(2 * i) + 1] * fout[(2 * i) + 1]) + (fout[(2 * (n - i)) + 1] * fout[(2 * (n - i)) + 1]);
                    e += binE;
                }

                e = scale * e;
                bandLog2[0] = .5f * 1.442695f * (float)Math.Log(e + 1e-10f);
            }

            for (b = 0; b < NbTBands; b++)
            {
                float e = 0, tE = 0, nE = 0;
                for (i = tbands[b]; i < tbands[b + 1]; i++)
                {
                    var binE = (fout[2 * i] * fout[2 * i]) + (fout[2 * (n - i)] * fout[2 * (n - i)])
                               + (fout[(2 * i) + 1] * fout[(2 * i) + 1]) + (fout[(2 * (n - i)) + 1] * fout[(2 * (n - i)) + 1]);
                    binE = scale * binE;
                    e += binE;
                    tE += binE * Max(0, tonality[i]);
                    nE += binE * 2f * (.5f - noisiness[i]);
                }

                if (!(e < 1e9f) || float.IsNaN(e))
                {
                    info.Valid = false;
                    return;
                }

                _e[(_eCount * NbTBands) + b] = e;
                frameNoisiness += nE / (1e-15f + e);
                frameLoudness += (float)Math.Sqrt(e + 1e-10f);
                logE[b] = (float)Math.Log(e + 1e-10f);
                bandLog2[b + 1] = .5f * 1.442695f * (float)Math.Log(e + 1e-10f);
                _logE[(_eCount * NbTBands) + b] = logE[b];
                if (_count == 0)
                {
                    _highE[b] = _lowE[b] = logE[b];
                }

                if (_highE[b] > _lowE[b] + 7.5)
                {
                    if (_highE[b] - logE[b] > logE[b] - _lowE[b])
                    {
                        _highE[b] -= .01f;
                    }
                    else
                    {
                        _lowE[b] += .01f;
                    }
                }

                if (logE[b] > _highE[b])
                {
                    _highE[b] = logE[b];
                    _lowE[b] = Max(_highE[b] - 15, _lowE[b]);
                }
                else if (logE[b] < _lowE[b])
                {
                    _lowE[b] = logE[b];
                    _highE[b] = Min(_lowE[b] + 15, _highE[b]);
                }

                relativeE += (logE[b] - _lowE[b]) / (1e-5f + (_highE[b] - _lowE[b]));

                float l1 = 0, l2 = 0;
                for (i = 0; i < NbFrames; i++)
                {
                    l1 += (float)Math.Sqrt(_e[(i * NbTBands) + b]);
                    l2 += _e[(i * NbTBands) + b];
                }

                var stationarity = Min(0.99f, l1 / (float)Math.Sqrt(1e-15 + (NbFrames * l2)));
                stationarity *= stationarity;
                stationarity *= stationarity;
                frameStationarity += stationarity;
                bandTonality[b] = Max(tE / (1e-15f + e), stationarity * _prevBandTonality[b]);
                frameTonality += bandTonality[b];
                if (b >= NbTBands - NbTonalSkipBands)
                {
                    frameTonality -= bandTonality[b - NbTBands + NbTonalSkipBands];
                }

                maxFrameTonality = Max(maxFrameTonality, (1f + (.03f * (b - NbTBands))) * frameTonality);
                slope += bandTonality[b] * (b - 8);
                _prevBandTonality[b] = bandTonality[b];
            }

            leakageFrom[0] = bandLog2[0];
            leakageTo[0] = bandLog2[0] - LeakageOffset;
            for (b = 1; b < NbTBands + 1; b++)
            {
                var leakSlope = LeakageSlope * (tbands[b] - tbands[b - 1]) / 4;
                leakageFrom[b] = Min(leakageFrom[b - 1] + leakSlope, bandLog2[b]);
                leakageTo[b] = Max(leakageTo[b - 1] - leakSlope, bandLog2[b] - LeakageOffset);
            }

            for (b = NbTBands - 2; b >= 0; b--)
            {
                var leakSlope = LeakageSlope * (tbands[b + 1] - tbands[b]) / 4;
                leakageFrom[b] = Min(leakageFrom[b + 1] + leakSlope, leakageFrom[b]);
                leakageTo[b] = Max(leakageTo[b + 1] - leakSlope, leakageTo[b]);
            }

            for (b = 0; b < NbTBands + 1; b++)
            {
                var boost = Max(0, leakageTo[b] - bandLog2[b]) + Max(0, bandLog2[b] - (leakageFrom[b] + LeakageOffset));
                info.LeakBoost[b] = (byte)Math.Min(255, (int)Math.Floor(.5 + (64f * boost)));
            }

            for (; b < AnalysisInfo.LeakBands; b++)
            {
                info.LeakBoost[b] = 0;
            }

            for (i = 0; i < NbFrames; i++)
            {
                var mindist = 1e15f;
                for (var j = 0; j < NbFrames; j++)
                {
                    float dist = 0;
                    for (var k = 0; k < NbTBands; k++)
                    {
                        var tmp = _logE[(i * NbTBands) + k] - _logE[(j * NbTBands) + k];
                        dist += tmp * tmp;
                    }

                    if (j != i)
                    {
                        mindist = Min(mindist, dist);
                    }
                }

                specVariability += mindist;
            }

            specVariability = (float)Math.Sqrt(specVariability / NbFrames / NbTBands);
            float bandwidthMask = 0;
            bandwidth = 0;
            maxE = 0;
            var noiseFloor = 5.7e-4f / (1 << Math.Max(0, lsbDepth - 8));
            noiseFloor *= noiseFloor;
            float belowMaxPitch = 0;
            float aboveMaxPitch = 0;
            for (b = 0; b < NbTBands; b++)
            {
                float e = 0;
                var bandStart = tbands[b];
                var bandEnd = tbands[b + 1];
                for (i = bandStart; i < bandEnd; i++)
                {
                    var binE = (fout[2 * i] * fout[2 * i]) + (fout[2 * (n - i)] * fout[2 * (n - i)])
                               + (fout[(2 * i) + 1] * fout[(2 * i) + 1]) + (fout[(2 * (n - i)) + 1] * fout[(2 * (n - i)) + 1]);
                    e += binE;
                }

                e = scale * e;
                maxE = Max(maxE, e);
                if (bandStart < 64)
                {
                    belowMaxPitch += e;
                }
                else
                {
                    aboveMaxPitch += e;
                }

                _meanE[b] = Max((1 - alphaE2) * _meanE[b], e);
                var em = Max(e, _meanE[b]);
                if (e * 1e9f > maxE && (em > 3 * noiseFloor * (bandEnd - bandStart) || e > noiseFloor * (bandEnd - bandStart)))
                {
                    bandwidth = b + 1;
                }

                isMasked[b] = e < (_prevBandwidth >= b + 1 ? .01f : .05f) * bandwidthMask;
                bandwidthMask = Max(.05f * bandwidthMask, e);
            }

            if (_fs == 48000)
            {
                var e = hpEner * (1f / (60 * 60));
                var noiseRatio = _prevBandwidth == 20 ? 10f : 30f;
                aboveMaxPitch += e;
                _meanE[b] = Max((1 - alphaE2) * _meanE[b], e);
                var em = Max(e, _meanE[b]);
                if (em > 3 * noiseRatio * noiseFloor * 160 || e > noiseRatio * noiseFloor * 160)
                {
                    bandwidth = 20;
                }

                isMasked[b] = e < (_prevBandwidth == 20 ? .01f : .05f) * bandwidthMask;
            }

            info.MaxPitchRatio = aboveMaxPitch > belowMaxPitch ? belowMaxPitch / aboveMaxPitch : 1;
            if (bandwidth == 20 && isMasked[NbTBands])
            {
                bandwidth -= 2;
            }
            else if (bandwidth > 0 && bandwidth <= NbTBands && isMasked[bandwidth - 1])
            {
                bandwidth--;
            }

            if (_count <= 2)
            {
                bandwidth = 20;
            }

            frameLoudness = 20 * (float)Math.Log10(frameLoudness);
            _etracker = Max(_etracker - .003f, frameLoudness);
            _lowECount *= 1 - alphaE;
            if (frameLoudness < _etracker - 30)
            {
                _lowECount += alphaE;
            }

            var dct = AnalysisTables.DctTable;
            for (i = 0; i < 8; i++)
            {
                float sum = 0;
                for (b = 0; b < 16; b++)
                {
                    sum += dct[(i * 16) + b] * logE[b];
                }

                bfcc[i] = sum;
            }

            for (i = 0; i < 8; i++)
            {
                float sum = 0;
                for (b = 0; b < 16; b++)
                {
                    sum += dct[(i * 16) + b] * .5f * (_highE[b] + _lowE[b]);
                }

                midE[i] = sum;
            }

            frameStationarity /= NbTBands;
            relativeE /= NbTBands;
            if (_count < 10)
            {
                relativeE = .5f;
            }

            frameNoisiness /= NbTBands;
            info.Activity = frameNoisiness + ((1 - frameNoisiness) * relativeE);
            frameTonality = maxFrameTonality / (NbTBands - NbTonalSkipBands);
            frameTonality = Max(frameTonality, _prevTonality * .8f);
            _prevTonality = frameTonality;

            slope /= 8 * 8;
            info.TonalitySlope = slope;
            _eCount = (_eCount + 1) % NbFrames;
            _count = Math.Min(_count + 1, AnalysisCountMax);
            info.Tonality = frameTonality;

            var mem = _mem;
            for (i = 0; i < 4; i++)
            {
                features[i] = (-0.12299f * (bfcc[i] + mem[i + 24])) + (0.49195f * (mem[i] + mem[i + 16])) + (0.69693f * mem[i + 8]) - (1.4349f * _cmean[i]);
            }

            for (i = 0; i < 4; i++)
            {
                _cmean[i] = ((1 - alpha) * _cmean[i]) + (alpha * bfcc[i]);
            }

            for (i = 0; i < 4; i++)
            {
                features[4 + i] = (0.63246f * (bfcc[i] - mem[i + 24])) + (0.31623f * (mem[i] - mem[i + 16]));
            }

            for (i = 0; i < 3; i++)
            {
                features[8 + i] = (0.53452f * (bfcc[i] + mem[i + 24])) - (0.26726f * (mem[i] + mem[i + 16])) - (0.53452f * mem[i + 8]);
            }

            if (_count > 5)
            {
                for (i = 0; i < 9; i++)
                {
                    _std[i] = ((1 - alpha) * _std[i]) + (alpha * features[i] * features[i]);
                }
            }

            for (i = 0; i < 4; i++)
            {
                features[i] = bfcc[i] - midE[i];
            }

            for (i = 0; i < 8; i++)
            {
                mem[i + 24] = mem[i + 16];
                mem[i + 16] = mem[i + 8];
                mem[i + 8] = mem[i];
                mem[i] = bfcc[i];
            }

            for (i = 0; i < 9; i++)
            {
                features[11 + i] = (float)Math.Sqrt(_std[i]) - AnalysisTables.StdFeatureBias[i];
            }

            features[18] = specVariability - 0.78f;
            features[20] = info.Tonality - 0.154723f;
            features[21] = info.Activity - 0.724643f;
            features[22] = frameStationarity - 0.743717f;
            features[23] = info.TonalitySlope + 0.069216f;
            features[24] = _lowECount - 0.067930f;

            fixed (float* rnn = _rnnState)
            {
                ComputeDense(AnalysisTables.Layer0Bias, AnalysisTables.Layer0Weights, 25, 32, false, layerOut, features);
                ComputeGru(AnalysisTables.Layer1Bias, AnalysisTables.Layer1Weights, AnalysisTables.Layer1RecurWeights, 32, 24, rnn, layerOut);
                ComputeDense(AnalysisTables.Layer2Bias, AnalysisTables.Layer2Weights, 24, 2, true, frameProbs, rnn);
            }

            info.ActivityProbability = frameProbs[1];
            info.MusicProb = frameProbs[0];
            info.Bandwidth = bandwidth;
            _prevBandwidth = bandwidth;
            info.Noisiness = frameNoisiness;
            info.Valid = true;
        }
    }

    private static bool IsDigitalSilence(float* pcm, int len, int lsbDepth)
    {
        float maxval = 0, minval = 0;
        for (var i = 0; i < len; i++)
        {
            maxval = maxval > pcm[i] ? maxval : pcm[i];
            minval = minval < pcm[i] ? minval : pcm[i];
        }

        var sampleMax = maxval > -minval ? maxval : -minval;
        return sampleMax <= (float)1 / (1 << lsbDepth);
    }

    // ------------------------------------------------------------------ mlp.c

    private static float TansigApprox(float x)
    {
        const float n0 = 952.52801514f;
        const float n1 = 96.39235687f;
        const float n2 = 0.60863042f;
        const float d0 = 952.72399902f;
        const float d1 = 413.36801147f;
        const float d2 = 11.88600922f;
        var x2 = x * x;
        var num = (((n2 * x2) + n1) * x2) + n0;
        var den = (((d2 * x2) + d1) * x2) + d0;
        num = num * x / den;
        return Max(-1f, Min(1f, num));
    }

    private static float SigmoidApprox(float x) => .5f + (.5f * TansigApprox(.5f * x));

    private static void GemmAccum(float* output, sbyte[] weights, int weightOffset, int rows, int cols, int colStride, float* x)
    {
        for (var i = 0; i < rows; i++)
        {
            for (var j = 0; j < cols; j++)
            {
                output[i] += weights[weightOffset + (j * colStride) + i] * x[j];
            }
        }
    }

    private static void ComputeDense(sbyte[] bias, sbyte[] weights, int nbInputs, int nbNeurons, bool sigmoid, float* output, float* input)
    {
        int i;
        for (i = 0; i < nbNeurons; i++)
        {
            output[i] = bias[i];
        }

        GemmAccum(output, weights, 0, nbNeurons, nbInputs, nbNeurons, input);
        for (i = 0; i < nbNeurons; i++)
        {
            output[i] *= WeightsScale;
        }

        for (i = 0; i < nbNeurons; i++)
        {
            output[i] = sigmoid ? SigmoidApprox(output[i]) : TansigApprox(output[i]);
        }
    }

    private static void ComputeGru(sbyte[] bias, sbyte[] inputWeights, sbyte[] recurrentWeights, int nbInputs, int nbNeurons, float* state, float* input)
    {
        var tmp = stackalloc float[MaxNeurons];
        var z = stackalloc float[MaxNeurons];
        var r = stackalloc float[MaxNeurons];
        var h = stackalloc float[MaxNeurons];
        var n = nbNeurons;
        var m = nbInputs;
        var stride = 3 * n;
        int i;
        for (i = 0; i < n; i++)
        {
            z[i] = bias[i];
        }

        GemmAccum(z, inputWeights, 0, n, m, stride, input);
        GemmAccum(z, recurrentWeights, 0, n, n, stride, state);
        for (i = 0; i < n; i++)
        {
            z[i] = SigmoidApprox(WeightsScale * z[i]);
        }

        for (i = 0; i < n; i++)
        {
            r[i] = bias[n + i];
        }

        GemmAccum(r, inputWeights, n, n, m, stride, input);
        GemmAccum(r, recurrentWeights, n, n, n, stride, state);
        for (i = 0; i < n; i++)
        {
            r[i] = SigmoidApprox(WeightsScale * r[i]);
        }

        for (i = 0; i < n; i++)
        {
            h[i] = bias[(2 * n) + i];
        }

        for (i = 0; i < n; i++)
        {
            tmp[i] = state[i] * r[i];
        }

        GemmAccum(h, inputWeights, 2 * n, n, m, stride, input);
        GemmAccum(h, recurrentWeights, 2 * n, n, n, stride, tmp);
        for (i = 0; i < n; i++)
        {
            h[i] = (z[i] * state[i]) + ((1 - z[i]) * TansigApprox(WeightsScale * h[i]));
        }

        for (i = 0; i < n; i++)
        {
            state[i] = h[i];
        }
    }
}
