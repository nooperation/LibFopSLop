// Port of OpenJPEG pi.c (decoder packet iterator) and t2.c (packet decoding) (see docs/jpeg2000-upstream.md).
// Copyright (c) 2002-2014, Universite catholique de Louvain (UCL), Belgium, and the OpenJPEG contributors.
// SPDX-License-Identifier: BSD-2-Clause (see LICENSE-OpenJPEG.txt)

namespace LibFopSLop.Jpeg2000;

internal sealed unsafe partial class J2kDecoder
{
    // opj_pi_iterator_t state shared by the progression loops.
    private short[] _include = [];
    private uint _includeSize;
    private uint _stepL;
    private uint _stepR;
    private uint _stepC;
    private uint _stepP;
    private uint[] _piParams = []; // per component, per resolution: pdx, pdy, pw, ph
    private uint _piTx0;
    private uint _piTy0;
    private uint _piTx1;
    private uint _piTy1;
    private bool[] _firstPassFailed = [];

    // Packet data cursor (opj_t2_decode_packets: l_current_data / p_max_len).
    private byte* _packetData;
    private uint _packetMaxLength;
    private byte* _packetHeaderData; // PPT merged buffer
    private byte* _tileDataBase; // chunk offsets are relative to this
    private uint _packetHeaderLength;

    private int PiIndex(int compNo, int resNo) => (compNo * J2k.MaxResolutionLevels + resNo) * 4;

