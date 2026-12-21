// Port of libopus 1.6.1 src/opus_decoder.c and src/opus.c (float build; no DRED, DEEP_PLC, QEXT or extensions) (see docs/opus-upstream.md).
// Copyright (c) 2010 Xiph.Org Foundation, Skype Limited.
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE-Opus.txt)

namespace LibFopSLop.Opus;

/// <summary>Opus audio bandwidths (opus_defines.h).</summary>
public enum OpusBandwidth
{
    Narrowband = 1101,
    Mediumband = 1102,
    Wideband = 1103,
    Superwideband = 1104,
    Fullband = 1105,
}

/// <summary>An Opus decoder (RFC 6716) ported from libopus 1.6.1: SILK, CELT and hybrid frames, PLC and in-band FEC.</summary>
public sealed unsafe class OpusDecoder
{
    internal const int ModeSilkOnly = 1000;
    internal const int ModeHybrid = 1001;
    internal const int ModeCeltOnly = 1002;
    private const int MaxFrames = 48;

    private readonly CeltDecoder _celt;
    private readonly SilkDecoder _silk;
    private readonly SilkDecoder.Control _decControl = new();
    private readonly RangeCoder _dec = new();
    private readonly short[] _sizes = new short[MaxFrames];
    private readonly float[] _softclipMem = new float[2];
    private byte[] _packet = new byte[1500];
    private float[] _scratch = [];

    private int _streamChannels;
    private OpusBandwidth _bandwidth;
    private int _mode;
    private int _prevMode;
    private int _frameSize;
    private bool _prevRedundancy;

    public OpusDecoder(int sampleRate, int channels)
    {
        if ((sampleRate != 48000 && sampleRate != 24000 && sampleRate != 16000 && sampleRate != 12000 && sampleRate != 8000) || (channels != 1 && channels != 2))
        {
            throw new ArgumentOutOfRangeException(nameof(sampleRate), "Opus decodes at 8/12/16/24/48 kHz with 1 or 2 channels.");
        }

        SampleRate = sampleRate;
        Channels = channels;
        _streamChannels = channels;
        _decControl.ApiSampleRate = sampleRate;
        _decControl.ChannelsApi = channels;
        _silk = new SilkDecoder();
        _celt = new CeltDecoder(sampleRate, channels) { Signalling = false };
        _prevMode = 0;
        _frameSize = sampleRate / 400;
    }

    public int SampleRate { get; }
    public int Channels { get; }

    /// <summary>Output gain in Q8 dB (OPUS_SET_GAIN), -32768..32767.</summary>
    public int Gain { get; set; }

    public int Complexity { get; set; }

    /// <summary>The range coder final state of the last decoded packet (OPUS_GET_FINAL_RANGE), for conformance checks.</summary>
    public uint FinalRange { get; private set; }

    public int LastPacketDuration { get; private set; }

    public OpusBandwidth Bandwidth => _bandwidth;

    /// <summary>Pitch period of the last decoded frame at 48 kHz (OPUS_GET_PITCH).</summary>
    public int Pitch => _prevMode == ModeCeltOnly ? _celt.PostfilterPeriod : _decControl.PrevPitchLag;

    public bool PhaseInversionDisabled
    {
        get => _celt.DisableInv;
        set => _celt.DisableInv = value;
    }

    public void Reset()
    {
        _streamChannels = Channels;
        _bandwidth = 0;
        _mode = 0;
        _prevMode = 0;
        _frameSize = SampleRate / 400;
        _prevRedundancy = false;
        LastPacketDuration = 0;
        _softclipMem[0] = _softclipMem[1] = 0;
        FinalRange = 0;
        _celt.Reset();
        _silk.Reset();
    }

    /// <summary>
    /// Decodes one packet (null/empty = packet loss) into interleaved float PCM in [-1, 1]. frameSize is the capacity per channel; with
    /// fec the packet's in-band FEC data recovers the previous (lost) frame. Returns samples per channel or a negative <see cref="OpusError"/>.
    /// </summary>
    public int Decode(ReadOnlySpan<byte> packet, Span<float> pcm, int frameSize, bool fec = false)
    {
        if (frameSize <= 0 || pcm.Length < frameSize * Channels)
        {
            return OpusError.BadArg;
        }

        var len = CopyPacket(packet);
        fixed (float* output = pcm)
        {
            return DecodeNative(len == 0 ? null : _packet, 0, len, output, frameSize, fec, false);
        }
    }

