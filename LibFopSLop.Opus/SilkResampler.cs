// Port of libopus 1.6.1 silk/resampler.c, resampler_private_IIR_FIR.c, resampler_private_up2_HQ.c,
// resampler_private_down_FIR.c and resampler_private_AR2.c (see docs/opus-upstream.md).
// Copyright (c) 2006-2011 Skype Limited.
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE-Opus.txt)

using static LibFopSLop.Opus.SilkMath;

namespace LibFopSLop.Opus;

/// <summary>silk_resampler_state_struct and its functions (fixed-point, bit exact).</summary>
internal sealed class SilkResampler
{
    private const int MaxFirOrder = 36;
    private const int MaxBatchSizeMs = 10;
    private const int DownOrderFir0 = 18;
    private const int DownOrderFir1 = 24;
    private const int DownOrderFir2 = 36;
    private const int OrderFir12 = 8;

    private const int UseCopy = 0;
    private const int UseUp2Hq = 1;
    private const int UseIirFir = 2;
    private const int UseDownFir = 3;

    private static readonly sbyte[] DelayMatrixEnc =
    [
        6, 0, 3,
        0, 7, 3,
        0, 1, 10,
        0, 2, 6,
        18, 10, 12,
        0, 0, 44,
    ];

    private static readonly sbyte[] DelayMatrixDec =
    [
        4, 0, 2, 0, 0, 0,
        0, 9, 4, 7, 4, 4,
        0, 3, 12, 7, 7, 7,
    ];

    private readonly int[] _sIir = new int[6];
    private readonly int[] _sFir32 = new int[MaxFirOrder];
    private readonly short[] _sFir16 = new short[MaxFirOrder];
    private readonly short[] _delayBuf = new short[96];
    private int _function;
    private int _batchSize;
    private int _invRatioQ16;
    private int _firOrder;
    private int _firFracs;
    private int _fsInKhz;
    private int _fsOutKhz;
    private int _inputDelay;
    private short[] _coefs = [];
    private short[] _scratch16 = [];
    private int[] _scratch32 = [];

    private static int RateId(int r) => Math.Min(5, ((((r >> 12) - (r > 16000 ? 1 : 0)) >> (r > 24000 ? 1 : 0)) - 1));

    /// <summary>Copies the complete state of another resampler (silk_memcpy of the struct).</summary>
    public void CopyFrom(SilkResampler other)
    {
        Array.Copy(other._sIir, _sIir, _sIir.Length);
        Array.Copy(other._sFir32, _sFir32, _sFir32.Length);
        Array.Copy(other._sFir16, _sFir16, _sFir16.Length);
        Array.Copy(other._delayBuf, _delayBuf, _delayBuf.Length);
        _function = other._function;
        _batchSize = other._batchSize;
        _invRatioQ16 = other._invRatioQ16;
        _firOrder = other._firOrder;
        _firFracs = other._firFracs;
        _fsInKhz = other._fsInKhz;
        _fsOutKhz = other._fsOutKhz;
        _inputDelay = other._inputDelay;
        _coefs = other._coefs;
    }

    /// <summary>memset of the whole state to zero.</summary>
    public void Clear()
    {
        Array.Clear(_sIir);
        Array.Clear(_sFir32);
        Array.Clear(_sFir16);
        Array.Clear(_delayBuf);
        _function = 0;
        _batchSize = 0;
        _invRatioQ16 = 0;
        _firOrder = 0;
        _firFracs = 0;
        _fsInKhz = 0;
        _fsOutKhz = 0;
        _inputDelay = 0;
        _coefs = [];
    }