    /// <summary>opj_t2_decode_packets with opj_pi_create_decode / opj_pi_next restructured as nested loops.</summary>
    private void DecodePackets(int tileNo, byte* data, uint length)
    {
        var tcp = _tcps[tileNo];
        _packetData = data;
        _packetMaxLength = length;
        _tileDataBase = data;
        MergePpt(tcp, out _packetHeaderData, out _packetHeaderLength);

        // opj_get_all_encoding_parameters
        var p = (uint)tileNo % _tw;
        var q = (uint)tileNo / _tw;
        var tx0 = _tx0 + p * _tdx;
        var ty0 = _ty0 + q * _tdy;
        _piTx0 = Math.Max(tx0, _imageX0);
        _piTx1 = Math.Min(IntMath.UIntAddSaturate(tx0, _tdx), _imageX1);
        _piTy0 = Math.Max(ty0, _imageY0);
        _piTy1 = Math.Min(IntMath.UIntAddSaturate(ty0, _tdy), _imageY1);
        uint maxPrec = 0;
        uint maxRes = 0;
        var paramsLength = _numComps * J2k.MaxResolutionLevels * 4;
        if (_piParams.Length < paramsLength)
        {
            _piParams = new uint[paramsLength];
        }
        for (var compNo = 0; compNo < _numComps; compNo++)
        {
            var tccp = tcp.Tccps[compNo];
            var comp = _comps[compNo];
            var tcx0 = IntMath.UIntCeilDiv(_piTx0, comp.Dx);
            var tcy0 = IntMath.UIntCeilDiv(_piTy0, comp.Dy);
            var tcx1 = IntMath.UIntCeilDiv(_piTx1, comp.Dx);
            var tcy1 = IntMath.UIntCeilDiv(_piTy1, comp.Dy);
            maxRes = Math.Max(maxRes, tccp.NumResolutions);
            var levelNo = tccp.NumResolutions;
            for (var resNo = 0; resNo < tccp.NumResolutions; resNo++)
            {
                --levelNo;
                var pdx = tccp.PrcW[resNo];
                var pdy = tccp.PrcH[resNo];
                var rx0 = IntMath.UIntCeilDivPow2(tcx0, levelNo);
                var ry0 = IntMath.UIntCeilDivPow2(tcy0, levelNo);
                var rx1 = IntMath.UIntCeilDivPow2(tcx1, levelNo);
                var ry1 = IntMath.UIntCeilDivPow2(tcy1, levelNo);
                var px0 = IntMath.UIntFloorDivPow2(rx0, pdx) << (int)pdx;
                var py0 = IntMath.UIntFloorDivPow2(ry0, pdy) << (int)pdy;
                var px1 = IntMath.UIntCeilDivPow2(rx1, pdx) << (int)pdx;
                var py1 = IntMath.UIntCeilDivPow2(ry1, pdy) << (int)pdy;
                var pw = rx0 == rx1 ? 0 : (px1 - px0) >> (int)pdx;
                var ph = ry0 == ry1 ? 0 : (py1 - py0) >> (int)pdy;
                var index = PiIndex(compNo, resNo);
                _piParams[index] = pdx;
                _piParams[index + 1] = pdy;
                _piParams[index + 2] = pw;
                _piParams[index + 3] = ph;
                maxPrec = Math.Max(maxPrec, pw * ph);
            }
        }

        _stepP = 1;
        _stepC = maxPrec * _stepP;
        _stepR = (uint)_numComps * _stepC;
        _stepL = maxRes * _stepR;
        if (_stepL > uint.MaxValue / (tcp.NumLayers + 1) || (ulong)(tcp.NumLayers + 1) * _stepL > MaxIncludeEntries)
        {
            throw Fail("Too many packets in tile.");
        }
        _includeSize = (tcp.NumLayers + 1) * _stepL;
        if (_include.Length < _includeSize)
        {
            _include = new short[_includeSize];
        }
        else
        {
            _include.AsSpan(0, (int)_includeSize).Clear();
        }
        if (_firstPassFailed.Length < _numComps)
        {
            _firstPassFailed = new bool[_numComps];
        }

        for (var pino = 0u; pino <= tcp.NumPocs; pino++)
        {
            ProgressionChange poc;
            if (tcp.HasPoc)
            {
                // opj_pi_update_decode_poc
                var source = tcp.Pocs[pino];
                poc = new ProgressionChange
                {
                    Prg = source.Prg,
                    ResNo0 = source.ResNo0,
                    CompNo0 = source.CompNo0,
                    ResNo1 = source.ResNo1,
                    CompNo1 = source.CompNo1,
                    LayNo1 = Math.Min(source.LayNo1, tcp.NumLayers),
                };
            }
            else
            {
                // opj_pi_update_decode_not_poc
                poc = new ProgressionChange
                {
                    Prg = tcp.Prg,
                    ResNo0 = 0,
                    CompNo0 = 0,
                    ResNo1 = maxRes,
                    CompNo1 = (uint)_numComps,
                    LayNo1 = tcp.NumLayers,
                };
            }
            if (poc.Prg == ProgressionOrder.Unknown)
            {
                throw Fail("Unknown progression order.");
            }
            _firstPassFailed.AsSpan(0, _numComps).Fill(true);
            if (poc.CompNo0 >= _numComps || poc.CompNo1 >= _numComps + 1)
            {
                // opj_pi_next_*: invalid compno0/compno1 ends this progression.
                continue;
            }

            switch (poc.Prg)
            {
                case ProgressionOrder.Lrcp:
                    IterateLrcp(tcp, poc);
                    break;
                case ProgressionOrder.Rlcp:
                    IterateRlcp(tcp, poc);
                    break;
                case ProgressionOrder.Rpcl:
                    IterateRpcl(tcp, poc);
                    break;
                case ProgressionOrder.Pcrl:
                    IteratePcrl(tcp, poc);
                    break;
                case ProgressionOrder.Cprl:
                    IterateCprl(tcp, poc);
                    break;
            }
        }
    }

    private const ulong MaxIncludeEntries = 1UL << 28;