    /// <summary>Decodes into interleaved 16-bit PCM (soft-clipped, as opus_decode).</summary>
    public int Decode(ReadOnlySpan<byte> packet, Span<short> pcm, int frameSize, bool fec = false)
    {
        if (frameSize <= 0)
        {
            return OpusError.BadArg;
        }

        var len = CopyPacket(packet);
        if (len > 0 && !fec)
        {
            var nbSamples = GetNbSamples(packet, SampleRate);
            if (nbSamples <= 0)
            {
                return OpusError.InvalidPacket;
            }

            frameSize = Math.Min(frameSize, nbSamples);
        }

        if (pcm.Length < frameSize * Channels)
        {
            return OpusError.BadArg;
        }

        if (_scratch.Length < frameSize * Channels)
        {
            _scratch = new float[frameSize * Channels];
        }

        int ret;
        fixed (float* output = _scratch)
        {
            ret = DecodeNative(len == 0 ? null : _packet, 0, len, output, frameSize, fec, true);
        }

        for (var i = 0; i < ret * Channels; i++)
        {
            pcm[i] = MathOps.Float2Int16(_scratch[i]);
        }

        return ret;
    }

    private int CopyPacket(ReadOnlySpan<byte> packet)
    {
        if (packet.Length > _packet.Length)
        {
            _packet = new byte[packet.Length];
        }

        packet.CopyTo(_packet);
        return packet.Length;
    }

    public static int GetMode(byte toc) => (toc & 0x80) != 0 ? ModeCeltOnly : (toc & 0x60) == 0x60 ? ModeHybrid : ModeSilkOnly;

    public static OpusBandwidth GetBandwidth(byte toc)
    {
        int bandwidth;
        if ((toc & 0x80) != 0)
        {
            bandwidth = (int)OpusBandwidth.Mediumband + ((toc >> 5) & 0x3);
            if (bandwidth == (int)OpusBandwidth.Mediumband)
            {
                bandwidth = (int)OpusBandwidth.Narrowband;
            }
        }
        else if ((toc & 0x60) == 0x60)
        {
            bandwidth = (toc & 0x10) != 0 ? (int)OpusBandwidth.Fullband : (int)OpusBandwidth.Superwideband;
        }
        else
        {
            bandwidth = (int)OpusBandwidth.Narrowband + ((toc >> 5) & 0x3);
        }

        return (OpusBandwidth)bandwidth;
    }

    public static int GetChannels(byte toc) => (toc & 0x4) != 0 ? 2 : 1;

    public static int GetSamplesPerFrame(byte toc, int fs)
    {
        int audiosize;
        if ((toc & 0x80) != 0)
        {
            audiosize = (toc >> 3) & 0x3;
            audiosize = (fs << audiosize) / 400;
        }
        else if ((toc & 0x60) == 0x60)
        {
            audiosize = (toc & 0x08) != 0 ? fs / 50 : fs / 100;
        }
        else
        {
            audiosize = (toc >> 3) & 0x3;
            audiosize = audiosize == 3 ? fs * 60 / 1000 : (fs << audiosize) / 100;
        }

        return audiosize;
    }

    public static int GetNbFrames(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < 1)
        {
            return OpusError.BadArg;
        }

        var count = packet[0] & 0x3;
        if (count == 0)
        {
            return 1;
        }

        if (count != 3)
        {
            return 2;
        }