    /// <summary>silk_resampler_init.</summary>
    public int Init(int fsHzIn, int fsHzOut, bool forEnc)
    {
        Clear();
        if (forEnc)
        {
            if ((fsHzIn != 8000 && fsHzIn != 12000 && fsHzIn != 16000 && fsHzIn != 24000 && fsHzIn != 48000) ||
                (fsHzOut != 8000 && fsHzOut != 12000 && fsHzOut != 16000))
            {
                return -1;
            }

            _inputDelay = DelayMatrixEnc[(RateId(fsHzIn) * 3) + RateId(fsHzOut)];
        }
        else
        {
            if ((fsHzIn != 8000 && fsHzIn != 12000 && fsHzIn != 16000) ||
                (fsHzOut != 8000 && fsHzOut != 12000 && fsHzOut != 16000 && fsHzOut != 24000 && fsHzOut != 48000))
            {
                return -1;
            }

            _inputDelay = DelayMatrixDec[(RateId(fsHzIn) * 6) + RateId(fsHzOut)];
        }

        _fsInKhz = fsHzIn / 1000;
        _fsOutKhz = fsHzOut / 1000;
        _batchSize = _fsInKhz * MaxBatchSizeMs;
        var up2x = 0;
        if (fsHzOut > fsHzIn)
        {
            if (fsHzOut == fsHzIn * 2)
            {
                _function = UseUp2Hq;
            }
            else
            {
                _function = UseIirFir;
                up2x = 1;
            }
        }
        else if (fsHzOut < fsHzIn)
        {
            _function = UseDownFir;
            if (fsHzOut * 4 == fsHzIn * 3)
            {
                _firFracs = 3;
                _firOrder = DownOrderFir0;
                _coefs = SilkTables.Resampler3_4Coefs;
            }
            else if (fsHzOut * 3 == fsHzIn * 2)
            {
                _firFracs = 2;
                _firOrder = DownOrderFir0;
                _coefs = SilkTables.Resampler2_3Coefs;
            }
            else if (fsHzOut * 2 == fsHzIn)
            {
                _firFracs = 1;
                _firOrder = DownOrderFir1;
                _coefs = SilkTables.Resampler1_2Coefs;
            }
            else if (fsHzOut * 3 == fsHzIn)
            {
                _firFracs = 1;
                _firOrder = DownOrderFir2;
                _coefs = SilkTables.Resampler1_3Coefs;
            }
            else if (fsHzOut * 4 == fsHzIn)
            {
                _firFracs = 1;
                _firOrder = DownOrderFir2;
                _coefs = SilkTables.Resampler1_4Coefs;
            }
            else if (fsHzOut * 6 == fsHzIn)
            {
                _firFracs = 1;
                _firOrder = DownOrderFir2;
                _coefs = SilkTables.Resampler1_6Coefs;
            }
            else
            {
                return -1;
            }
        }
        else
        {
            _function = UseCopy;
        }

        _invRatioQ16 = ((fsHzIn << (14 + up2x)) / fsHzOut) << 2;
        while (SMULWW(_invRatioQ16, fsHzOut) < (fsHzIn << up2x))
        {
            _invRatioQ16++;
        }

        return 0;
    }

    /// <summary>silk_resampler: inLen input samples to inLen * Fs_out / Fs_in output samples.</summary>
    public void Process(Span<short> output, ReadOnlySpan<short> input, int inLen)
    {
        var nSamples = _fsInKhz - _inputDelay;
        input[..nSamples].CopyTo(_delayBuf.AsSpan(_inputDelay));
        switch (_function)
        {
            case UseUp2Hq:
                Up2Hq(_sIir, output, _delayBuf, _fsInKhz);
                Up2Hq(_sIir, output[_fsOutKhz..], input[nSamples..], inLen - _fsInKhz);
                break;
            case UseIirFir:
                IirFir(output, _delayBuf, _fsInKhz);
                IirFir(output[_fsOutKhz..], input[nSamples..], inLen - _fsInKhz);
                break;
            case UseDownFir:
                DownFir(output, _delayBuf, _fsInKhz);
                DownFir(output[_fsOutKhz..], input[nSamples..], inLen - _fsInKhz);
                break;
            default:
                _delayBuf.AsSpan(0, _fsInKhz).CopyTo(output);
                input.Slice(nSamples, inLen - _fsInKhz).CopyTo(output[_fsOutKhz..]);
                break;
        }

        input.Slice(inLen - _inputDelay, _inputDelay).CopyTo(_delayBuf);
    }