    /// <summary>The include check and per-packet body of opj_t2_decode_packets.</summary>
    private void VisitPacket(TileParameters tcp, uint layNo, uint resNo, uint compNo, uint precNo)
    {
        var index = layNo * _stepL + resNo * _stepR + compNo * _stepC + precNo * _stepP;
        if (index >= _includeSize)
        {
            throw Fail("Invalid access to pi->include.");
        }
        if (_include[index] != 0)
        {
            return;
        }
        _include[index] = 1;

        var tilec = _tileComps[compNo];
        bool skipPacket;
        if (layNo >= tcp.NumLayersToDecode)
        {
            skipPacket = true;
        }
        else if (resNo >= tilec.MinimumNumResolutions)
        {
            skipPacket = true;
        }
        else
        {
            var res = tilec.Resolutions[resNo];
            skipPacket = true;
            for (var bandNo = 0; bandNo < res.NumBands; bandNo++)
            {
                var band = res.Bands[bandNo];
                var prc = band.Precincts[precNo];
                if (IsSubbandAreaOfInterest(tilec, tcp.Tccps[compNo], resNo, band.BandNo, (uint)prc.X0, (uint)prc.Y0, (uint)prc.X1, (uint)prc.Y1))
                {
                    skipPacket = false;
                    break;
                }
            }
        }

        uint bytesRead;
        if (!skipPacket)
        {
            _firstPassFailed[compNo] = false;
            bytesRead = DecodePacket(tcp, compNo, resNo, precNo, layNo, readData: true);
            var imageComp = _comps[compNo];
            imageComp.ResNoDecoded = Math.Max(resNo, imageComp.ResNoDecoded);
        }
        else
        {
            bytesRead = DecodePacket(tcp, compNo, resNo, precNo, layNo, readData: false);
        }

        if (_firstPassFailed[compNo])
        {
            var imageComp = _comps[compNo];
            if (imageComp.ResNoDecoded == 0)
            {
                imageComp.ResNoDecoded = tilec.MinimumNumResolutions - 1;
            }
        }

        _packetData += bytesRead;
        _packetMaxLength -= bytesRead;
    }

    /// <summary>opj_pi_next_lrcp.</summary>
    private void IterateLrcp(TileParameters tcp, in ProgressionChange poc)
    {
        for (var layNo = 0u; layNo < poc.LayNo1; layNo++)
        {
            for (var resNo = poc.ResNo0; resNo < poc.ResNo1; resNo++)
            {
                for (var compNo = poc.CompNo0; compNo < poc.CompNo1; compNo++)
                {
                    if (resNo >= tcp.Tccps[compNo].NumResolutions)
                    {
                        continue;
                    }
                    var index = PiIndex((int)compNo, (int)resNo);
                    var precNo1 = _piParams[index + 2] * _piParams[index + 3];
                    for (var precNo = 0u; precNo < precNo1; precNo++)
                    {
                        VisitPacket(tcp, layNo, resNo, compNo, precNo);
                    }
                }
            }
        }
    }

    /// <summary>opj_pi_next_rlcp.</summary>
    private void IterateRlcp(TileParameters tcp, in ProgressionChange poc)
    {
        for (var resNo = poc.ResNo0; resNo < poc.ResNo1; resNo++)
        {
            for (var layNo = 0u; layNo < poc.LayNo1; layNo++)
            {
                for (var compNo = poc.CompNo0; compNo < poc.CompNo1; compNo++)
                {
                    if (resNo >= tcp.Tccps[compNo].NumResolutions)
                    {
                        continue;
                    }
                    var index = PiIndex((int)compNo, (int)resNo);
                    var precNo1 = _piParams[index + 2] * _piParams[index + 3];
                    for (var precNo = 0u; precNo < precNo1; precNo++)
                    {
                        VisitPacket(tcp, layNo, resNo, compNo, precNo);
                    }
                }
            }
        }
    }

    /// <summary>The dx/dy step computation shared by RPCL/PCRL (all components) and CPRL (one component).</summary>
    private void PrecinctSteps(TileParameters tcp, int compFrom, int compTo, out uint dx, out uint dy)
    {
        dx = 0;
        dy = 0;
        for (var compNo = compFrom; compNo < compTo; compNo++)
        {
            var comp = _comps[compNo];
            var numRes = tcp.Tccps[compNo].NumResolutions;
            for (var resNo = 0u; resNo < numRes; resNo++)
            {
                var index = PiIndex(compNo, (int)resNo);
                var pdx = _piParams[index];
                var pdy = _piParams[index + 1];
                var shiftX = pdx + numRes - 1 - resNo;
                if (shiftX < 32 && comp.Dx <= uint.MaxValue / (1u << (int)shiftX))
                {
                    var value = comp.Dx * (1u << (int)shiftX);
                    dx = dx == 0 ? value : Math.Min(dx, value);
                }
                var shiftY = pdy + numRes - 1 - resNo;
                if (shiftY < 32 && comp.Dy <= uint.MaxValue / (1u << (int)shiftY))
                {
                    var value = comp.Dy * (1u << (int)shiftY);
                    dy = dy == 0 ? value : Math.Min(dy, value);
                }
            }
        }
    }

