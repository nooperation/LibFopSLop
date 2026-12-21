// Port of libopus 1.6.1 silk/dec_API.c (float build) (see docs/opus-upstream.md).
// Copyright (c) 2006-2011 Skype Limited.
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE-Opus.txt)

namespace LibFopSLop.Opus;

/// <summary>The SILK layer decoder (silk_decoder super struct and silk_Decode).</summary>
internal sealed unsafe class SilkDecoder
{
    private const int DecInvalidSamplingFrequency = -200;
    private const int DecInvalidFrameSize = -203;

    /// <summary>silk_DecControlStruct.</summary>
    internal sealed class Control
    {
        public int ChannelsApi;
        public int ChannelsInternal;
        public int ApiSampleRate;
        public int InternalSampleRate;
        public int PayloadSizeMs;
        public int PrevPitchLag;
    }

    private readonly SilkChannelDecoder[] _channels = [new(), new()];
    private readonly short[] _stereoPredPrevQ13 = new short[2];
    private readonly short[] _stereoSMid = new short[2];
    private readonly short[] _stereoSSide = new short[2];
    private int _nChannelsApi;
    private int _nChannelsInternal;
    private int _prevDecodeOnlyMiddle;

    private readonly short[] _samplesOut1 = new short[2 * (SilkChannelDecoder.MaxFrameLength + 2)];
    private readonly short[] _samplesOut2 = new short[960];
    private readonly short[] _lbrrPulses = new short[SilkChannelDecoder.MaxFrameLength];

    /// <summary>silk_ResetDecoder.</summary>
    public void Reset()
    {
        foreach (var channel in _channels)
        {
            channel.Reset();
        }

        Array.Clear(_stereoPredPrevQ13);
        Array.Clear(_stereoSMid);
        Array.Clear(_stereoSSide);
        _prevDecodeOnlyMiddle = 0;
    }