    /// <summary>silk_resampler_private_up2_HQ.</summary>
    private static void Up2Hq(int[] s, Span<short> output, ReadOnlySpan<short> input, int len)
    {
        var c0 = SilkTables.ResamplerUp2Hq0;
        var c1 = SilkTables.ResamplerUp2Hq1;
        for (var k = 0; k < len; k++)
        {
            var in32 = input[k] << 10;
            var y = in32 - s[0];
            var x = SMULWB(y, c0[0]);
            var out32a = s[0] + x;
            s[0] = in32 + x;
            y = out32a - s[1];
            x = SMULWB(y, c0[1]);
            var out32b = s[1] + x;
            s[1] = out32a + x;
            y = out32b - s[2];
            x = SMLAWB(y, y, c0[2]);
            out32a = s[2] + x;
            s[2] = out32b + x;
            output[2 * k] = (short)SAT16(RSHIFT_ROUND(out32a, 10));

            y = in32 - s[3];
            x = SMULWB(y, c1[0]);
            out32a = s[3] + x;
            s[3] = in32 + x;
            y = out32a - s[4];
            x = SMULWB(y, c1[1]);
            out32b = s[4] + x;
            s[4] = out32a + x;
            y = out32b - s[5];
            x = SMLAWB(y, y, c1[2]);
            out32a = s[5] + x;
            s[5] = out32b + x;
            output[(2 * k) + 1] = (short)SAT16(RSHIFT_ROUND(out32a, 10));
        }
    }

    /// <summary>silk_resampler_private_IIR_FIR.</summary>
    private void IirFir(Span<short> output, ReadOnlySpan<short> input, int inLen)
    {
        var needed = (2 * _batchSize) + OrderFir12;
        if (_scratch16.Length < needed)
        {
            _scratch16 = new short[needed];
        }

        var buf = _scratch16;
        _sFir16.AsSpan(0, OrderFir12).CopyTo(buf);
        var indexIncrementQ16 = _invRatioQ16;
        var fir = SilkTables.ResamplerFracFir12;
        var outPos = 0;
        int nSamplesIn;
        while (true)
        {
            nSamplesIn = Math.Min(inLen, _batchSize);
            Up2Hq(_sIir, buf.AsSpan(OrderFir12), input, nSamplesIn);
            var maxIndexQ16 = nSamplesIn << (16 + 1);
            for (var indexQ16 = 0; indexQ16 < maxIndexQ16; indexQ16 += indexIncrementQ16)
            {
                var tableIndex = SMULWB(indexQ16 & 0xFFFF, 12);
                var p = indexQ16 >> 16;
                var a = tableIndex * 4;
                var b = (11 - tableIndex) * 4;
                var resQ15 = SMULBB(buf[p], fir[a]);
                resQ15 = SMLABB(resQ15, buf[p + 1], fir[a + 1]);
                resQ15 = SMLABB(resQ15, buf[p + 2], fir[a + 2]);
                resQ15 = SMLABB(resQ15, buf[p + 3], fir[a + 3]);
                resQ15 = SMLABB(resQ15, buf[p + 4], fir[b + 3]);
                resQ15 = SMLABB(resQ15, buf[p + 5], fir[b + 2]);
                resQ15 = SMLABB(resQ15, buf[p + 6], fir[b + 1]);
                resQ15 = SMLABB(resQ15, buf[p + 7], fir[b]);
                output[outPos++] = (short)SAT16(RSHIFT_ROUND(resQ15, 15));
            }

            input = input[nSamplesIn..];
            inLen -= nSamplesIn;
            if (inLen > 0)
            {
                buf.AsSpan(nSamplesIn << 1, OrderFir12).CopyTo(buf);
            }
            else
            {
                break;
            }
        }

        buf.AsSpan(nSamplesIn << 1, OrderFir12).CopyTo(_sFir16);
    }

    /// <summary>silk_resampler_private_AR2.</summary>
    private static void Ar2(int[] s, Span<int> outQ8, ReadOnlySpan<short> input, short[] aQ14, int len)
    {
        for (var k = 0; k < len; k++)
        {
            var out32 = s[0] + (input[k] << 8);
            outQ8[k] = out32;
            out32 <<= 2;
            s[0] = SMLAWB(s[1], out32, aQ14[0]);
            s[1] = SMULWB(out32, aQ14[1]);
        }
    }