    /// <summary>The precinct lookup shared by the position-driven progressions; false = skip (continue).</summary>
    private bool PrecinctAt(TileParameters tcp, uint compNo, uint resNo, uint x, uint y, out uint precNo)
    {
        precNo = 0;
        var comp = _comps[compNo];
        var numRes = tcp.Tccps[compNo].NumResolutions;
        var index = PiIndex((int)compNo, (int)resNo);
        var pdx = _piParams[index];
        var pdy = _piParams[index + 1];
        var pw = _piParams[index + 2];
        var ph = _piParams[index + 3];
        var levelNo = (int)(numRes - 1 - resNo);
        if ((uint)(((ulong)comp.Dx << levelNo) >> levelNo) != comp.Dx || (uint)(((ulong)comp.Dy << levelNo) >> levelNo) != comp.Dy)
        {
            return false;
        }
        var trx0 = IntMath.UInt64CeilDivResUInt32(_piTx0, (ulong)comp.Dx << levelNo);
        var try0 = IntMath.UInt64CeilDivResUInt32(_piTy0, (ulong)comp.Dy << levelNo);
        var trx1 = IntMath.UInt64CeilDivResUInt32(_piTx1, (ulong)comp.Dx << levelNo);
        var try1 = IntMath.UInt64CeilDivResUInt32(_piTy1, (ulong)comp.Dy << levelNo);
        var rpx = (int)pdx + levelNo;
        var rpy = (int)pdy + levelNo;
        if ((uint)(((ulong)comp.Dx << rpx) >> rpx) != comp.Dx || (uint)(((ulong)comp.Dy << rpy) >> rpy) != comp.Dy)
        {
            return false;
        }
        if (!((ulong)y % ((ulong)comp.Dy << rpy) == 0 || (y == _piTy0 && ((ulong)try0 << levelNo) % (1UL << rpy) != 0)))
        {
            return false;
        }
        if (!((ulong)x % ((ulong)comp.Dx << rpx) == 0 || (x == _piTx0 && ((ulong)trx0 << levelNo) % (1UL << rpx) != 0)))
        {
            return false;
        }
        if (pw == 0 || ph == 0)
        {
            return false;
        }
        if (trx0 == trx1 || try0 == try1)
        {
            return false;
        }
        var prci = IntMath.UIntFloorDivPow2(IntMath.UInt64CeilDivResUInt32(x, (ulong)comp.Dx << levelNo), pdx) - IntMath.UIntFloorDivPow2(trx0, pdx);
        var prcj = IntMath.UIntFloorDivPow2(IntMath.UInt64CeilDivResUInt32(y, (ulong)comp.Dy << levelNo), pdy) - IntMath.UIntFloorDivPow2(try0, pdy);
        precNo = prci + prcj * pw;
        return true;
    }

    /// <summary>opj_pi_next_rpcl.</summary>
    private void IterateRpcl(TileParameters tcp, in ProgressionChange poc)
    {
        PrecinctSteps(tcp, 0, _numComps, out var dx, out var dy);
        if (dx == 0 || dy == 0)
        {
            return;
        }
        for (var resNo = poc.ResNo0; resNo < poc.ResNo1; resNo++)
        {
            for (var y = _piTy0; y < _piTy1; y += dy - y % dy)
            {
                for (var x = _piTx0; x < _piTx1; x += dx - x % dx)
                {
                    for (var compNo = poc.CompNo0; compNo < poc.CompNo1; compNo++)
                    {
                        if (resNo >= tcp.Tccps[compNo].NumResolutions)
                        {
                            continue;
                        }
                        if (!PrecinctAt(tcp, compNo, resNo, x, y, out var precNo))
                        {
                            continue;
                        }
                        for (var layNo = 0u; layNo < poc.LayNo1; layNo++)
                        {
                            VisitPacket(tcp, layNo, resNo, compNo, precNo);
                        }
                    }
                }
            }
        }
    }