    /// <summary>silk_Decode: decodes one SILK frame (10 or 20 ms) into float opus_res samples (int16 / 32768).</summary>
    public int Decode(Control control, int lostFlag, bool newPacket, RangeCoder dec, float* output, out int frameSize)
    {
        var decodeOnlyMiddle = 0;
        var ret = 0;
        Span<int> msPredQ13 = stackalloc int[2];
        var ch = _channels;
        frameSize = 0;

        if (newPacket)
        {
            for (var n = 0; n < control.ChannelsInternal; n++)
            {
                ch[n].NFramesDecoded = 0;
            }
        }

        if (control.ChannelsInternal > _nChannelsInternal)
        {
            ch[1].Init();
        }

        var stereoToMono = control.ChannelsInternal == 1 && _nChannelsInternal == 2 && control.InternalSampleRate == 1000 * ch[0].FsKhz;

        if (ch[0].NFramesDecoded == 0)
        {
            for (var n = 0; n < control.ChannelsInternal; n++)
            {
                switch (control.PayloadSizeMs)
                {
                    case 0:
                    case 10:
                        ch[n].NFramesPerPacket = 1;
                        ch[n].NbSubfr = 2;
                        break;
                    case 20:
                        ch[n].NFramesPerPacket = 1;
                        ch[n].NbSubfr = 4;
                        break;
                    case 40:
                        ch[n].NFramesPerPacket = 2;
                        ch[n].NbSubfr = 4;
                        break;
                    case 60:
                        ch[n].NFramesPerPacket = 3;
                        ch[n].NbSubfr = 4;
                        break;
                    default:
                        return DecInvalidFrameSize;
                }

                var fsKhzDec = (control.InternalSampleRate >> 10) + 1;
                if (fsKhzDec != 8 && fsKhzDec != 12 && fsKhzDec != 16)
                {
                    return DecInvalidSamplingFrequency;
                }

                ret += ch[n].SetFs(fsKhzDec, control.ApiSampleRate);
            }
        }

        if (control.ChannelsApi == 2 && control.ChannelsInternal == 2 && (_nChannelsApi == 1 || _nChannelsInternal == 1))
        {
            Array.Clear(_stereoPredPrevQ13);
            Array.Clear(_stereoSSide);
            ch[1].Resampler.CopyFrom(ch[0].Resampler);
        }

        _nChannelsApi = control.ChannelsApi;
        _nChannelsInternal = control.ChannelsInternal;

        if (control.ApiSampleRate > 48000 || control.ApiSampleRate < 8000)
        {
            return DecInvalidSamplingFrequency;
        }

        if (lostFlag != SilkChannelDecoder.FlagPacketLost && ch[0].NFramesDecoded == 0)
        {
            for (var n = 0; n < control.ChannelsInternal; n++)
            {
                for (var i = 0; i < ch[n].NFramesPerPacket; i++)
                {
                    ch[n].VadFlags[i] = dec.DecodeBitLogp(1) ? 1 : 0;
                }

                ch[n].LbrrFlag = dec.DecodeBitLogp(1) ? 1 : 0;
            }

            for (var n = 0; n < control.ChannelsInternal; n++)
            {
                Array.Clear(ch[n].LbrrFlags);
                if (ch[n].LbrrFlag != 0)
                {
                    if (ch[n].NFramesPerPacket == 1)
                    {
                        ch[n].LbrrFlags[0] = 1;
                    }
                    else
                    {
                        var lbrrSymbol = dec.DecodeIcdf(SilkTables.LbrrFlagsIcdfPtr[ch[n].NFramesPerPacket - 2], 8) + 1;
                        for (var i = 0; i < ch[n].NFramesPerPacket; i++)
                        {
                            ch[n].LbrrFlags[i] = (lbrrSymbol >> i) & 1;
                        }
                    }
                }
            }

            if (lostFlag == SilkChannelDecoder.FlagDecodeNormal)
            {
                // Regular decoding: skip all LBRR data.
                for (var i = 0; i < ch[0].NFramesPerPacket; i++)
                {
                    for (var n = 0; n < control.ChannelsInternal; n++)
                    {
                        if (ch[n].LbrrFlags[i] != 0)
                        {
                            if (control.ChannelsInternal == 2 && n == 0)
                            {
                                SilkDsp.StereoDecodePred(dec, msPredQ13);
                                if (ch[1].LbrrFlags[i] == 0)
                                {
                                    decodeOnlyMiddle = dec.DecodeIcdf(SilkTables.StereoOnlyCodeMidIcdf, 8);
                                }
                            }

                            var condCoding = i > 0 && ch[n].LbrrFlags[i - 1] != 0
                                ? SilkChannelDecoder.CodeConditionally
                                : SilkChannelDecoder.CodeIndependently;
                            ch[n].DecodeIndices(dec, i, true, condCoding);
                            SilkChannelDecoder.DecodePulses(dec, _lbrrPulses, ch[n].SignalType, ch[n].QuantOffsetType, ch[n].FrameLength);
                        }
                    }
                }
            }
        }

        if (control.ChannelsInternal == 2)
        {
            var frame = ch[0].NFramesDecoded;
            if (lostFlag == SilkChannelDecoder.FlagDecodeNormal ||
                (lostFlag == SilkChannelDecoder.FlagDecodeLbrr && ch[0].LbrrFlags[frame] == 1))
            {
                SilkDsp.StereoDecodePred(dec, msPredQ13);
                if ((lostFlag == SilkChannelDecoder.FlagDecodeNormal && ch[1].VadFlags[frame] == 0) ||
                    (lostFlag == SilkChannelDecoder.FlagDecodeLbrr && ch[1].LbrrFlags[frame] == 0))
                {
                    decodeOnlyMiddle = dec.DecodeIcdf(SilkTables.StereoOnlyCodeMidIcdf, 8);
                }
                else
                {
                    decodeOnlyMiddle = 0;
                }
            }
            else
            {
                msPredQ13[0] = _stereoPredPrevQ13[0];
                msPredQ13[1] = _stereoPredPrevQ13[1];
            }
        }

        if (control.ChannelsInternal == 2 && decodeOnlyMiddle == 0 && _prevDecodeOnlyMiddle == 1)
        {
            Array.Clear(ch[1].OutBuf);
            Array.Clear(ch[1].SLpcQ14Buf);
            ch[1].LagPrev = 100;
            ch[1].LastGainIndex = 10;
            ch[1].PrevSignalType = SilkChannelDecoder.TypeNoVoiceActivity;
            ch[1].FirstFrameAfterReset = true;
        }

        var stride = ch[0].FrameLength + 2;
        var out1 = _samplesOut1.AsSpan(0, control.ChannelsInternal * stride);
        bool hasSide;
        if (lostFlag == SilkChannelDecoder.FlagDecodeNormal)
        {
            hasSide = decodeOnlyMiddle == 0;
        }
        else
        {
            hasSide = _prevDecodeOnlyMiddle == 0 ||
                (control.ChannelsInternal == 2 && lostFlag == SilkChannelDecoder.FlagDecodeLbrr && ch[1].LbrrFlags[ch[1].NFramesDecoded] == 1);
        }

        var nSamplesOutDec = 0;
        for (var n = 0; n < control.ChannelsInternal; n++)
        {
            var target = out1.Slice((n * stride) + 2);
            if (n == 0 || hasSide)
            {
                var frameIndex = ch[0].NFramesDecoded - n;
                int condCoding;
                if (frameIndex <= 0)
                {
                    condCoding = SilkChannelDecoder.CodeIndependently;
                }
                else if (lostFlag == SilkChannelDecoder.FlagDecodeLbrr)
                {
                    condCoding = ch[n].LbrrFlags[frameIndex - 1] != 0 ? SilkChannelDecoder.CodeConditionally : SilkChannelDecoder.CodeIndependently;
                }
                else if (n > 0 && _prevDecodeOnlyMiddle != 0)
                {
                    condCoding = SilkChannelDecoder.CodeIndependentlyNoLtpScaling;
                }
                else
                {
                    condCoding = SilkChannelDecoder.CodeConditionally;
                }

                ch[n].DecodeFrame(dec, target, out nSamplesOutDec, lostFlag, condCoding);
            }
            else
            {
                target[..nSamplesOutDec].Clear();
            }

            ch[n].NFramesDecoded++;
        }

        var x1 = out1[..stride];
        if (control.ChannelsApi == 2 && control.ChannelsInternal == 2)
        {
            SilkDsp.StereoMsToLr(_stereoPredPrevQ13, _stereoSMid, _stereoSSide, x1, out1.Slice(stride, stride), msPredQ13, ch[0].FsKhz, nSamplesOutDec);
        }
        else
        {
            x1[0] = _stereoSMid[0];
            x1[1] = _stereoSMid[1];
            _stereoSMid[0] = x1[nSamplesOutDec];
            _stereoSMid[1] = x1[nSamplesOutDec + 1];
        }

        var nSamplesOut = nSamplesOutDec * control.ApiSampleRate / (ch[0].FsKhz * 1000);
        var resampleOut = _samplesOut2.AsSpan(0, nSamplesOut);
        const float scale = 1f / 32768f;
        var channelsOut = Math.Min(control.ChannelsApi, control.ChannelsInternal);
        for (var n = 0; n < channelsOut; n++)
        {
            ch[n].Resampler.Process(resampleOut, out1.Slice((n * stride) + 1), nSamplesOutDec);
            if (control.ChannelsApi == 2)
            {
                for (var i = 0; i < nSamplesOut; i++)
                {
                    output[n + (2 * i)] = resampleOut[i] * scale;
                }
            }
            else
            {
                for (var i = 0; i < nSamplesOut; i++)
                {
                    output[i] = resampleOut[i] * scale;
                }
            }
        }

        if (control.ChannelsApi == 2 && control.ChannelsInternal == 1)
        {
            if (stereoToMono)
            {
                ch[1].Resampler.Process(resampleOut, out1[1..], nSamplesOutDec);
                for (var i = 0; i < nSamplesOut; i++)
                {
                    output[1 + (2 * i)] = resampleOut[i] * scale;
                }
            }
            else
            {
                for (var i = 0; i < nSamplesOut; i++)
                {
                    output[1 + (2 * i)] = output[2 * i];
                }
            }
        }

        control.PrevPitchLag = ch[0].GetLastPitchLagAt48k();
        if (lostFlag == SilkChannelDecoder.FlagPacketLost)
        {
            for (var i = 0; i < _nChannelsInternal; i++)
            {
                ch[i].LastGainIndex = 10;
            }
        }
        else
        {
            _prevDecodeOnlyMiddle = decodeOnlyMiddle;
        }

        frameSize = nSamplesOut;
        return ret;
    }
}
