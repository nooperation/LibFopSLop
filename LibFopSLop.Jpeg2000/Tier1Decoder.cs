// Port of OpenJPEG t1.c (decoder: code-block passes, dequantisation) and mqc.c / mqc_inl.h (MQ and raw
// decoders) (see docs/jpeg2000-upstream.md).
// Copyright (c) 2002-2014, Universite catholique de Louvain (UCL), Belgium, and the OpenJPEG contributors.
// SPDX-License-Identifier: BSD-2-Clause (see LICENSE-OpenJPEG.txt)

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace LibFopSLop.Jpeg2000;

/// <summary>opj_mqc_t decoder registers; kept as a local struct so the JIT can enregister the fields.</summary>
internal unsafe struct MqDecoder
{
    public uint A;
    public uint C;
    public uint Ct;
    public byte* Bp;
}

/// <summary>One MQ probability state (mqc_states entry).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct MqcState
{
    public uint Qeval;
    public byte Mps;
    public byte Nmps;
    public byte Nlps;
    public byte Padding;
}

/// <summary>opj_t1_t (decoder). One instance per thread; buffers are pinned and reused.</summary>
internal sealed unsafe class Tier1Decoder
{
    // Flag layout of one 32-bit word = a 4-row column of the stripe (t1.h).
    private const uint Sigma0 = 1u << 0;
    private const uint Sigma1 = 1u << 1;
    private const uint Sigma2 = 1u << 2;
    private const uint Sigma3 = 1u << 3;
    private const uint Sigma4 = 1u << 4;
    private const uint Sigma5 = 1u << 5;
    private const uint Sigma6 = 1u << 6;
    private const uint Sigma7 = 1u << 7;
    private const uint Sigma8 = 1u << 8;
    private const uint Sigma15 = 1u << 15;
    private const uint Sigma16 = 1u << 16;
    private const uint Sigma17 = 1u << 17;
    private const int Chi0I = 18;
    private const int Chi1I = 19;
    private const int Chi2I = 22;
    private const int Chi5I = 31;
    private const uint Mu0 = 1u << 20;
    private const uint Pi0 = 1u << 21;
    private const uint Pi1 = 1u << 24;
    private const uint Pi2 = 1u << 27;
    private const uint Pi3 = 1u << 30;
    private const uint SigmaNeighbours = Sigma0 | Sigma1 | Sigma2 | Sigma3 | Sigma5 | Sigma6 | Sigma7 | Sigma8;
    private const uint SigmaThis = Sigma4;
    private const uint MuThis = Mu0;
    private const uint PiThis = Pi0;
    private const uint PiAll = Pi0 | Pi1 | Pi2 | Pi3;

    private const int CtxNoZc = 0;
    private const int CtxNoSc = 9;
    private const int CtxNoMag = 14;
    private const int CtxNoAgg = 17;
    private const int CtxNoUni = 18;
    private const int NumCtxs = 19;

    private static readonly MqcState* s_states = CreateStates();
    private static readonly byte* s_lutZc = Pin(T1Luts.LutCtxnoZc);
    private static readonly byte* s_lutSc = Pin(T1Luts.LutCtxnoSc);
    private static readonly byte* s_lutSpb = Pin(T1Luts.LutSpb);

    private static MqcState* CreateStates()
    {
        var states = (MqcState*)NativeMemory.AlignedAlloc((nuint)(sizeof(MqcState) * MqcStates.Count), 64);
        for (var i = 0; i < MqcStates.Count; i++)
        {
            states[i] = new MqcState
            {
                Qeval = MqcStates.Qeval[i],
                Mps = MqcStates.Mps[i],
                Nmps = MqcStates.Nmps[i],
                Nlps = MqcStates.Nlps[i],
            };
        }
        return states;
    }

    private static byte* Pin(ReadOnlySpan<byte> table)
    {
        var copy = (byte*)NativeMemory.AlignedAlloc((nuint)table.Length, 64);
        table.CopyTo(new Span<byte>(copy, table.Length));
        return copy;
    }

