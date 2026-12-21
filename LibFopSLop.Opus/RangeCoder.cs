// Port of libopus 1.6.1 celt/entcode.c, celt/entdec.c, celt/entenc.c, celt/mfrngcod.h (see docs/opus-upstream.md).
// Copyright (c) 2001-2011 Timothy B. Terriberry, Xiph.Org Foundation.
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE-Opus.txt)

using System.Numerics;

namespace LibFopSLop.Opus;

/// <summary>
/// The Opus range coder (ec_ctx): the same state serves the decoder (ec_dec) and the encoder (ec_enc), as in C, so code
/// shared by both directions can take one instance. Raw bits live at the end of the buffer.
/// </summary>
internal sealed class RangeCoder
{
    public const int BitRes = 3;
    private const int SymBits = 8;
    private const int CodeBits = 32;
    private const uint SymMax = (1u << SymBits) - 1;
    private const uint CodeTop = 1u << (CodeBits - 1);
    private const uint CodeBot = CodeTop >> SymBits;
    private const int CodeExtra = ((CodeBits - 2) % SymBits) + 1;
    private const int CodeShift = CodeBits - SymBits - 1;
    private const int WindowSize = 32;
    private const int UintBits = 8;

    private static readonly uint[] Correction = [35733, 38967, 42495, 46340, 50535, 55109, 60097, 65535];

    private byte[] _buf = [];
    private int _base;
    private uint _storage;
    private uint _endOffs;
    private uint _endWindow;
    private int _nendBits;
    private int _nbitsTotal;
    private uint _offs;
    private uint _rng;
    private uint _val;
    private uint _ext;
    private int _rem;

    public int Error { get; set; }
    public uint Range => _rng;
    public uint Storage => _storage;
    public uint Offset => _offs;
    public byte[] Buffer => _buf;
    public int BufferOffset => _base;

    /// <summary>EC_ILOG: the number of bits needed to represent <paramref name="value"/> (0 for 0).</summary>
    public static int Ilog(uint value) => 32 - BitOperations.LeadingZeroCount(value);

    public void Init(byte[] buffer, int offset, int length)
    {
        _buf = buffer;
        _base = offset;
        _storage = (uint)length;
        _endOffs = 0;
        _endWindow = 0;
        _nendBits = 0;
        _nbitsTotal = CodeBits + 1 - ((CodeBits - CodeExtra) / SymBits * SymBits);
        _offs = 0;
        _rng = 1u << CodeExtra;
        _rem = ReadByte();
        _val = _rng - 1 - (uint)(_rem >> (SymBits - CodeExtra));
        Error = 0;
        Normalize();
    }

    /// <summary>Shrinks the readable size (used by CELT when the frame ends before the packet).</summary>
    /// <summary>Copies the whole coder state (struct assignment in C; the buffer is shared).</summary>
    public void CopyFrom(RangeCoder other)
    {
        _buf = other._buf;
        _base = other._base;
        _storage = other._storage;
        _endOffs = other._endOffs;
        _endWindow = other._endWindow;
        _nendBits = other._nendBits;
        _nbitsTotal = other._nbitsTotal;
        _offs = other._offs;
        _rng = other._rng;
        _val = other._val;
        _ext = other._ext;
        _rem = other._rem;
        Error = other.Error;
    }

    public void SetStorage(uint storage) => _storage = storage;

    /// <summary>Adjusts nbits_total directly (CELT silence handling pretends the rest of the frame was read).</summary>
    public void AddBitsTotal(int bits) => _nbitsTotal += bits;

    private int ReadByte() => _offs < _storage ? _buf[_base + (int)_offs++] : 0;

    private int ReadByteFromEnd() => _endOffs < _storage ? _buf[_base + (int)(_storage - ++_endOffs)] : 0;

    private void Normalize()
    {
        while (_rng <= CodeBot)
        {
            _nbitsTotal += SymBits;
            _rng <<= SymBits;
            var sym = _rem;
            _rem = ReadByte();
            sym = ((sym << SymBits) | _rem) >> (SymBits - CodeExtra);
            _val = ((_val << SymBits) + (SymMax & ~(uint)sym)) & (CodeTop - 1);
        }
    }

    public int Tell() => _nbitsTotal - Ilog(_rng);

    public uint TellFrac()
    {
        var nbits = (uint)(_nbitsTotal << BitRes);
        var l = Ilog(_rng);
        var r = _rng >> (l - 16);
        var b = (r >> 12) - 8;
        b += r > Correction[b] ? 1u : 0u;
        var total = (uint)(l << 3) + b;
        return nbits - total;
    }