    /// <summary>opj_pi_next_pcrl.</summary>
    private void IteratePcrl(TileParameters tcp, in ProgressionChange poc)
    {
        PrecinctSteps(tcp, 0, _numComps, out var dx, out var dy);
        if (dx == 0 || dy == 0)
        {
            return;
        }
        for (var y = _piTy0; y < _piTy1; y += dy - y % dy)
        {
            for (var x = _piTx0; x < _piTx1; x += dx - x % dx)
            {
                for (var compNo = poc.CompNo0; compNo < poc.CompNo1; compNo++)
                {
                    var resEnd = Math.Min(poc.ResNo1, tcp.Tccps[compNo].NumResolutions);
                    for (var resNo = poc.ResNo0; resNo < resEnd; resNo++)
                    {
                        if (!PrecinctAt(tcp, compNo, resNo, x, y, out var precNo))
                        {
                            continue;
                        }
                        for (var layNo = 0u; layNo < poc.LayNo1; layNo++)
                        {
                            VisitPacket(tcp, layNo, resNo, compNo, precNo);
                        }
                    }
                }
            }
        }
    }

    /// <summary>opj_pi_next_cprl.</summary>
    private void IterateCprl(TileParameters tcp, in ProgressionChange poc)
    {
        for (var compNo = poc.CompNo0; compNo < poc.CompNo1; compNo++)
        {
            PrecinctSteps(tcp, (int)compNo, (int)compNo + 1, out var dx, out var dy);
            if (dx == 0 || dy == 0)
            {
                return;
            }
            var resEnd = Math.Min(poc.ResNo1, tcp.Tccps[compNo].NumResolutions);
            for (var y = _piTy0; y < _piTy1; y += dy - y % dy)
            {
                for (var x = _piTx0; x < _piTx1; x += dx - x % dx)
                {
                    for (var resNo = poc.ResNo0; resNo < resEnd; resNo++)
                    {
                        if (!PrecinctAt(tcp, compNo, resNo, x, y, out var precNo))
                        {
                            continue;
                        }
                        for (var layNo = 0u; layNo < poc.LayNo1; layNo++)
                        {
                            VisitPacket(tcp, layNo, resNo, compNo, precNo);
                        }
                    }
                }
            }
        }
    }

    /// <summary>opj_t2_decode_packet / opj_t2_skip_packet: returns the number of codestream bytes consumed.</summary>
    private uint DecodePacket(TileParameters tcp, uint compNo, uint resNo, uint precNo, uint layNo, bool readData)
    {
        var src = _packetData;
        var maxLength = _packetMaxLength;
        var headerBytes = ReadPacketHeader(tcp, compNo, resNo, precNo, layNo, src, maxLength, out var dataPresent);
        var total = headerBytes;
        if (dataPresent)
        {
            var remaining = maxLength - headerBytes;
            total += readData
                ? ReadPacketData(compNo, resNo, precNo, src + headerBytes, remaining)
                : SkipPacketData(compNo, resNo, precNo, remaining);
        }
        return total;
    }

