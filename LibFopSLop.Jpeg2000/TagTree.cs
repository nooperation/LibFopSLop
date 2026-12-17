// Port of OpenJPEG tgt.c and bio.c (decoder parts) (see docs/jpeg2000-upstream.md).
// Copyright (c) 2002-2014, Universite catholique de Louvain (UCL), Belgium, and the OpenJPEG contributors.
// SPDX-License-Identifier: BSD-2-Clause (see LICENSE-OpenJPEG.txt)

using System.Runtime.CompilerServices;

namespace LibFopSLop.Jpeg2000;

/// <summary>opj_bio_t: packet-header bit reader.</summary>
internal unsafe struct BitReader
{
    private byte* _start;
    private byte* _end;
    private byte* _bp;
    private uint _buf;
    private uint _ct;

    /// <summary>opj_bio_init_dec.</summary>
    public void Init(byte* bp, uint length)
    {
        _start = bp;
        _end = bp + length;
        _bp = bp;
        _buf = 0;
        _ct = 0;
    }

    /// <summary>opj_bio_bytein.</summary>
    private bool ByteIn()
    {
        _buf = (_buf << 8) & 0xffff;
        _ct = _buf == 0xff00 ? 7u : 8u;
        if (_bp >= _end)
        {
            return false;
        }
        _buf |= *_bp++;
        return true;
    }

    /// <summary>opj_bio_getbit (the bytein result is ignored upstream too).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private uint GetBit()
    {
        if (_ct == 0)
        {
            ByteIn();
        }
        _ct--;
        return (_buf >> (int)_ct) & 1;
    }

    /// <summary>opj_bio_read.</summary>
    public uint Read(uint n)
    {
        uint v = 0;
        for (var i = (int)n - 1; i >= 0; i--)
        {
            v |= GetBit() << i;
        }
        return v;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint ReadBit() => GetBit();

    /// <summary>opj_bio_inalign.</summary>
    public bool InAlign()
    {
        if ((_buf & 0xff) == 0xff)
        {
            if (!ByteIn())
            {
                return false;
            }
        }
        _ct = 0;
        return true;
    }

    /// <summary>opj_bio_numbytes.</summary>
    public readonly int NumBytes => (int)(_bp - _start);
}

/// <summary>opj_tgt_tree_t (decoder): nodes are stored in arrays and reused across precincts.</summary>
internal sealed class TagTree
{
    private int[] _parent = [];
    private int[] _value = [];
    private int[] _low = [];
    private int _numNodes;
    private readonly int[] _stack = new int[32];

    /// <summary>opj_tgt_create / opj_tgt_init: builds the tree topology for the given leaf grid.</summary>
    public void Init(uint numLeafsH, uint numLeafsV)
    {
        Span<int> nplh = stackalloc int[32];
        Span<int> nplv = stackalloc int[32];
        var numLevels = 0;
        nplh[0] = (int)numLeafsH;
        nplv[0] = (int)numLeafsV;
        var numNodes = 0;
        uint n;
        do
        {
            n = (uint)(nplh[numLevels] * nplv[numLevels]);
            nplh[numLevels + 1] = (nplh[numLevels] + 1) / 2;
            nplv[numLevels + 1] = (nplv[numLevels] + 1) / 2;
            numNodes += (int)n;
            ++numLevels;
        }
        while (n > 1);

        _numNodes = numNodes;
        if (numNodes == 0)
        {
            return;
        }
        if (_parent.Length < numNodes)
        {
            _parent = new int[numNodes];
            _value = new int[numNodes];
            _low = new int[numNodes];
        }

        var node = 0;
        var parentNode = (int)(numLeafsH * numLeafsV);
        var parentNode0 = parentNode;
        for (var i = 0; i < numLevels - 1; ++i)
        {
            for (var j = 0; j < nplv[i]; ++j)
            {
                var k = nplh[i];
                while (--k >= 0)
                {
                    _parent[node++] = parentNode;
                    if (--k >= 0)
                    {
                        _parent[node++] = parentNode;
                    }
                    ++parentNode;
                }
                if ((j & 1) != 0 || j == nplv[i] - 1)
                {
                    parentNode0 = parentNode;
                }
                else
                {
                    parentNode = parentNode0;
                    parentNode0 += nplh[i];
                }
            }
        }
        _parent[node] = -1;
        Reset();
    }

    /// <summary>opj_tgt_reset.</summary>
    public void Reset()
    {
        if (_numNodes == 0)
        {
            return;
        }
        _value.AsSpan(0, _numNodes).Fill(999);
        _low.AsSpan(0, _numNodes).Clear();
    }

    /// <summary>opj_tgt_decode.</summary>
    public uint Decode(ref BitReader bio, uint leafNo, int threshold)
    {
        var stack = _stack;
        var sp = 0;
        var node = (int)leafNo;
        while (_parent[node] >= 0)
        {
            stack[sp++] = node;
            node = _parent[node];
        }

        var low = 0;
        for (;;)
        {
            if (low > _low[node])
            {
                _low[node] = low;
            }
            else
            {
                low = _low[node];
            }

            while (low < threshold && low < _value[node])
            {
                if (bio.ReadBit() != 0)
                {
                    _value[node] = low;
                }
                else
                {
                    ++low;
                }
            }
            _low[node] = low;
            if (sp == 0)
            {
                break;
            }
            node = stack[--sp];
        }
        return _value[node] < threshold ? 1u : 0u;
    }
}