    public uint Decode(uint ft)
    {
        _ext = _rng / ft;
        var s = _val / _ext;
        return ft - Math.Min(s + 1, ft);
    }

    public uint DecodeBin(int bits)
    {
        _ext = _rng >> bits;
        var s = _val / _ext;
        return (1u << bits) - Math.Min(s + 1u, 1u << bits);
    }

    public void Update(uint fl, uint fh, uint ft)
    {
        var s = _ext * (ft - fh);
        _val -= s;
        _rng = fl > 0 ? _ext * (fh - fl) : _rng - s;
        Normalize();
    }

    public bool DecodeBitLogp(int logp)
    {
        var r = _rng;
        var d = _val;
        var s = r >> logp;
        var ret = d < s;
        if (ret == false)
        {
            _val = d - s;
        }

        _rng = ret ? s : r - s;
        Normalize();
        return ret;
    }

    public int DecodeIcdf(ReadOnlySpan<byte> icdf, int ftb)
    {
        var s = _rng;
        var d = _val;
        var r = s >> ftb;
        var ret = -1;
        uint t;
        do
        {
            t = s;
            s = r * icdf[++ret];
        }
        while (d < s);

        _val = d - s;
        _rng = t - s;
        Normalize();
        return ret;
    }

    public int DecodeIcdf16(ReadOnlySpan<ushort> icdf, int ftb)
    {
        var s = _rng;
        var d = _val;
        var r = s >> ftb;
        var ret = -1;
        uint t;
        do
        {
            t = s;
            s = r * icdf[++ret];
        }
        while (d < s);

        _val = d - s;
        _rng = t - s;
        Normalize();
        return ret;
    }

    public uint DecodeUInt(uint ft)
    {
        ft--;
        var ftb = Ilog(ft);
        if (ftb > UintBits)
        {
            ftb -= UintBits;
            var ft1 = (ft >> ftb) + 1;
            var s = Decode(ft1);
            Update(s, s + 1, ft1);
            var t = (s << ftb) | DecodeBits(ftb);
            if (t <= ft)
            {
                return t;
            }

            Error = 1;
            return ft;
        }

        ft++;
        var s2 = Decode(ft);
        Update(s2, s2 + 1, ft);
        return s2;
    }

    public uint DecodeBits(int bits)
    {
        var window = _endWindow;
        var available = _nendBits;
        if ((uint)available < (uint)bits)
        {
            do
            {
                window |= (uint)ReadByteFromEnd() << available;
                available += SymBits;
            }
            while (available <= WindowSize - SymBits);
        }

        var ret = window & ((1u << bits) - 1u);
        window = bits == 32 ? 0 : window >> bits;
        available -= bits;
        _endWindow = window;
        _nendBits = available;
        _nbitsTotal += bits;
        return ret;
    }

    // ----- Encoder (entenc.c) -----

    public void InitEncoder(byte[] buffer, int offset, int size)
    {
        _buf = buffer;
        _base = offset;
        _endOffs = 0;
        _endWindow = 0;
        _nendBits = 0;
        _nbitsTotal = CodeBits + 1;
        _offs = 0;
        _rng = CodeTop;
        _rem = -1;
        _val = 0;
        _ext = 0;
        _storage = (uint)size;
        Error = 0;
    }

    private int WriteByte(uint value)
    {
        if (_offs + _endOffs >= _storage)
        {
            return -1;
        }

        _buf[_base + (int)_offs++] = (byte)value;
        return 0;
    }

    private int WriteByteAtEnd(uint value)
    {
        if (_offs + _endOffs >= _storage)
        {
            return -1;
        }

        _buf[_base + (int)(_storage - ++_endOffs)] = (byte)value;
        return 0;
    }

    private void CarryOut(int c)
    {
        if (c != SymMax)
        {
            var carry = c >> SymBits;
            if (_rem >= 0)
            {
                Error |= WriteByte((uint)(_rem + carry));
            }

            if (_ext > 0)
            {
                var sym = (SymMax + (uint)carry) & SymMax;
                do
                {
                    Error |= WriteByte(sym);
                }
                while (--_ext > 0);
            }

            _rem = c & (int)SymMax;
        }
        else
        {
            _ext++;
        }
    }

    private void EncNormalize()
    {
        while (_rng <= CodeBot)
        {
            CarryOut((int)(_val >> CodeShift));
            _val = (_val << SymBits) & (CodeTop - 1);
            _rng <<= SymBits;
            _nbitsTotal += SymBits;
        }
    }

    public void Encode(uint fl, uint fh, uint ft)
    {
        var r = _rng / ft;
        if (fl > 0)
        {
            _val += _rng - (r * (ft - fl));
            _rng = r * (fh - fl);
        }
        else
        {
            _rng -= r * (ft - fh);
        }

        EncNormalize();
    }