    /// <summary>opj_t2_read_packet_header: returns the bytes consumed from the codestream.</summary>
    private uint ReadPacketHeader(TileParameters tcp, uint compNo, uint resNo, uint precNo, uint layNo, byte* srcData, uint maxLength, out bool dataPresent)
    {
        dataPresent = false;
        var currentData = srcData;
        var res = _tileComps[compNo].Resolutions[resNo];
        var tccp = tcp.Tccps[compNo];

        if (layNo == 0)
        {
            for (var bandNo = 0; bandNo < res.NumBands; bandNo++)
            {
                var band = res.Bands[bandNo];
                if (band.IsEmpty)
                {
                    continue;
                }
                if (precNo >= band.PrecinctCount)
                {
                    throw Fail("Invalid precinct.");
                }
                var prc = band.Precincts[precNo];
                prc.InclusionTree.Reset();
                prc.ImsbTree.Reset();
                var nbBlocks = prc.Cw * prc.Ch;
                for (var cblkNo = 0; cblkNo < nbBlocks; cblkNo++)
                {
                    var cblk = prc.Blocks[cblkNo];
                    cblk.NumSegs = 0;
                    cblk.RealNumSegs = 0;
                }
            }
        }

        if ((tcp.Csty & J2k.CpCstySop) != 0)
        {
            // SOP marker (upstream only warns when it is missing).
            if (maxLength >= 6 && currentData[0] == 0xff && currentData[1] == 0x91)
            {
                currentData += 6;
            }
        }

        // Packet headers come from PPM, PPT or the codestream itself.
        var headerSource = _ppm ? 1 : tcp.Ppt ? 2 : 0;
        byte* headerStart;
        uint headerAvailable;
        switch (headerSource)
        {
            case 1:
                headerStart = _ppmData;
                headerAvailable = _ppmLen;
                break;
            case 2:
                headerStart = _packetHeaderData;
                headerAvailable = _packetHeaderLength;
                break;
            default:
                headerStart = currentData;
                headerAvailable = (uint)(srcData + maxLength - currentData);
                break;
        }
        var headerData = headerStart;

        var bio = new BitReader();
        bio.Init(headerData, headerAvailable);
        var present = bio.Read(1);
        if (present != 0)
        {
            for (var bandNo = 0; bandNo < res.NumBands; bandNo++)
            {
                var band = res.Bands[bandNo];
                if (band.IsEmpty)
                {
                    continue;
                }
                var prc = band.Precincts[precNo];
                var nbBlocks = prc.Cw * prc.Ch;
                for (var cblkNo = 0u; cblkNo < nbBlocks; cblkNo++)
                {
                    var cblk = prc.Blocks[cblkNo];
                    uint included;
                    if (cblk.NumSegs == 0)
                    {
                        included = prc.InclusionTree.Decode(ref bio, cblkNo, (int)(layNo + 1));
                    }
                    else
                    {
                        included = bio.Read(1);
                    }
                    if (included == 0)
                    {
                        cblk.NumNewPasses = 0;
                        continue;
                    }

                    if (cblk.NumSegs == 0)
                    {
                        var i = 0;
                        while (prc.ImsbTree.Decode(ref bio, cblkNo, i) == 0)
                        {
                            ++i;
                        }
                        cblk.Mb = (uint)band.NumBps;
                        // Upstream keeps the wrapped value when i exceeds numbps + 1 (only a warning).
                        cblk.NumBps = (uint)(band.NumBps + 1 - i);
                        cblk.NumLenBits = 3;
                    }

                    cblk.NumNewPasses = GetNumPasses(ref bio);
                    var increment = GetCommaCode(ref bio);
                    cblk.NumLenBits += increment;
                    uint segNo = 0;
                    if (cblk.NumSegs == 0)
                    {
                        InitSegment(cblk, segNo, tccp.CblkSty, true);
                    }
                    else
                    {
                        segNo = cblk.NumSegs - 1;
                        if (cblk.Segs[segNo].NumPasses == cblk.Segs[segNo].MaxPasses)
                        {
                            ++segNo;
                            InitSegment(cblk, segNo, tccp.CblkSty, false);
                        }
                    }

                    var n = (int)cblk.NumNewPasses;
                    do
                    {
                        ref var seg = ref cblk.Segs[segNo];
                        seg.NumNewPasses = (uint)Math.Min((int)(seg.MaxPasses - seg.NumPasses), n);
                        var bitNumber = cblk.NumLenBits + IntMath.UIntFloorLog2(seg.NumNewPasses);
                        if (bitNumber > 32)
                        {
                            throw Fail("Invalid bit number in opj_t2_read_packet_header().");
                        }
                        seg.NewLen = bio.Read(bitNumber);
                        n -= (int)seg.NumNewPasses;
                        if (n > 0)
                        {
                            ++segNo;
                            InitSegment(cblk, segNo, tccp.CblkSty, false);
                        }
                    }
                    while (n > 0);
                }
            }

            if (!bio.InAlign())
            {
                throw Fail("Packet header is corrupt.");
            }
        }
        else
        {
            bio.InAlign();
        }

        headerData += bio.NumBytes;
        if ((tcp.Csty & J2k.CpCstyEph) != 0)
        {
            if (headerAvailable - (uint)(headerData - headerStart) < 2)
            {
                throw Fail("Not enough space for expected EPH marker.");
            }
            if (headerData[0] != 0xff || headerData[1] != 0x92)
            {
                throw Fail("Expected EPH marker.");
            }
            headerData += 2;
        }
        var headerLength = (uint)(headerData - headerStart);
        if (present != 0 && headerLength == 0)
        {
            throw Fail("Packet header is empty.");
        }
        switch (headerSource)
        {
            case 1:
                _ppmData += headerLength;
                _ppmLen -= headerLength;
                break;
            case 2:
                _packetHeaderData += headerLength;
                _packetHeaderLength -= headerLength;
                break;
            default:
                currentData += headerLength;
                break;
        }
        dataPresent = present != 0;
        return (uint)(currentData - srcData);
    }