    /// <summary>silk_resampler_private_down_FIR.</summary>
    private void DownFir(Span<short> output, ReadOnlySpan<short> input, int inLen)
    {
        var needed = _batchSize + _firOrder;
        if (_scratch32.Length < needed)
        {
            _scratch32 = new int[needed];
        }

        var buf = _scratch32;
        _sFir32.AsSpan(0, _firOrder).CopyTo(buf);
        var coefs = _coefs;
        var indexIncrementQ16 = _invRatioQ16;
        var outPos = 0;
        int nSamplesIn;
        while (true)
        {
            nSamplesIn = Math.Min(inLen, _batchSize);
            Ar2(_sIir, buf.AsSpan(_firOrder), input, coefs, nSamplesIn);
            var maxIndexQ16 = nSamplesIn << 16;
            outPos = DownFirInterpolate(output, outPos, buf, coefs, maxIndexQ16, indexIncrementQ16);
            input = input[nSamplesIn..];
            inLen -= nSamplesIn;
            if (inLen > 1)
            {
                buf.AsSpan(nSamplesIn, _firOrder).CopyTo(buf);
            }
            else
            {
                break;
            }
        }

        buf.AsSpan(nSamplesIn, _firOrder).CopyTo(_sFir32);
    }

    private int DownFirInterpolate(Span<short> output, int outPos, int[] buf, short[] coefs, int maxIndexQ16, int indexIncrementQ16)
    {
        // FIR coefficients start at Coefs[2]; the first two entries are the AR2 coefficients.
        const int c = 2;
        switch (_firOrder)
        {
            case DownOrderFir0:
                for (var indexQ16 = 0; indexQ16 < maxIndexQ16; indexQ16 += indexIncrementQ16)
                {
                    var p = indexQ16 >> 16;
                    var interpolInd = SMULWB(indexQ16 & 0xFFFF, _firFracs);
                    var ip = c + (DownOrderFir0 / 2 * interpolInd);
                    var resQ6 = SMULWB(buf[p], coefs[ip]);
                    for (var t = 1; t < 9; t++)
                    {
                        resQ6 = SMLAWB(resQ6, buf[p + t], coefs[ip + t]);
                    }

                    ip = c + (DownOrderFir0 / 2 * (_firFracs - 1 - interpolInd));
                    for (var t = 0; t < 9; t++)
                    {
                        resQ6 = SMLAWB(resQ6, buf[p + 17 - t], coefs[ip + t]);
                    }

                    output[outPos++] = (short)SAT16(RSHIFT_ROUND(resQ6, 6));
                }

                break;
            case DownOrderFir1:
                for (var indexQ16 = 0; indexQ16 < maxIndexQ16; indexQ16 += indexIncrementQ16)
                {
                    var p = indexQ16 >> 16;
                    var resQ6 = SMULWB(buf[p] + buf[p + 23], coefs[c]);
                    for (var t = 1; t < 12; t++)
                    {
                        resQ6 = SMLAWB(resQ6, buf[p + t] + buf[p + 23 - t], coefs[c + t]);
                    }

                    output[outPos++] = (short)SAT16(RSHIFT_ROUND(resQ6, 6));
                }

                break;
            case DownOrderFir2:
                for (var indexQ16 = 0; indexQ16 < maxIndexQ16; indexQ16 += indexIncrementQ16)
                {
                    var p = indexQ16 >> 16;
                    var resQ6 = SMULWB(buf[p] + buf[p + 35], coefs[c]);
                    for (var t = 1; t < 18; t++)
                    {
                        resQ6 = SMLAWB(resQ6, buf[p + t] + buf[p + 35 - t], coefs[c + t]);
                    }

                    output[outPos++] = (short)SAT16(RSHIFT_ROUND(resQ6, 6));
                }

                break;
        }

        return outPos;
    }
}