        return packet.Length < 2 ? OpusError.InvalidPacket : packet[1] & 0x3F;
    }

    public static int GetNbSamples(ReadOnlySpan<byte> packet, int fs)
    {
        var count = GetNbFrames(packet);
        if (count < 0)
        {
            return count;
        }

        var samples = count * GetSamplesPerFrame(packet[0], fs);
        return samples * 25 > fs * 3 ? OpusError.InvalidPacket : samples;
    }

    /// <summary>opus_packet_has_lbrr: true when the packet's first SILK frame carries in-band FEC (LBRR) data.</summary>
    public static bool PacketHasLbrr(ReadOnlySpan<byte> packet)
    {
        if (packet.IsEmpty || GetMode(packet[0]) == ModeCeltOnly)
        {
            return false;
        }

        var frameSize = GetSamplesPerFrame(packet[0], 48000);
        var nbFrames = frameSize > 960 ? frameSize / 960 : 1;
        var stereo = GetChannels(packet[0]) == 2;
        var data = packet.ToArray();
        var sizes = new short[48];
        if (ParsePacket(data, 0, data.Length, sizes, out var payloadOffset) <= 0 || sizes[0] == 0)
        {
            return false;
        }

        var first = data[payloadOffset];
        var lbrr = ((first >> (7 - nbFrames)) & 1) != 0;
        return lbrr || (stereo && ((first >> (6 - (2 * nbFrames))) & 1) != 0);
    }

    private static int ParseSize(byte[] data, int offset, int len, out short size)
    {
        if (len < 1)
        {
            size = -1;
            return -1;
        }

        if (data[offset] < 252)
        {
            size = data[offset];
            return 1;
        }

        if (len < 2)
        {
            size = -1;
            return -1;
        }

        size = (short)((4 * data[offset + 1]) + data[offset]);
        return 2;
    }

    /// <summary>opus_packet_parse_impl (not self-delimited). Returns the frame count and the payload offset.</summary>
    internal static int ParsePacket(byte[] data, int start, int len, short[] size, out int payloadOffset)
    {
        payloadOffset = 0;
        if (len < 0)
        {
            return OpusError.BadArg;
        }

        if (len == 0)
        {
            return OpusError.InvalidPacket;
        }

        var framesize = GetSamplesPerFrame(data[start], 48000);
        var p = start;
        var toc = data[p++];
        len--;
        var lastSize = len;
        int count;
        switch (toc & 0x3)
        {
            case 0:
                count = 1;
                break;
            case 1:
                count = 2;
                if ((len & 0x1) != 0)
                {
                    return OpusError.InvalidPacket;
                }

                lastSize = len / 2;
                size[0] = (short)lastSize;
                break;
            case 2:
            {
                count = 2;
                var bytes = ParseSize(data, p, len, out size[0]);
                len -= bytes;
                if (size[0] < 0 || size[0] > len)
                {
                    return OpusError.InvalidPacket;
                }

                p += bytes;
                lastSize = len - size[0];
                break;
            }

            default:
            {
                if (len < 1)
                {
                    return OpusError.InvalidPacket;
                }

                var ch = data[p++];
                count = ch & 0x3F;
                if (count <= 0 || framesize * count > 5760)
                {
                    return OpusError.InvalidPacket;
                }

                len--;
                if ((ch & 0x40) != 0)
                {
                    int pad;
                    do
                    {
                        if (len <= 0)
                        {
                            return OpusError.InvalidPacket;
                        }

                        pad = data[p++];
                        len--;
                        var tmp = pad == 255 ? 254 : pad;
                        len -= tmp;
                    }
                    while (pad == 255);
                }

                if (len < 0)
                {
                    return OpusError.InvalidPacket;
                }

                var cbr = (ch & 0x80) == 0;
                if (!cbr)
                {
                    lastSize = len;
                    for (var i = 0; i < count - 1; i++)
                    {
                        var bytes = ParseSize(data, p, len, out size[i]);
                        len -= bytes;
                        if (size[i] < 0 || size[i] > len)
                        {
                            return OpusError.InvalidPacket;
                        }

                        p += bytes;
                        lastSize -= bytes + size[i];
                    }

                    if (lastSize < 0)
                    {
                        return OpusError.InvalidPacket;
                    }
                }
                else
                {
                    lastSize = len / count;
                    if (lastSize * count != len)
                    {
                        return OpusError.InvalidPacket;
                    }

                    for (var i = 0; i < count - 1; i++)
                    {
                        size[i] = (short)lastSize;
                    }
                }

                break;
            }
        }

        if (lastSize > 1275)
        {
            return OpusError.InvalidPacket;
        }

        size[count - 1] = (short)lastSize;
        payloadOffset = p - start;
        return count;
    }

    private static void SmoothFade(float* in1, float* in2, float* output, int overlap, int channels, float[] window, int fs)
    {
        var inc = 48000 / fs;
        for (var c = 0; c < channels; c++)
        {
            for (var i = 0; i < overlap; i++)
            {
                var w = window[i * inc];
                w *= w;
                output[(i * channels) + c] = (w * in2[(i * channels) + c]) + ((1f - w) * in1[(i * channels) + c]);
            }
        }
    }

    private int DecodeFrame(byte[]? data, int offset, int len, float* pcm, int frameSize, bool decodeFec)
    {
        var silkFrameSize = 0;
        var celtRet = 0;
        float* pcmTransition = null;
        var transition = false;
        var redundancy = false;
        var redundancyBytes = 0;
        var celtToSilk = false;
        uint redundantRng = 0;
        var f20 = SampleRate / 50;
        var f10 = f20 >> 1;
        var f5 = f10 >> 1;
        var f2_5 = f5 >> 1;
        if (frameSize < f2_5)
        {
            return OpusError.BufferTooSmall;
        }

        frameSize = Math.Min(frameSize, SampleRate / 25 * 3);
        if (len <= 1)
        {
            data = null;
            frameSize = Math.Min(frameSize, _frameSize);
        }

        int audiosize;
        int mode;
        OpusBandwidth bandwidth;
        if (data != null)
        {
            audiosize = _frameSize;
            mode = _mode;
            bandwidth = _bandwidth;
            _dec.Init(data, offset, len);
        }
        else
        {
            audiosize = frameSize;
            mode = _prevRedundancy ? ModeCeltOnly : _prevMode;
            bandwidth = 0;
            if (mode == 0)
            {
                new Span<float>(pcm, audiosize * Channels).Clear();
                return audiosize;
            }

            if (audiosize > f20)
            {
                do
                {
                    var ret = DecodeFrame(null, 0, 0, pcm, Math.Min(audiosize, f20), false);
                    if (ret < 0)
                    {
                        return ret;
                    }

                    pcm += ret * Channels;
                    audiosize -= ret;
                }
                while (audiosize > 0);
                return frameSize;
            }

            if (audiosize < f20)
            {
                if (audiosize > f10)
                {
                    audiosize = f10;
                }
                else if (mode != ModeSilkOnly && audiosize > f5 && audiosize < f10)
                {
                    audiosize = f5;
                }
            }
        }

        var celtAccum = mode != ModeCeltOnly;
        if (data != null && _prevMode > 0
            && ((mode == ModeCeltOnly && _prevMode != ModeCeltOnly && !_prevRedundancy) || (mode != ModeCeltOnly && _prevMode == ModeCeltOnly)))
        {
            transition = true;
        }

        var pcmTransitionArray = transition ? new float[f5 * Channels] : null;
        fixed (float* pcmTransitionBuffer = pcmTransitionArray)
        {
            if (transition && mode == ModeCeltOnly)
            {
                pcmTransition = pcmTransitionBuffer;
                DecodeFrame(null, 0, 0, pcmTransition, Math.Min(f5, audiosize), false);
            }

            if (audiosize > frameSize)
            {
                return OpusError.BadArg;
            }

            frameSize = audiosize;
            if (mode != ModeCeltOnly)
            {
                var pcmTooSmall = frameSize < f10;
                var pcmSilkArray = pcmTooSmall ? new float[f10 * Channels] : null;
                fixed (float* pcmSilk = pcmSilkArray)
                {
                    var pcmPtr = pcmTooSmall ? pcmSilk : pcm;
                    if (_prevMode == ModeCeltOnly)
                    {
                        _silk.Reset();
                    }

                    _decControl.PayloadSizeMs = Math.Max(10, 1000 * audiosize / SampleRate);
                    if (data != null)
                    {
                        _decControl.ChannelsInternal = _streamChannels;
                        if (mode == ModeSilkOnly)
                        {
                            _decControl.InternalSampleRate = bandwidth switch
                            {
                                OpusBandwidth.Narrowband => 8000,
                                OpusBandwidth.Mediumband => 12000,
                                _ => 16000,
                            };
                        }
                        else
                        {
                            _decControl.InternalSampleRate = 16000;
                        }
                    }

                    var lostFlag = data == null ? 1 : decodeFec ? 2 : 0;
                    var decodedSamples = 0;
                    do
                    {
                        var firstFrame = decodedSamples == 0;
                        var silkRet = _silk.Decode(_decControl, lostFlag, firstFrame, _dec, pcmPtr, out silkFrameSize);
                        if (silkRet != 0)
                        {
                            if (lostFlag != 0)
                            {
                                silkFrameSize = frameSize;
                                new Span<float>(pcmPtr, frameSize * Channels).Clear();
                            }
                            else
                            {
                                return OpusError.InternalError;
                            }
                        }

                        pcmPtr += silkFrameSize * Channels;
                        decodedSamples += silkFrameSize;
                    }
                    while (decodedSamples < frameSize);

                    if (pcmTooSmall)
                    {
                        Buffer.MemoryCopy(pcmSilk, pcm, frameSize * Channels * sizeof(float), frameSize * Channels * sizeof(float));
                    }
                }
            }

            var startBand = 0;
            if (!decodeFec && mode != ModeCeltOnly && data != null && _dec.Tell() + 17 + (20 * (mode == ModeHybrid ? 1 : 0)) <= 8 * len)
            {
                redundancy = mode != ModeHybrid || _dec.DecodeBitLogp(12);
                if (redundancy)
                {
                    celtToSilk = _dec.DecodeBitLogp(1);
                    redundancyBytes = mode == ModeHybrid ? (int)_dec.DecodeUInt(256) + 2 : len - ((_dec.Tell() + 7) >> 3);
                    len -= redundancyBytes;
                    if (len * 8 < _dec.Tell())
                    {
                        len = 0;
                        redundancyBytes = 0;
                        redundancy = false;
                    }

                    _dec.SetStorage(_dec.Storage - (uint)redundancyBytes);
                }
            }

            if (mode != ModeCeltOnly)
            {
                startBand = 17;
            }

            if (redundancy)
            {
                transition = false;
            }

            var pcmTransitionSilkArray = transition && mode != ModeCeltOnly ? new float[f5 * Channels] : null;
            fixed (float* pcmTransitionSilk = pcmTransitionSilkArray)
            {
                if (transition && mode != ModeCeltOnly)
                {
                    pcmTransition = pcmTransitionSilk;
                    DecodeFrame(null, 0, 0, pcmTransition, Math.Min(f5, audiosize), false);
                }

                if (bandwidth != 0)
                {
                    _celt.End = bandwidth switch
                    {
                        OpusBandwidth.Narrowband => 13,
                        OpusBandwidth.Mediumband or OpusBandwidth.Wideband => 17,
                        OpusBandwidth.Superwideband => 19,
                        _ => 21,
                    };
                }

                _celt.StreamChannels = _streamChannels;
                var redundantAudioArray = redundancy ? new float[f5 * Channels] : null;
                fixed (float* redundantAudio = redundantAudioArray)
                {
                    if (redundancy && celtToSilk)
                    {
                        _celt.Start = 0;
                        _celt.Decode(data, offset + len, redundancyBytes, redundantAudio, f5, null, false);
                        redundantRng = _celt.Rng;
                    }

                    _celt.Start = startBand;
                    if (mode != ModeSilkOnly)
                    {
                        var celtFrameSize = Math.Min(f20, frameSize);
                        if (mode != _prevMode && _prevMode > 0 && !_prevRedundancy)
                        {
                            _celt.Reset();
                        }

                        celtRet = _celt.Decode(decodeFec ? null : data, offset, len, pcm, celtFrameSize, _dec, celtAccum);
                        FinalRange = _celt.Rng;
                    }
                    else
                    {
                        if (!celtAccum)
                        {
                            new Span<float>(pcm, frameSize * Channels).Clear();
                        }

                        if (_prevMode == ModeHybrid && !(redundancy && celtToSilk && _prevRedundancy))
                        {
                            _celt.Start = 0;
                            var silence = new byte[] { 0xFF, 0xFF };
                            _celt.Decode(silence, 0, 2, pcm, f2_5, null, celtAccum);
                        }

                        FinalRange = _dec.Range;
                    }

                    var window = CeltMode.Mode48000.Window;
                    if (redundancy && !celtToSilk)
                    {
                        _celt.Reset();
                        _celt.Start = 0;
                        _celt.Decode(data, offset + len, redundancyBytes, redundantAudio, f5, null, false);
                        redundantRng = _celt.Rng;
                        SmoothFade(pcm + (Channels * (frameSize - f2_5)), redundantAudio + (Channels * f2_5), pcm + (Channels * (frameSize - f2_5)), f2_5,
                            Channels, window, SampleRate);
                    }

                    if (redundancy && celtToSilk && (_prevMode != ModeSilkOnly || _prevRedundancy))
                    {
                        for (var c = 0; c < Channels; c++)
                        {
                            for (var i = 0; i < f2_5; i++)
                            {
                                pcm[(Channels * i) + c] = redundantAudio[(Channels * i) + c];
                            }
                        }

                        SmoothFade(redundantAudio + (Channels * f2_5), pcm + (Channels * f2_5), pcm + (Channels * f2_5), f2_5, Channels, window, SampleRate);
                    }

                    if (transition)
                    {
                        if (audiosize >= f5)
                        {
                            for (var i = 0; i < Channels * f2_5; i++)
                            {
                                pcm[i] = pcmTransition[i];
                            }

                            SmoothFade(pcmTransition + (Channels * f2_5), pcm + (Channels * f2_5), pcm + (Channels * f2_5), f2_5, Channels, window, SampleRate);
                        }
                        else
                        {
                            SmoothFade(pcmTransition, pcm, pcm, f2_5, Channels, window, SampleRate);
                        }
                    }
                }
            }
        }

        if (Gain != 0)
        {
            var gain = MathOps.Exp2(6.48814081e-4f * Gain);
            for (var i = 0; i < frameSize * Channels; i++)
            {
                pcm[i] *= gain;
            }
        }

        if (len <= 1)
        {
            FinalRange = 0;
        }
        else
        {
            FinalRange ^= redundantRng;
        }

        _prevMode = mode;
        _prevRedundancy = redundancy && !celtToSilk;
        return celtRet < 0 ? celtRet : audiosize;
    }

    private int DecodeNative(byte[]? data, int offset, int len, float* pcm, int frameSize, bool decodeFec, bool softClip)
    {
        if ((decodeFec || len == 0 || data == null) && frameSize % (SampleRate / 400) != 0)
        {
            return OpusError.BadArg;
        }

        if (len == 0 || data == null)
        {
            var pcmCount = 0;
            do
            {
                var ret = DecodeFrame(null, 0, 0, pcm + (pcmCount * Channels), frameSize - pcmCount, false);
                if (ret < 0)
                {
                    return ret;
                }

                pcmCount += ret;
            }
            while (pcmCount < frameSize);

            LastPacketDuration = pcmCount;
            return pcmCount;
        }

        if (len < 0)
        {
            return OpusError.BadArg;
        }

        var toc = data[offset];
        var packetMode = GetMode(toc);
        var packetBandwidth = GetBandwidth(toc);
        var packetFrameSize = GetSamplesPerFrame(toc, SampleRate);
        var packetStreamChannels = GetChannels(toc);
        var count = ParsePacket(data, offset, len, _sizes, out var payloadOffset);
        if (count < 0)
        {
            return count;
        }

        offset += payloadOffset;
        if (decodeFec)
        {
            if (frameSize < packetFrameSize || packetMode == ModeCeltOnly || _mode == ModeCeltOnly)
            {
                return DecodeNative(null, 0, 0, pcm, frameSize, false, softClip);
            }

            var durationCopy = LastPacketDuration;
            if (frameSize - packetFrameSize != 0)
            {
                var ret = DecodeNative(null, 0, 0, pcm, frameSize - packetFrameSize, false, softClip);
                if (ret < 0)
                {
                    LastPacketDuration = durationCopy;
                    return ret;
                }
            }

            _mode = packetMode;
            _bandwidth = packetBandwidth;
            _frameSize = packetFrameSize;
            _streamChannels = packetStreamChannels;
            var fecRet = DecodeFrame(data, offset, _sizes[0], pcm + (Channels * (frameSize - packetFrameSize)), packetFrameSize, true);
            if (fecRet < 0)
            {
                return fecRet;
            }

            LastPacketDuration = frameSize;
            return frameSize;
        }

        if (count * packetFrameSize > frameSize)
        {
            return OpusError.BufferTooSmall;
        }

        _mode = packetMode;
        _bandwidth = packetBandwidth;
        _frameSize = packetFrameSize;
        _streamChannels = packetStreamChannels;
        var nbSamples = 0;
        for (var i = 0; i < count; i++)
        {
            var ret = DecodeFrame(data, offset, _sizes[i], pcm + (nbSamples * Channels), frameSize - nbSamples, false);
            if (ret < 0)
            {
                return ret;
            }

            offset += _sizes[i];
            nbSamples += ret;
        }

        LastPacketDuration = nbSamples;
        if (softClip)
        {
            SoftClip(pcm, nbSamples, Channels, _softclipMem);
        }
        else
        {
            _softclipMem[0] = _softclipMem[1] = 0;
        }

        return nbSamples;
    }

    /// <summary>opus_pcm_soft_clip_impl: smooth non-linearity that keeps samples in [-1, 1] without hard clipping.</summary>
    internal static void SoftClip(float* xBase, int n, int c, float[] declipMem)
    {
        if (c < 1 || n < 1)
        {
            return;
        }

        for (var i = 0; i < n * c; i++)
        {
            xBase[i] = Math.Min(2f, Math.Max(-2f, xBase[i]));
        }

        for (var ch = 0; ch < c; ch++)
        {
            var x = xBase + ch;
            var a = declipMem[ch];
            int i;
            for (i = 0; i < n; i++)
            {
                if (x[i * c] * a >= 0)
                {
                    break;
                }

                x[i * c] = x[i * c] + (a * x[i * c] * x[i * c]);
            }

            var curr = 0;
            var x0 = x[0];
            while (true)
            {
                for (i = curr; i < n; i++)
                {
                    if (x[i * c] > 1 || x[i * c] < -1)
                    {
                        break;
                    }
                }

                if (i == n)
                {
                    a = 0;
                    break;
                }

                var peakPos = i;
                var start = i;
                var end = i;
                var maxval = Math.Abs(x[i * c]);
                while (start > 0 && x[i * c] * x[(start - 1) * c] >= 0)
                {
                    start--;
                }

                while (end < n && x[i * c] * x[end * c] >= 0)
                {
                    if (Math.Abs(x[end * c]) > maxval)
                    {
                        maxval = Math.Abs(x[end * c]);
                        peakPos = end;
                    }

                    end++;
                }

                var special = start == 0 && x[i * c] * x[0] >= 0;
                a = (maxval - 1) / (maxval * maxval);
                a += a * 2.4e-7f;
                if (x[i * c] > 0)
                {
                    a = -a;
                }

                for (i = start; i < end; i++)
                {
                    x[i * c] = x[i * c] + (a * x[i * c] * x[i * c]);
                }

                if (special && peakPos >= 2)
                {
                    var offset = x0 - x[0];
                    var delta = offset / peakPos;
                    for (i = curr; i < peakPos; i++)
                    {
                        offset -= delta;
                        x[i * c] += offset;
                        x[i * c] = Math.Max(-1f, Math.Min(1f, x[i * c]));
                    }
                }

                curr = end;
                if (curr == n)
                {
                    break;
                }
            }

            declipMem[ch] = a;
        }
    }
}