    /// <summary>opj_t2_getnumpasses.</summary>
    private static uint GetNumPasses(ref BitReader bio)
    {
        if (bio.Read(1) == 0)
        {
            return 1;
        }
        if (bio.Read(1) == 0)
        {
            return 2;
        }
        uint n;
        if ((n = bio.Read(2)) != 3)
        {
            return 3 + n;
        }
        if ((n = bio.Read(5)) != 31)
        {
            return 6 + n;
        }
        return 37 + bio.Read(7);
    }

    /// <summary>opj_t2_getcommacode.</summary>
    private static uint GetCommaCode(ref BitReader bio)
    {
        uint n = 0;
        while (bio.Read(1) != 0)
        {
            ++n;
        }
        return n;
    }

    /// <summary>opj_t2_init_seg.</summary>
    private static void InitSegment(CodeBlock cblk, uint index, uint cblkSty, bool first)
    {
        var nbSegs = index + 1;
        if (nbSegs > cblk.Segs.Length)
        {
            if (nbSegs > MaxSegmentsPerCodeBlock)
            {
                throw Fail("Too many segments in a code-block.");
            }
            var grown = new Segment[cblk.Segs.Length + J2k.DefaultSegments];
            Array.Copy(cblk.Segs, grown, cblk.Segs.Length);
            cblk.Segs = grown;
        }
        ref var seg = ref cblk.Segs[index];
        seg = default; // opj_tcd_reinit_segment
        if ((cblkSty & J2k.CblkStyTermAll) != 0)
        {
            seg.MaxPasses = 1;
        }
        else if ((cblkSty & J2k.CblkStyLazy) != 0)
        {
            if (first)
            {
                seg.MaxPasses = 10;
            }
            else
            {
                var previous = cblk.Segs[index - 1].MaxPasses;
                seg.MaxPasses = previous == 1 || previous == 10 ? 2u : 1u;
            }
        }
        else
        {
            seg.MaxPasses = 109;
        }
    }

    // 109 passes per code-block at most (37 bit-planes * 3 - 2); TERMALL gives one segment per pass.
    private const uint MaxSegmentsPerCodeBlock = 1024;