    // Code-block sample and flag buffers: w <= 1024, h <= 1024, w * h <= 4096.
    private const int MaxSamples = 4096;
    // (w + 2) * ((h + 3) / 4 + 2) peaks at 1026 * 3 = 3078 under w * h <= 4096, w, h <= 1024.
    private const int MaxFlags = 4096;
    private readonly int[] _dataArray = GC.AllocateArray<int>(MaxSamples, pinned: true);
    private readonly uint[] _flagsArray = GC.AllocateArray<uint>(MaxFlags, pinned: true);
    private readonly byte[] _ctxArray = GC.AllocateArray<byte>(32, pinned: true);
    private byte[] _cblkBuffer = GC.AllocateUninitializedArray<byte>(8192, pinned: true);
    private readonly int* _data;
    private readonly uint* _flags;
    private readonly byte* _ctxs;
    private uint _w;
    private uint _h;
    private byte* _lutZcOrient;
    private MqDecoder _mqc;

    public Tier1Decoder()
    {
        _data = (int*)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(_dataArray));
        _flags = (uint*)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(_flagsArray));
        _ctxs = (byte*)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(_ctxArray));
    }

    /// <summary>opj_t1_allocate_buffers.</summary>
    private void AllocateBuffers(uint w, uint h)
    {
        if (w > 1024 || h > 1024 || w * h > MaxSamples)
        {
            throw new Jpeg2000Exception("Invalid code-block size.");
        }
        new Span<int>(_data, (int)(w * h)).Clear();

        var flagsStride = w + 2;
        var flagsHeight = (h + 3) / 4;
        var flagsSize = (flagsHeight + 2) * flagsStride;
        var flags = _flags;
        new Span<uint>(flags, (int)flagsSize).Clear();
        new Span<uint>(flags, (int)flagsStride).Fill(PiAll);
        new Span<uint>(flags + (flagsHeight + 1) * flagsStride, (int)flagsStride).Fill(PiAll);
        if (h % 4 != 0)
        {
            uint v = h % 4 == 1 ? Pi1 | Pi2 | Pi3 : h % 4 == 2 ? Pi2 | Pi3 : Pi3;
            new Span<uint>(flags + flagsHeight * flagsStride, (int)flagsStride).Fill(v);
        }
        _w = w;
        _h = h;
    }

    /// <summary>opj_mqc_resetstates + the three opj_mqc_setstate calls of opj_t1_decode_cblk.</summary>
    private void ResetStates()
    {
        new Span<byte>(_ctxs, NumCtxs).Clear();
        _ctxs[CtxNoUni] = 46 * 2;
        _ctxs[CtxNoAgg] = 3 * 2;
        _ctxs[CtxNoZc] = 4 * 2;
    }

    /// <summary>opj_t1_decode_cblk.</summary>
    public void DecodeCodeBlock(CodeBlock cblk, uint orient, uint roiShift, uint cblkSty, byte* tileData, bool checkPterm)
    {
        _lutZcOrient = s_lutZc + (orient << 9);
        AllocateBuffers((uint)(cblk.X1 - cblk.X0), (uint)(cblk.Y1 - cblk.Y0));

        var bpnoPlusOne = (int)(roiShift + cblk.NumBps);
        if (bpnoPlusOne >= 31)
        {
            throw new Jpeg2000Exception("opj_t1_decode_cblk(): unsupported bpno_plus_one >= 31.");
        }
        var passType = 2u;
        ResetStates();
        if (cblk.Corrupted || cblk.NumChunks == 0)
        {
            return;
        }

        // Concatenate the chunks; two spare bytes hold the synthetic 0xFFFF end marker.
        uint cblkLength = 0;
        for (var i = 0; i < cblk.NumChunks; i++)
        {
            cblkLength += cblk.Chunks[i].Len;
        }
        if (_cblkBuffer.Length < cblkLength + J2k.CodeBlockDataExtra)
        {
            _cblkBuffer = GC.AllocateUninitializedArray<byte>((int)cblkLength + J2k.CodeBlockDataExtra + 1024, pinned: true);
        }
        var cblkData = (byte*)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(_cblkBuffer));
        uint offset = 0;
        for (var i = 0; i < cblk.NumChunks; i++)
        {
            var chunk = cblk.Chunks[i];
            Buffer.MemoryCopy(tileData + chunk.Offset, cblkData + offset, chunk.Len, chunk.Len);
            offset += chunk.Len;
        }
        cblkData[cblkLength] = 0;
        cblkData[cblkLength + 1] = 0;

        uint dataIndex = 0;
        for (var segNo = 0; segNo < cblk.RealNumSegs; segNo++)
        {
            ref var seg = ref cblk.Segs[segNo];
            if ((ulong)dataIndex + seg.Len > cblkLength)
            {
                // Inconsistent segment lengths: upstream would read past the buffer; stop here instead.
                break;
            }
            var raw = bpnoPlusOne <= (int)cblk.NumBps - 4 && passType < 2 && (cblkSty & J2k.CblkStyLazy) != 0;

            // opj_mqc_init_dec_common: write the 0xFFFF marker after the segment (restored below).
            var end = cblkData + dataIndex + seg.Len;
            var backup0 = end[0];
            var backup1 = end[1];
            end[0] = 0xff;
            end[1] = 0xff;
            if (raw)
            {
                // opj_mqc_raw_init_dec
                _mqc.Bp = cblkData + dataIndex;
                _mqc.C = 0;
                _mqc.Ct = 0;
            }
            else
            {
                // opj_mqc_init_dec
                _mqc.Bp = cblkData + dataIndex;
                _mqc.C = seg.Len == 0 ? 0xffu << 16 : (uint)(*_mqc.Bp << 16);
                ByteIn(ref _mqc);
                _mqc.C <<= 7;
                _mqc.Ct -= 7;
                _mqc.A = 0x8000;
            }
            dataIndex += seg.Len;

            for (var passNo = 0; passNo < seg.RealNumPasses && bpnoPlusOne >= 1; passNo++)
            {
                switch (passType)
                {
                    case 0:
                        if (raw)
                        {
                            SigPassRaw(bpnoPlusOne, cblkSty);
                        }
                        else
                        {
                            SigPassMqc(bpnoPlusOne, cblkSty);
                        }
                        break;
                    case 1:
                        if (raw)
                        {
                            RefPassRaw(bpnoPlusOne);
                        }
                        else
                        {
                            RefPassMqc(bpnoPlusOne);
                        }
                        break;
                    case 2:
                        CleanPass(bpnoPlusOne, cblkSty);
                        break;
                }
                if ((cblkSty & J2k.CblkStyReset) != 0 && !raw)
                {
                    ResetStates();
                }
                if (++passType == 3)
                {
                    passType = 0;
                    bpnoPlusOne--;
                }
            }

            // opq_mqc_finish_dec
            end[0] = backup0;
            end[1] = backup1;
        }
        _ = checkPterm; // upstream only emits warnings for PTERM checks
    }

    // ---- MQ decoder (mqc_inl.h macros) ----

    /// <summary>opj_mqc_bytein_macro.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ByteIn(ref MqDecoder mqc)
    {
        uint next = mqc.Bp[1];
        if (*mqc.Bp == 0xff)
        {
            if (next > 0x8f)
            {
                mqc.C += 0xff00;
                mqc.Ct = 8;
            }
            else
            {
                mqc.Bp++;
                mqc.C += next << 9;
                mqc.Ct = 7;
            }
        }
        else
        {
            mqc.Bp++;
            mqc.C += next << 8;
            mqc.Ct = 8;
        }
    }

    /// <summary>opj_mqc_renormd_macro.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void RenormD(ref MqDecoder mqc)
    {
        do
        {
            if (mqc.Ct == 0)
            {
                ByteIn(ref mqc);
            }
            mqc.A <<= 1;
            mqc.C <<= 1;
            mqc.Ct--;
        }
        while (mqc.A < 0x8000);
    }

    /// <summary>opj_mqc_decode_macro: decodes one symbol with the context whose state index lives at <paramref name="ctx"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Decode(ref MqDecoder mqc, byte* ctx)
    {
        var state = s_states + *ctx;
        var qeval = state->Qeval;
        uint d;
        mqc.A -= qeval;
        if ((mqc.C >> 16) < qeval)
        {
            // opj_mqc_lpsexchange_macro
            if (mqc.A < qeval)
            {
                d = state->Mps;
                *ctx = state->Nmps;
            }
            else
            {
                d = 1u - state->Mps;
                *ctx = state->Nlps;
            }
            mqc.A = qeval;
            RenormD(ref mqc);
        }
        else
        {
            mqc.C -= qeval << 16;
            if ((mqc.A & 0x8000) == 0)
            {
                // opj_mqc_mpsexchange_macro
                if (mqc.A < qeval)
                {
                    d = 1u - state->Mps;
                    *ctx = state->Nlps;
                }
                else
                {
                    d = state->Mps;
                    *ctx = state->Nmps;
                }
                RenormD(ref mqc);
            }
            else
            {
                d = state->Mps;
            }
        }
        return d;
    }

    /// <summary>opj_mqc_raw_decode.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint RawDecode(ref MqDecoder mqc)
    {
        if (mqc.Ct == 0)
        {
            if (mqc.C == 0xff)
            {
                if (*mqc.Bp > 0x8f)
                {
                    mqc.C = 0xff;
                    mqc.Ct = 8;
                }
                else
                {
                    mqc.C = *mqc.Bp;
                    mqc.Bp++;
                    mqc.Ct = 7;
                }
            }
            else
            {
                mqc.C = *mqc.Bp;
                mqc.Bp++;
                mqc.Ct = 8;
            }
        }
        mqc.Ct--;
        return (mqc.C >> (int)mqc.Ct) & 1u;
    }

    // ---- context helpers ----

    /// <summary>opj_t1_getctxtno_sc_or_spb_index.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint ScOrSpbIndex(uint fX, uint pfX, uint nfX, int ci)
    {
        var lu = (fX >> (ci * 3)) & (Sigma1 | Sigma3 | Sigma5 | Sigma7);
        lu |= (pfX >> (Chi1I + ci * 3)) & (1u << 0);
        lu |= (nfX >> (Chi1I - 2 + ci * 3)) & (1u << 2);
        if (ci == 0)
        {
            lu |= (fX >> (Chi0I - 4)) & (1u << 4);
        }
        else
        {
            lu |= (fX >> (Chi1I - 4 + (ci - 1) * 3)) & (1u << 4);
        }
        lu |= (fX >> (Chi2I - 6 + ci * 3)) & (1u << 6);
        return lu;
    }

    /// <summary>opj_t1_getctxno_mag.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int CtxNoMagFor(uint f)
    {
        var tmp = (f & SigmaNeighbours) != 0 ? CtxNoMag + 1 : CtxNoMag;
        return (f & Mu0) != 0 ? CtxNoMag + 2 : tmp;
    }

    /// <summary>opj_t1_update_flags_macro.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void UpdateFlags(ref uint flags, uint* flagsp, int ci, uint s, uint stride, bool vsc)
    {
        flagsp[-1] |= Sigma5 << (3 * ci);
        flags |= ((s << Chi1I) | Sigma4) << (3 * ci);
        flagsp[1] |= Sigma3 << (3 * ci);
        if (ci == 0 && !vsc)
        {
            var north = flagsp - stride;
            *north |= (s << Chi5I) | Sigma16;
            north[-1] |= Sigma17;
            north[1] |= Sigma15;
        }
        if (ci == 3)
        {
            var south = flagsp + stride;
            *south |= (s << Chi0I) | Sigma1;
            south[-1] |= Sigma2;
            south[1] |= Sigma0;
        }
    }

    // ---- significance propagation pass ----

    /// <summary>opj_t1_dec_sigpass_step_mqc_macro.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void SigPassStepMqc(ref uint flags, uint* flagsp, uint flagsStride, int* data, uint dataStride, int ci, ref MqDecoder mqc, int onePlusHalf, bool vsc)
    {
        if ((flags & ((SigmaThis | PiThis) << (ci * 3))) == 0 && (flags & (SigmaNeighbours << (ci * 3))) != 0)
        {
            var ctxt1 = _lutZcOrient[(flags >> (ci * 3)) & SigmaNeighbours];
            var v = Decode(ref mqc, _ctxs + ctxt1);
            if (v != 0)
            {
                var lu = ScOrSpbIndex(flags, flagsp[-1], flagsp[1], ci);
                var ctxt2 = s_lutSc[lu];
                var spb = s_lutSpb[lu];
                v = Decode(ref mqc, _ctxs + ctxt2) ^ spb;
                data[ci * dataStride] = v != 0 ? -onePlusHalf : onePlusHalf;
                UpdateFlags(ref flags, flagsp, ci, v, flagsStride, vsc);
            }
            flags |= PiThis << (ci * 3);
        }
    }

    /// <summary>opj_t1_dec_sigpass_mqc (generic form of the 64x64/generic, vsc/novsc variants).</summary>
    private void SigPassMqc(int bpno, uint cblkSty)
    {
        var vsc = (cblkSty & J2k.CblkStyVsc) != 0;
        var w = _w;
        var h = _h;
        var flagsStride = w + 2;
        var data = _data;
        var flagsp = _flags + flagsStride + 1;
        var one = 1 << bpno;
        var half = one >> 1;
        var onePlusHalf = one | half;
        var mqc = _mqc;
        uint k;
        for (k = 0; k < (h & ~3u); k += 4, data += 3 * w, flagsp += 2)
        {
            for (var i = 0u; i < w; ++i, ++data, ++flagsp)
            {
                var flags = *flagsp;
                if (flags != 0)
                {
                    SigPassStepMqc(ref flags, flagsp, flagsStride, data, w, 0, ref mqc, onePlusHalf, vsc);
                    SigPassStepMqc(ref flags, flagsp, flagsStride, data, w, 1, ref mqc, onePlusHalf, false);
                    SigPassStepMqc(ref flags, flagsp, flagsStride, data, w, 2, ref mqc, onePlusHalf, false);
                    SigPassStepMqc(ref flags, flagsp, flagsStride, data, w, 3, ref mqc, onePlusHalf, false);
                    *flagsp = flags;
                }
            }
        }
        if (k < h)
        {
            for (var i = 0u; i < w; ++i, ++data, ++flagsp)
            {
                for (var j = 0u; j < h - k; ++j)
                {
                    // opj_t1_dec_sigpass_step_mqc works on *flagsp directly.
                    var flags = *flagsp;
                    SigPassStepMqcAny(ref flags, flagsp, flagsStride, data + j * w, (int)j, ref mqc, onePlusHalf, vsc);
                    *flagsp = flags;
                }
            }
        }
        _mqc = mqc;
    }

    private void SigPassStepMqcAny(ref uint flags, uint* flagsp, uint flagsStride, int* data, int ci, ref MqDecoder mqc, int onePlusHalf, bool vsc)
    {
        switch (ci)
        {
            case 0:
                SigPassStepMqc(ref flags, flagsp, flagsStride, data, 0, 0, ref mqc, onePlusHalf, vsc);
                break;
            case 1:
                SigPassStepMqc(ref flags, flagsp, flagsStride, data, 0, 1, ref mqc, onePlusHalf, vsc);
                break;
            case 2:
                SigPassStepMqc(ref flags, flagsp, flagsStride, data, 0, 2, ref mqc, onePlusHalf, vsc);
                break;
            default:
                SigPassStepMqc(ref flags, flagsp, flagsStride, data, 0, 3, ref mqc, onePlusHalf, vsc);
                break;
        }
    }

    /// <summary>opj_t1_dec_sigpass_step_raw.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SigPassStepRaw(uint* flagsp, int* datap, int onePlusHalf, bool vsc, int ci, uint stride, ref MqDecoder mqc)
    {
        var flags = *flagsp;
        if ((flags & ((SigmaThis | PiThis) << (ci * 3))) == 0 && (flags & (SigmaNeighbours << (ci * 3))) != 0)
        {
            if (RawDecode(ref mqc) != 0)
            {
                var v = RawDecode(ref mqc);
                *datap = v != 0 ? -onePlusHalf : onePlusHalf;
                UpdateFlags(ref *flagsp, flagsp, ci, v, stride, vsc);
            }
            *flagsp |= PiThis << (ci * 3);
        }
    }

    /// <summary>opj_t1_dec_sigpass_raw.</summary>
    private void SigPassRaw(int bpno, uint cblkSty)
    {
        var vsc = (cblkSty & J2k.CblkStyVsc) != 0;
        var w = _w;
        var h = _h;
        var stride = w + 2;
        var data = _data;
        var flagsp = _flags + stride + 1;
        var one = 1 << bpno;
        var half = one >> 1;
        var onePlusHalf = one | half;
        var mqc = _mqc;
        uint k;
        for (k = 0; k < (h & ~3u); k += 4, flagsp += 2, data += 3 * w)
        {
            for (var i = 0u; i < w; ++i, ++flagsp, ++data)
            {
                if (*flagsp != 0)
                {
                    SigPassStepRaw(flagsp, data, onePlusHalf, vsc, 0, stride, ref mqc);
                    SigPassStepRaw(flagsp, data + w, onePlusHalf, false, 1, stride, ref mqc);
                    SigPassStepRaw(flagsp, data + 2 * w, onePlusHalf, false, 2, stride, ref mqc);
                    SigPassStepRaw(flagsp, data + 3 * w, onePlusHalf, false, 3, stride, ref mqc);
                }
            }
        }
        if (k < h)
        {
            for (var i = 0u; i < w; ++i, ++flagsp, ++data)
            {
                for (var j = 0u; j < h - k; ++j)
                {
                    switch (j)
                    {
                        case 0:
                            SigPassStepRaw(flagsp, data, onePlusHalf, vsc, 0, stride, ref mqc);
                            break;
                        case 1:
                            SigPassStepRaw(flagsp, data + w, onePlusHalf, vsc, 1, stride, ref mqc);
                            break;
                        default:
                            SigPassStepRaw(flagsp, data + 2 * w, onePlusHalf, vsc, 2, stride, ref mqc);
                            break;
                    }
                }
            }
        }
        _mqc = mqc;
    }

    // ---- magnitude refinement pass ----

    /// <summary>opj_t1_dec_refpass_step_mqc_macro.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void RefPassStepMqc(ref uint flags, int* data, uint dataStride, int ci, ref MqDecoder mqc, int posHalf)
    {
        if ((flags & ((SigmaThis | PiThis) << (ci * 3))) == (SigmaThis << (ci * 3)))
        {
            var ctxt = CtxNoMagFor(flags >> (ci * 3));
            var v = Decode(ref mqc, _ctxs + ctxt);
            ref var sample = ref data[ci * dataStride];
            sample += (v ^ (sample < 0 ? 1u : 0u)) != 0 ? posHalf : -posHalf;
            flags |= MuThis << (ci * 3);
        }
    }

    /// <summary>opj_t1_dec_refpass_mqc.</summary>
    private void RefPassMqc(int bpno)
    {
        var w = _w;
        var h = _h;
        var flagsStride = w + 2;
        var data = _data;
        var flagsp = _flags + flagsStride + 1;
        var one = 1 << bpno;
        var posHalf = one >> 1;
        var mqc = _mqc;
        uint k;
        for (k = 0; k < (h & ~3u); k += 4, data += 3 * w, flagsp += 2)
        {
            for (var i = 0u; i < w; ++i, ++data, ++flagsp)
            {
                var flags = *flagsp;
                if (flags != 0)
                {
                    RefPassStepMqc(ref flags, data, w, 0, ref mqc, posHalf);
                    RefPassStepMqc(ref flags, data, w, 1, ref mqc, posHalf);
                    RefPassStepMqc(ref flags, data, w, 2, ref mqc, posHalf);
                    RefPassStepMqc(ref flags, data, w, 3, ref mqc, posHalf);
                    *flagsp = flags;
                }
            }
        }
        if (k < h)
        {
            for (var i = 0u; i < w; ++i, ++data, ++flagsp)
            {
                for (var j = 0u; j < h - k; ++j)
                {
                    var flags = *flagsp;
                    switch (j)
                    {
                        case 0:
                            RefPassStepMqc(ref flags, data, 0, 0, ref mqc, posHalf);
                            break;
                        case 1:
                            RefPassStepMqc(ref flags, data + w, 0, 1, ref mqc, posHalf);
                            break;
                        default:
                            RefPassStepMqc(ref flags, data + 2 * w, 0, 2, ref mqc, posHalf);
                            break;
                    }
                    *flagsp = flags;
                }
            }
        }
        _mqc = mqc;
    }

    /// <summary>opj_t1_dec_refpass_step_raw.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void RefPassStepRaw(uint* flagsp, int* datap, int posHalf, int ci, ref MqDecoder mqc)
    {
        if ((*flagsp & ((SigmaThis | PiThis) << (ci * 3))) == (SigmaThis << (ci * 3)))
        {
            var v = RawDecode(ref mqc);
            *datap += (v ^ (*datap < 0 ? 1u : 0u)) != 0 ? posHalf : -posHalf;
            *flagsp |= MuThis << (ci * 3);
        }
    }

    /// <summary>opj_t1_dec_refpass_raw.</summary>
    private void RefPassRaw(int bpno)
    {
        var w = _w;
        var h = _h;
        var stride = w + 2;
        var data = _data;
        var flagsp = _flags + stride + 1;
        var one = 1 << bpno;
        var posHalf = one >> 1;
        var mqc = _mqc;
        uint k;
        for (k = 0; k < (h & ~3u); k += 4, flagsp += 2, data += 3 * w)
        {
            for (var i = 0u; i < w; ++i, ++flagsp, ++data)
            {
                if (*flagsp != 0)
                {
                    RefPassStepRaw(flagsp, data, posHalf, 0, ref mqc);
                    RefPassStepRaw(flagsp, data + w, posHalf, 1, ref mqc);
                    RefPassStepRaw(flagsp, data + 2 * w, posHalf, 2, ref mqc);
                    RefPassStepRaw(flagsp, data + 3 * w, posHalf, 3, ref mqc);
                }
            }
        }
        if (k < h)
        {
            for (var i = 0u; i < w; ++i, ++flagsp, ++data)
            {
                for (var j = 0u; j < h - k; ++j)
                {
                    switch (j)
                    {
                        case 0:
                            RefPassStepRaw(flagsp, data, posHalf, 0, ref mqc);
                            break;
                        case 1:
                            RefPassStepRaw(flagsp, data + w, posHalf, 1, ref mqc);
                            break;
                        default:
                            RefPassStepRaw(flagsp, data + 2 * w, posHalf, 2, ref mqc);
                            break;
                    }
                }
            }
        }
        _mqc = mqc;
    }

    // ---- cleanup pass ----

    /// <summary>opj_t1_dec_clnpass_step_macro.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void CleanPassStep(bool checkFlags, bool partial, ref uint flags, uint* flagsp, uint flagsStride, int* data, uint dataStride, int ci, ref MqDecoder mqc, int onePlusHalf, bool vsc)
    {
        if (!checkFlags || (flags & ((SigmaThis | PiThis) << (ci * 3))) == 0)
        {
            if (!partial)
            {
                var ctxt1 = _lutZcOrient[(flags >> (ci * 3)) & SigmaNeighbours];
                if (Decode(ref mqc, _ctxs + ctxt1) == 0)
                {
                    return;
                }
            }
            var lu = ScOrSpbIndex(flags, flagsp[-1], flagsp[1], ci);
            var v = Decode(ref mqc, _ctxs + s_lutSc[lu]) ^ s_lutSpb[lu];
            data[ci * dataStride] = v != 0 ? -onePlusHalf : onePlusHalf;
            UpdateFlags(ref flags, flagsp, ci, v, flagsStride, vsc);
        }
    }

    /// <summary>opj_t1_dec_clnpass + opj_t1_dec_clnpass_check_segsym.</summary>
    private void CleanPass(int bpno, uint cblkSty)
    {
        var vsc = (cblkSty & J2k.CblkStyVsc) != 0;
        var w = _w;
        var h = _h;
        var flagsStride = w + 2;
        var data = _data;
        var flagsp = _flags + flagsStride + 1;
        var one = 1 << bpno;
        var half = one >> 1;
        var onePlusHalf = one | half;
        var mqc = _mqc;
        var ctxs = _ctxs;
        uint k;
        for (k = 0; k < (h & ~3u); k += 4, data += 3 * w, flagsp += 2)
        {
            for (var i = 0u; i < w; ++i, ++data, ++flagsp)
            {
                var flags = *flagsp;
                if (flags == 0)
                {
                    if (Decode(ref mqc, ctxs + CtxNoAgg) == 0)
                    {
                        continue;
                    }
                    var runLength = Decode(ref mqc, ctxs + CtxNoUni);
                    runLength = (runLength << 1) | Decode(ref mqc, ctxs + CtxNoUni);
                    switch (runLength)
                    {
                        case 0:
                            CleanPassStep(false, true, ref flags, flagsp, flagsStride, data, w, 0, ref mqc, onePlusHalf, vsc);
                            CleanPassStep(false, false, ref flags, flagsp, flagsStride, data, w, 1, ref mqc, onePlusHalf, false);
                            CleanPassStep(false, false, ref flags, flagsp, flagsStride, data, w, 2, ref mqc, onePlusHalf, false);
                            CleanPassStep(false, false, ref flags, flagsp, flagsStride, data, w, 3, ref mqc, onePlusHalf, false);
                            break;
                        case 1:
                            CleanPassStep(false, true, ref flags, flagsp, flagsStride, data, w, 1, ref mqc, onePlusHalf, false);
                            CleanPassStep(false, false, ref flags, flagsp, flagsStride, data, w, 2, ref mqc, onePlusHalf, false);
                            CleanPassStep(false, false, ref flags, flagsp, flagsStride, data, w, 3, ref mqc, onePlusHalf, false);
                            break;
                        case 2:
                            CleanPassStep(false, true, ref flags, flagsp, flagsStride, data, w, 2, ref mqc, onePlusHalf, false);
                            CleanPassStep(false, false, ref flags, flagsp, flagsStride, data, w, 3, ref mqc, onePlusHalf, false);
                            break;
                        default:
                            CleanPassStep(false, true, ref flags, flagsp, flagsStride, data, w, 3, ref mqc, onePlusHalf, false);
                            break;
                    }
                }
                else
                {
                    CleanPassStep(true, false, ref flags, flagsp, flagsStride, data, w, 0, ref mqc, onePlusHalf, vsc);
                    CleanPassStep(true, false, ref flags, flagsp, flagsStride, data, w, 1, ref mqc, onePlusHalf, false);
                    CleanPassStep(true, false, ref flags, flagsp, flagsStride, data, w, 2, ref mqc, onePlusHalf, false);
                    CleanPassStep(true, false, ref flags, flagsp, flagsStride, data, w, 3, ref mqc, onePlusHalf, false);
                }
                *flagsp = flags & ~PiAll;
            }
        }
        if (k < h)
        {
            for (var i = 0u; i < w; ++i, ++flagsp, ++data)
            {
                for (var j = 0u; j < h - k; ++j)
                {
                    // opj_t1_dec_clnpass_step works on *flagsp directly.
                    var flags = *flagsp;
                    switch (j)
                    {
                        case 0:
                            CleanPassStep(true, false, ref flags, flagsp, flagsStride, data, 0, 0, ref mqc, onePlusHalf, vsc);
                            break;
                        case 1:
                            CleanPassStep(true, false, ref flags, flagsp, flagsStride, data + w, 0, 1, ref mqc, onePlusHalf, vsc);
                            break;
                        default:
                            CleanPassStep(true, false, ref flags, flagsp, flagsStride, data + 2 * w, 0, 2, ref mqc, onePlusHalf, vsc);
                            break;
                    }
                    *flagsp = flags;
                }
                *flagsp &= ~PiAll;
            }
        }

        if ((cblkSty & J2k.CblkStySegSym) != 0)
        {
            // The segmentation symbol is decoded and ignored (upstream does not act on a bad symbol either).
            _ = Decode(ref mqc, ctxs + CtxNoUni);
            _ = Decode(ref mqc, ctxs + CtxNoUni);
            _ = Decode(ref mqc, ctxs + CtxNoUni);
            _ = Decode(ref mqc, ctxs + CtxNoUni);
        }
        _mqc = mqc;
    }

    // ---- dequantisation and copy into the tile (opj_t1_clbl_decode_processor, whole-tile path) ----

    /// <summary>Applies the ROI shift and writes the decoded block into the tile buffer (int for 5/3, float for 9/7).</summary>
    public void WriteToTile(int roiShift, uint qmfbId, float bandStepSize, int* tiledp, uint tileW)
    {
        var datap = _data;
        var w = _w;
        var h = _h;
        var count = (int)(w * h);
        if (roiShift != 0)
        {
            if (roiShift >= 31)
            {
                new Span<int>(datap, count).Clear();
            }
            else
            {
                var thresh = 1 << roiShift;
                for (var i = 0; i < count; i++)
                {
                    var val = datap[i];
                    var mag = Math.Abs(val);
                    if (mag >= thresh)
                    {
                        mag >>= roiShift;
                        datap[i] = val < 0 ? -mag : mag;
                    }
                }
            }
        }

        if (qmfbId == 1)
        {
            // Truncating division by two (C semantics: -83 / 2 = -41).
            for (var j = 0u; j < h; j++)
            {
                var src = datap + j * w;
                var dst = tiledp + (long)j * tileW;
                var i = 0u;
                if (Vector128.IsHardwareAccelerated)
                {
                    for (; i + 4 <= w; i += 4)
                    {
                        var v = Vector128.Load(src + i);
                        v += Vector128.ShiftRightLogical(v, 31);
                        Vector128.ShiftRightArithmetic(v, 1).Store(dst + i);
                    }
                }
                for (; i < w; i++)
                {
                    dst[i] = src[i] / 2;
                }
            }
        }
        else
        {
            var stepSize = 0.5f * bandStepSize;
            for (var j = 0u; j < h; j++)
            {
                var src = datap + j * w;
                var dst = (float*)(tiledp + (long)j * tileW);
                var i = 0u;
                if (Vector128.IsHardwareAccelerated)
                {
                    var step = Vector128.Create(stepSize);
                    for (; i + 4 <= w; i += 4)
                    {
                        (Vector128.ConvertToSingle(Vector128.Load(src + i)) * step).Store(dst + i);
                    }
                }
                for (; i < w; i++)
                {
                    dst[i] = src[i] * stepSize;
                }
            }
        }
    }
}