    public void EncodeBin(uint fl, uint fh, int bits)
    {
        var r = _rng >> bits;
        if (fl > 0)
        {
            _val += _rng - (r * ((1u << bits) - fl));
            _rng = r * (fh - fl);
        }
        else
        {
            _rng -= r * ((1u << bits) - fh);
        }

        EncNormalize();
    }

    public void EncodeBitLogp(bool value, int logp)
    {
        var r = _rng;
        var l = _val;
        var s = r >> logp;
        r -= s;
        if (value)
        {
            _val = l + r;
        }

        _rng = value ? s : r;
        EncNormalize();
    }

    public void EncodeIcdf(int s, ReadOnlySpan<byte> icdf, int ftb)
    {
        var r = _rng >> ftb;
        if (s > 0)
        {
            _val += _rng - (r * icdf[s - 1]);
            _rng = r * (uint)(icdf[s - 1] - icdf[s]);
        }
        else
        {
            _rng -= r * icdf[s];
        }

        EncNormalize();
    }

    public void EncodeIcdf16(int s, ReadOnlySpan<ushort> icdf, int ftb)
    {
        var r = _rng >> ftb;
        if (s > 0)
        {
            _val += _rng - (r * icdf[s - 1]);
            _rng = r * (uint)(icdf[s - 1] - icdf[s]);
        }
        else
        {
            _rng -= r * icdf[s];
        }

        EncNormalize();
    }

    public void EncodeUInt(uint fl, uint ft)
    {
        ft--;
        var ftb = Ilog(ft);
        if (ftb > UintBits)
        {
            ftb -= UintBits;
            var ft1 = (ft >> ftb) + 1;
            var fl1 = fl >> ftb;
            Encode(fl1, fl1 + 1, ft1);
            EncodeBits(fl & ((1u << ftb) - 1u), ftb);
        }
        else
        {
            Encode(fl, fl + 1, ft + 1);
        }
    }

    public void EncodeBits(uint fl, int bits)
    {
        var window = _endWindow;
        var used = _nendBits;
        if (used + bits > WindowSize)
        {
            do
            {
                Error |= WriteByteAtEnd(window & SymMax);
                window >>= SymBits;
                used -= SymBits;
            }
            while (used >= SymBits);
        }

        window |= fl << used;
        used += bits;
        _endWindow = window;
        _nendBits = used;
        _nbitsTotal += bits;
    }

    public void PatchInitialBits(uint value, int nbits)
    {
        var shift = SymBits - nbits;
        var mask = ((1u << nbits) - 1) << shift;
        if (_offs > 0)
        {
            _buf[_base] = (byte)((_buf[_base] & ~mask) | (value << shift));
        }
        else if (_rem >= 0)
        {
            _rem = (int)(((uint)_rem & ~mask) | (value << shift));
        }
        else if (_rng <= (CodeTop >> nbits))
        {
            _val = (_val & ~(mask << CodeShift)) | (value << (CodeShift + shift));
        }
        else
        {
            Error = -1;
        }
    }

    public void Shrink(uint size)
    {
        Array.Copy(_buf, _base + (int)(_storage - _endOffs), _buf, _base + (int)(size - _endOffs), (int)_endOffs);
        _storage = size;
    }

    public void Done()
    {
        var l = CodeBits - Ilog(_rng);
        var msk = (CodeTop - 1) >> l;
        var end = (_val + msk) & ~msk;
        if ((end | msk) >= _val + _rng)
        {
            l++;
            msk >>= 1;
            end = (_val + msk) & ~msk;
        }

        while (l > 0)
        {
            CarryOut((int)(end >> CodeShift));
            end = (end << SymBits) & (CodeTop - 1);
            l -= SymBits;
        }

        if (_rem >= 0 || _ext > 0)
        {
            CarryOut(0);
        }

        var window = _endWindow;
        var used = _nendBits;
        while (used >= SymBits)
        {
            Error |= WriteByteAtEnd(window & SymMax);
            window >>= SymBits;
            used -= SymBits;
        }

        if (Error == 0)
        {
            Array.Clear(_buf, _base + (int)_offs, (int)(_storage - _offs - _endOffs));
            if (used > 0)
            {
                if (_endOffs >= _storage)
                {
                    Error = -1;
                }
                else
                {
                    l = -l;
                    if (_offs + _endOffs >= _storage && l < used)
                    {
                        window &= (1u << l) - 1;
                        Error = -1;
                    }

                    _buf[_base + (int)(_storage - _endOffs - 1)] |= (byte)window;
                }
            }
        }
    }
}