    /// <summary>opj_t2_read_packet_data: records each code-block's new data chunks.</summary>
    private uint ReadPacketData(uint compNo, uint resNo, uint precNo, byte* srcData, uint maxLength)
    {
        var res = _tileComps[compNo].Resolutions[resNo];
        var currentData = srcData;
        var partialBuffer = false;
        var tileDataBase = _tileDataBase;

        for (var bandNo = 0; bandNo < res.NumBands; bandNo++)
        {
            var band = res.Bands[bandNo];
            if (band.IsEmpty)
            {
                continue;
            }
            var prc = band.Precincts[precNo];
            var nbBlocks = prc.Cw * prc.Ch;
            for (var cblkNo = 0; cblkNo < nbBlocks; cblkNo++)
            {
                var cblk = prc.Blocks[cblkNo];
                if (cblk.NumNewPasses == 0)
                {
                    continue;
                }
                if (partialBuffer || cblk.Corrupted)
                {
                    StopBlock(cblk);
                    continue;
                }

                uint segIndex;
                if (cblk.NumSegs == 0)
                {
                    segIndex = 0;
                    ++cblk.NumSegs;
                }
                else
                {
                    segIndex = cblk.NumSegs - 1;
                    if (cblk.Segs[segIndex].NumPasses == cblk.Segs[segIndex].MaxPasses)
                    {
                        ++segIndex;
                        ++cblk.NumSegs;
                    }
                }

                do
                {
                    ref var seg = ref cblk.Segs[segIndex];
                    if ((ulong)(currentData - srcData) + seg.NewLen > maxLength || partialBuffer)
                    {
                        // Non-strict mode: skip this code-block (and the rest of the packet).
                        partialBuffer = true;
                        StopBlock(cblk);
                        break;
                    }
                    if (cblk.NumChunks == cblk.Chunks.Length)
                    {
                        var grown = new DataChunk[cblk.Chunks.Length * 2 + 1];
                        Array.Copy(cblk.Chunks, grown, cblk.Chunks.Length);
                        cblk.Chunks = grown;
                    }
                    cblk.Chunks[cblk.NumChunks] = new DataChunk { Offset = (int)(currentData - tileDataBase), Len = seg.NewLen };
                    cblk.NumChunks++;
                    currentData += seg.NewLen;
                    seg.Len += seg.NewLen;
                    seg.NumPasses += seg.NumNewPasses;
                    cblk.NumNewPasses -= seg.NumNewPasses;
                    seg.RealNumPasses = seg.NumPasses;
                    if (cblk.NumNewPasses > 0)
                    {
                        ++segIndex;
                        ++cblk.NumSegs;
                    }
                }
                while (cblk.NumNewPasses > 0);
                cblk.RealNumSegs = cblk.NumSegs;
            }
        }

        return partialBuffer ? maxLength : (uint)(currentData - srcData);
    }

    /// <summary>No more data for this code-block; see <see cref="DropsCutBlocks"/> for what it already has.</summary>
    private void StopBlock(CodeBlock cblk)
    {
        cblk.Corrupted = true;
        if (DropsCutBlocks)
        {
            cblk.NumChunks = 0;
        }
    }

    /// <summary>opj_t2_skip_packet_data.</summary>
    private uint SkipPacketData(uint compNo, uint resNo, uint precNo, uint maxLength)
    {
        var res = _tileComps[compNo].Resolutions[resNo];
        uint dataRead = 0;
        for (var bandNo = 0; bandNo < res.NumBands; bandNo++)
        {
            var band = res.Bands[bandNo];
            if (band.IsEmpty)
            {
                continue;
            }
            var prc = band.Precincts[precNo];
            var nbBlocks = prc.Cw * prc.Ch;
            for (var cblkNo = 0; cblkNo < nbBlocks; cblkNo++)
            {
                var cblk = prc.Blocks[cblkNo];
                if (cblk.NumNewPasses == 0)
                {
                    continue;
                }
                uint segIndex;
                if (cblk.NumSegs == 0)
                {
                    segIndex = 0;
                    ++cblk.NumSegs;
                }
                else
                {
                    segIndex = cblk.NumSegs - 1;
                    if (cblk.Segs[segIndex].NumPasses == cblk.Segs[segIndex].MaxPasses)
                    {
                        ++segIndex;
                        ++cblk.NumSegs;
                    }
                }
                do
                {
                    ref var seg = ref cblk.Segs[segIndex];
                    if ((ulong)dataRead + seg.NewLen > maxLength)
                    {
                        return maxLength;
                    }
                    dataRead += seg.NewLen;
                    seg.NumPasses += seg.NumNewPasses;
                    cblk.NumNewPasses -= seg.NumNewPasses;
                    if (cblk.NumNewPasses > 0)
                    {
                        ++segIndex;
                        ++cblk.NumSegs;
                    }
                }
                while (cblk.NumNewPasses > 0);
            }
        }
        return dataRead;
    }
}
