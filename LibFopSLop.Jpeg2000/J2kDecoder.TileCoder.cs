// Port of OpenJPEG tcd.c (decoder: tile structure, decode pipeline, DC level shift) (see docs/jpeg2000-upstream.md).
// Copyright (c) 2002-2014, Universite catholique de Louvain (UCL), Belgium, and the OpenJPEG contributors.
// SPDX-License-Identifier: BSD-2-Clause (see LICENSE-OpenJPEG.txt)

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace LibFopSLop.Jpeg2000;

internal sealed unsafe partial class J2kDecoder
{
    private TileComponent[] _tileComps = [];
    private int _tileX0;
    private int _tileY0;
    private int _tileX1;
    private int _tileY1;
    private TileParameters _tcp = null!;
    private byte[]? _tileDataBuffer;
    private readonly Tier1Decoder _t1 = new();
    private readonly DwtDecoder _dwt = new();

    /// <summary>opj_tcd_init_tile (decoder).</summary>
    private void InitTile(int tileNo)
    {
        var tcp = _tcps[tileNo];
        _tcp = tcp;
        var p = (uint)tileNo % _tw;
        var q = (uint)tileNo / _tw;

        var tx0 = _tx0 + p * _tdx;
        _tileX0 = (int)Math.Max(tx0, _imageX0);
        _tileX1 = (int)Math.Min(IntMath.UIntAddSaturate(tx0, _tdx), _imageX1);
        if (_tileX0 < 0 || _tileX1 <= _tileX0)
        {
            throw Fail("Tile X coordinates are not supported.");
        }
        var ty0 = _ty0 + q * _tdy;
        _tileY0 = (int)Math.Max(ty0, _imageY0);
        _tileY1 = (int)Math.Min(IntMath.UIntAddSaturate(ty0, _tdy), _imageY1);
        if (_tileY0 < 0 || _tileY1 <= _tileY0)
        {
            throw Fail("Tile Y coordinates are not supported.");
        }
        if (tcp.Tccps[0].NumResolutions == 0)
        {
            throw Fail("Tiles don't all have the same dimension.");
        }

        if (_tileComps.Length < _numComps)
        {
            var grown = new TileComponent[_numComps];
            Array.Copy(_tileComps, grown, _tileComps.Length);
            for (var i = _tileComps.Length; i < _numComps; i++)
            {
                grown[i] = new TileComponent();
            }
            _tileComps = grown;
        }

        for (var compNo = 0; compNo < _numComps; compNo++)
        {
            var tccp = tcp.Tccps[compNo];
            var imageComp = _comps[compNo];
            var tilec = _tileComps[compNo];
            imageComp.ResNoDecoded = 0;
            tilec.X0 = IntMath.IntCeilDiv(_tileX0, (int)imageComp.Dx);
            tilec.Y0 = IntMath.IntCeilDiv(_tileY0, (int)imageComp.Dy);
            tilec.X1 = IntMath.IntCeilDiv(_tileX1, (int)imageComp.Dx);
            tilec.Y1 = IntMath.IntCeilDiv(_tileY1, (int)imageComp.Dy);
            tilec.CompNo = (uint)compNo;
            tilec.NumResolutions = tccp.NumResolutions;
            tilec.MinimumNumResolutions = tccp.NumResolutions < _reduce ? 1 : tccp.NumResolutions - _reduce;

            if (tilec.Resolutions.Length < tilec.NumResolutions)
            {
                var grown = new Resolution[tilec.NumResolutions];
                Array.Copy(tilec.Resolutions, grown, tilec.Resolutions.Length);
                for (var i = tilec.Resolutions.Length; i < grown.Length; i++)
                {
                    grown[i] = new Resolution();
                }
                tilec.Resolutions = grown;
            }

            var levelNo = (int)tilec.NumResolutions;
            var stepSizeIndex = 0;
            for (var resNo = 0; resNo < tilec.NumResolutions; resNo++)
            {
                var res = tilec.Resolutions[resNo];
                --levelNo;
                res.X0 = IntMath.IntCeilDivPow2(tilec.X0, levelNo);
                res.Y0 = IntMath.IntCeilDivPow2(tilec.Y0, levelNo);
                res.X1 = IntMath.IntCeilDivPow2(tilec.X1, levelNo);
                res.Y1 = IntMath.IntCeilDivPow2(tilec.Y1, levelNo);

                var pdx = (int)tccp.PrcW[resNo];
                var pdy = (int)tccp.PrcH[resNo];
                var tlPrcXStart = IntMath.IntFloorDivPow2(res.X0, pdx) << pdx;
                var tlPrcYStart = IntMath.IntFloorDivPow2(res.Y0, pdy) << pdy;
                var brx = (uint)IntMath.IntCeilDivPow2(res.X1, pdx) << pdx;
                if (brx > int.MaxValue)
                {
                    throw Fail("Integer overflow in precinct geometry.");
                }
                var bry = (uint)IntMath.IntCeilDivPow2(res.Y1, pdy) << pdy;
                if (bry > int.MaxValue)
                {
                    throw Fail("Integer overflow in precinct geometry.");
                }
                var brPrcXEnd = (int)brx;
                var brPrcYEnd = (int)bry;

                res.Pw = res.X0 == res.X1 ? 0u : (uint)((brPrcXEnd - tlPrcXStart) >> pdx);
                res.Ph = res.Y0 == res.Y1 ? 0u : (uint)((brPrcYEnd - tlPrcYStart) >> pdy);
                if (res.Pw != 0 && uint.MaxValue / res.Pw < res.Ph)
                {
                    throw Fail("Size of tile data exceeds system limits.");
                }
                var nbPrecincts = res.Pw * res.Ph;
                if (nbPrecincts > MaxPrecinctsPerBand)
                {
                    throw Fail("Too many precincts.");
                }

                int tlcbgXStart, tlcbgYStart;
                int cbgWidthExpn, cbgHeightExpn;
                if (resNo == 0)
                {
                    tlcbgXStart = tlPrcXStart;
                    tlcbgYStart = tlPrcYStart;
                    cbgWidthExpn = pdx;
                    cbgHeightExpn = pdy;
                    res.NumBands = 1;
                }
                else
                {
                    tlcbgXStart = IntMath.IntCeilDivPow2(tlPrcXStart, 1);
                    tlcbgYStart = IntMath.IntCeilDivPow2(tlPrcYStart, 1);
                    cbgWidthExpn = pdx - 1;
                    cbgHeightExpn = pdy - 1;
                    res.NumBands = 3;
                }
                var cblkWidthExpn = (int)Math.Min(tccp.CblkW, (uint)cbgWidthExpn);
                var cblkHeightExpn = (int)Math.Min(tccp.CblkH, (uint)cbgHeightExpn);

                for (var bandNo = 0; bandNo < res.NumBands; bandNo++, stepSizeIndex++)
                {
                    var band = res.Bands[bandNo];
                    if (resNo == 0)
                    {
                        band.BandNo = 0;
                        band.X0 = IntMath.IntCeilDivPow2(tilec.X0, levelNo);
                        band.Y0 = IntMath.IntCeilDivPow2(tilec.Y0, levelNo);
                        band.X1 = IntMath.IntCeilDivPow2(tilec.X1, levelNo);
                        band.Y1 = IntMath.IntCeilDivPow2(tilec.Y1, levelNo);
                    }
                    else
                    {
                        band.BandNo = (uint)bandNo + 1;
                        var x0b = (long)(band.BandNo & 1);
                        var y0b = (long)(band.BandNo >> 1);
                        band.X0 = IntMath.Int64CeilDivPow2(tilec.X0 - (x0b << levelNo), levelNo + 1);
                        band.Y0 = IntMath.Int64CeilDivPow2(tilec.Y0 - (y0b << levelNo), levelNo + 1);
                        band.X1 = IntMath.Int64CeilDivPow2(tilec.X1 - (x0b << levelNo), levelNo + 1);
                        band.Y1 = IntMath.Int64CeilDivPow2(tilec.Y1 - (y0b << levelNo), levelNo + 1);
                    }

                    // BUG_WEIRD_TWO_INVK: the 9/7 decoder uses log2_gain = 0 (compensated in the DWT).
                    var log2Gain = tccp.QmfbId == 0 ? 0 : band.BandNo == 0 ? 0 : band.BandNo == 3 ? 2 : 1;
                    var rb = (int)imageComp.Prec + log2Gain;
                    ref var stepSize = ref tccp.StepSizes[stepSizeIndex];
                    band.StepSize = (float)((1.0 + stepSize.Mant / 2048.0) * Math.Pow(2.0, rb - stepSize.Expn));
                    band.NumBps = stepSize.Expn + (int)tccp.NumGuardBits - 1;

                    if (band.Precincts.Length < nbPrecincts)
                    {
                        var grown = new Precinct[nbPrecincts];
                        Array.Copy(band.Precincts, grown, band.Precincts.Length);
                        for (var i = band.Precincts.Length; i < grown.Length; i++)
                        {
                            grown[i] = new Precinct();
                        }
                        band.Precincts = grown;
                    }
                    band.PrecinctCount = nbPrecincts;

                    for (var precNo = 0u; precNo < nbPrecincts; precNo++)
                    {
                        var prc = band.Precincts[precNo];
                        var cbgXStart = tlcbgXStart + (int)(precNo % res.Pw) * (1 << cbgWidthExpn);
                        var cbgYStart = tlcbgYStart + (int)(precNo / res.Pw) * (1 << cbgHeightExpn);
                        var cbgXEnd = cbgXStart + (1 << cbgWidthExpn);
                        var cbgYEnd = cbgYStart + (1 << cbgHeightExpn);
                        prc.X0 = Math.Max(cbgXStart, band.X0);
                        prc.Y0 = Math.Max(cbgYStart, band.Y0);
                        prc.X1 = Math.Min(cbgXEnd, band.X1);
                        prc.Y1 = Math.Min(cbgYEnd, band.Y1);

                        var tlcblkXStart = IntMath.IntFloorDivPow2(prc.X0, cblkWidthExpn) << cblkWidthExpn;
                        var tlcblkYStart = IntMath.IntFloorDivPow2(prc.Y0, cblkHeightExpn) << cblkHeightExpn;
                        var brcblkXEnd = IntMath.IntCeilDivPow2(prc.X1, cblkWidthExpn) << cblkWidthExpn;
                        var brcblkYEnd = IntMath.IntCeilDivPow2(prc.Y1, cblkHeightExpn) << cblkHeightExpn;
                        prc.Cw = (uint)((brcblkXEnd - tlcblkXStart) >> cblkWidthExpn);
                        prc.Ch = (uint)((brcblkYEnd - tlcblkYStart) >> cblkHeightExpn);
                        var nbCodeBlocks = (ulong)prc.Cw * prc.Ch;
                        if (nbCodeBlocks > MaxCodeBlocksPerPrecinct)
                        {
                            throw Fail("Too many code-blocks in a precinct.");
                        }

                        if (prc.Blocks.Length < (int)nbCodeBlocks)
                        {
                            var grown = new CodeBlock[nbCodeBlocks];
                            Array.Copy(prc.Blocks, grown, prc.Blocks.Length);
                            for (var i = prc.Blocks.Length; i < grown.Length; i++)
                            {
                                grown[i] = new CodeBlock();
                            }
                            prc.Blocks = grown;
                        }
                        prc.InclusionTree.Init(prc.Cw, prc.Ch);
                        prc.ImsbTree.Init(prc.Cw, prc.Ch);

                        for (var cblkNo = 0u; cblkNo < (uint)nbCodeBlocks; cblkNo++)
                        {
                            var cblkXStart = tlcblkXStart + (int)(cblkNo % prc.Cw) * (1 << cblkWidthExpn);
                            var cblkYStart = tlcblkYStart + (int)(cblkNo / prc.Cw) * (1 << cblkHeightExpn);
                            var cblk = prc.Blocks[cblkNo];
                            cblk.Reset();
                            cblk.X0 = Math.Max(cblkXStart, prc.X0);
                            cblk.Y0 = Math.Max(cblkYStart, prc.Y0);
                            cblk.X1 = Math.Min(cblkXStart + (1 << cblkWidthExpn), prc.X1);
                            cblk.Y1 = Math.Min(cblkYStart + (1 << cblkHeightExpn), prc.Y1);
                        }
                    }
                }
            }
        }
    }

    // Hardening limits (upstream only bounds these by address-space arithmetic).
    private const uint MaxPrecinctsPerBand = 1u << 24;
    private const ulong MaxCodeBlocksPerPrecinct = 1u << 20;

    /// <summary>opj_j2k_decode_tile + opj_tcd_decode_tile for whole-tile decoding.</summary>
    private void DecodeTile(int tileNo)
    {
        _currentTileNumber = tileNo;
        InitTile(tileNo);
        var tcp = _tcp;

        // Tile data: a single tile-part is used in place; several are concatenated.
        byte* tileData;
        uint tileDataLength;
        if (tcp.DataPartCount == 1)
        {
            tileData = _src + tcp.DataParts[0].Offset;
            tileDataLength = (uint)tcp.DataParts[0].Length;
        }
        else
        {
            var total = 0;
            for (var i = 0; i < tcp.DataPartCount; i++)
            {
                total += tcp.DataParts[i].Length;
            }
            tileData = EnsurePinned(ref _tileDataBuffer, total);
            var offset = 0;
            for (var i = 0; i < tcp.DataPartCount; i++)
            {
                var part = tcp.DataParts[i];
                Buffer.MemoryCopy(_src + part.Offset, tileData + offset, part.Length, part.Length);
                offset += part.Length;
            }
            tileDataLength = (uint)total;
        }

        // Whole-tile buffers sized for the lowest decoded resolution (opj_alloc_tile_component_data).
        for (var compNo = 0; compNo < _numComps; compNo++)
        {
            var tilec = _tileComps[compNo];
            var res = tilec.Resolutions[tilec.MinimumNumResolutions - 1];
            var size = (long)(res.X1 - res.X0) * (res.Y1 - res.Y0);
            if (size > MaxTileComponentSamples)
            {
                throw Fail("Tile component is too large.");
            }
            if (tilec.Data.Length < size)
            {
                RentSamples(ref tilec.Data, (int)size);
            }
            if (compNo < UsedComponents)
            {
                tilec.Data.AsSpan(0, (int)size).Clear();
            }
        }

        DecodePackets(tileNo, tileData, tileDataLength);

        var checkPterm = false; // only produces warnings upstream
        for (var compNo = 0; compNo < UsedComponents; compNo++)
        {
            DecodeCodeBlocks(_tileComps[compNo], tcp.Tccps[compNo], tileData, checkPterm);
        }

        for (var compNo = 0; compNo < UsedComponents; compNo++)
        {
            var tilec = _tileComps[compNo];
            var numRes = _comps[compNo].ResNoDecoded + 1;
            if (tcp.Tccps[compNo].QmfbId == 1)
            {
                _dwt.Decode53(tilec, numRes);
            }
            else
            {
                _dwt.Decode97(tilec, numRes);
            }
        }

        McDecode();
        if (DeferDcShift && CanDeferDcShift())
        {
            for (var compNo = 0; compNo < _numComps; compNo++)
            {
                var comp = _comps[compNo];
                comp.DcShiftPending = true;
                comp.DcShift = tcp.Tccps[compNo].DcLevelShift;
                comp.DcShiftFloat = tcp.Tccps[compNo].QmfbId != 1;
            }
        }
        else
        {
            DcLevelShift();
        }
    }

    /// <summary>
    /// Port extension: when set, a single-tile image whose first 1–4 components are full-size 8-bit unsigned leaves
    /// the DC level shift to the caller (<see cref="ImageComponent.DcShiftPending"/>), which fuses it into RGBA interleaving.
    /// </summary>
    internal bool DeferDcShift { get; set; }

    /// <summary>
    /// Port extension: components from this one on are not decoded and hold nothing useful. An avatar skin has a fifth one
    /// (its relief) that nobody reads.
    /// </summary>
    internal int ComponentLimit { get; set; } = int.MaxValue;

    private int UsedComponents => Math.Min(_numComps, ComponentLimit);

    /// <summary>
    /// What OpenJPEG does with a code-block whose newest data the file does not hold any more: drop it, with what earlier
    /// layers brought. False (port extension) keeps the block as those layers left it. Second Life's files begin a new layer
    /// near 8, 32 and 128 KB, where viewers cut them, and what is dropped there are the blocks of the coarsest level.
    /// </summary>
    internal bool DropsCutBlocks { get; set; }

    private bool CanDeferDcShift()
    {
        if (_tw * _th != 1 || _numComps < 1)
        {
            return false;
        }
        // Components past the fourth are not read by the RGBA output, so their shift is never needed.
        for (var compNo = 0; compNo < Math.Min(_numComps, 4); compNo++)
        {
            var comp = _comps[compNo];
            if (comp.Prec != 8 || comp.Signed || comp.Dx != 1 || comp.Dy != 1)
            {
                return false;
            }
        }
        return true;
    }

    private static long MaxTileComponentSamples => MaxComponentSamples;

    /// <summary>One code-block to decode and write into the tile (opj_t1_cblk_decode_processing_job_t).</summary>
    private struct CodeBlockJob
    {
        public CodeBlock Block;
        public uint Orient;
        public float StepSize;
        public long Offset;
    }

    private CodeBlockJob[] _jobs = new CodeBlockJob[64];
    private int _maxThreads = 1;

    // Parallel tier-1 only pays off when there is enough work per tile (fork/join costs ~10-20 us).
    private const int ParallelMinimumBlocks = 16;
    private const long ParallelMinimumSamples = 128 * 128;

    [ThreadStatic]
    private static Tier1Decoder? t_workerTier1;

    /// <summary>opj_t1_decode_cblks: decodes every code-block of the decoded resolutions, optionally in parallel.</summary>
    private void DecodeCodeBlocks(TileComponent tilec, TileComponentParameters tccp, byte* tileData, bool checkPterm)
    {
        var lowest = tilec.Resolutions[tilec.MinimumNumResolutions - 1];
        var tileW = (uint)(lowest.X1 - lowest.X0);
        var jobCount = 0;
        for (var resNo = 0; resNo < tilec.MinimumNumResolutions; resNo++)
        {
            var res = tilec.Resolutions[resNo];
            for (var bandNo = 0; bandNo < res.NumBands; bandNo++)
            {
                var band = res.Bands[bandNo];
                var nbPrecincts = res.Pw * res.Ph;
                for (var precNo = 0u; precNo < nbPrecincts; precNo++)
                {
                    var prc = band.Precincts[precNo];
                    if (!IsSubbandAreaOfInterest(tilec, tccp, (uint)resNo, band.BandNo, (uint)prc.X0, (uint)prc.Y0, (uint)prc.X1, (uint)prc.Y1))
                    {
                        continue;
                    }
                    var nbBlocks = prc.Cw * prc.Ch;
                    for (var cblkNo = 0u; cblkNo < nbBlocks; cblkNo++)
                    {
                        var cblk = prc.Blocks[cblkNo];
                        if (!IsSubbandAreaOfInterest(tilec, tccp, (uint)resNo, band.BandNo, (uint)cblk.X0, (uint)cblk.Y0, (uint)cblk.X1, (uint)cblk.Y1))
                        {
                            continue;
                        }

                        // opj_t1_clbl_decode_processor: the block's position inside the tile buffer.
                        var x = cblk.X0 - band.X0;
                        var y = cblk.Y0 - band.Y0;
                        if ((band.BandNo & 1) != 0)
                        {
                            var pres = tilec.Resolutions[resNo - 1];
                            x += pres.X1 - pres.X0;
                        }
                        if ((band.BandNo & 2) != 0)
                        {
                            var pres = tilec.Resolutions[resNo - 1];
                            y += pres.Y1 - pres.Y0;
                        }
                        if (jobCount == _jobs.Length)
                        {
                            Array.Resize(ref _jobs, jobCount * 2);
                        }
                        _jobs[jobCount++] = new CodeBlockJob
                        {
                            Block = cblk,
                            Orient = band.BandNo,
                            StepSize = band.StepSize,
                            Offset = (long)y * tileW + x,
                        };
                    }
                }
            }
        }

        var roiShift = tccp.RoiShift;
        var cblkSty = tccp.CblkSty;
        var qmfbId = tccp.QmfbId;
        fixed (int* tileSamples = tilec.Data)
        {
            if (_maxThreads <= 1 || jobCount < ParallelMinimumBlocks || (long)tileW * (lowest.Y1 - lowest.Y0) < ParallelMinimumSamples)
            {
                var t1 = _t1;
                var checkpoint = Jpeg2000Decoder.CodeBlockCheckpoint;
                for (var i = 0; i < jobCount; i++)
                {
                    checkpoint?.Invoke();
                    ref var job = ref _jobs[i];
                    t1.DecodeCodeBlock(job.Block, job.Orient, (uint)roiShift, cblkSty, tileData, checkPterm);
                    t1.WriteToTile(roiShift, qmfbId, job.StepSize, tileSamples + job.Offset, tileW);
                    job.Block = null!;
                }
                return;
            }

            // Each block writes a disjoint rectangle of the (pinned) tile buffer and reads only its own chunks.
            var jobs = _jobs;
            var tileDataAddress = (nint)tileData;
            var samplesAddress = (nint)tileSamples;
            try
            {
                Parallel.For(0, jobCount, new ParallelOptions { MaxDegreeOfParallelism = _maxThreads }, i =>
                {
                    var t1 = t_workerTier1 ??= new Tier1Decoder();
                    ref var job = ref jobs[i];
                    t1.DecodeCodeBlock(job.Block, job.Orient, (uint)roiShift, cblkSty, (byte*)tileDataAddress, checkPterm);
                    t1.WriteToTile(roiShift, qmfbId, job.StepSize, (int*)samplesAddress + job.Offset, tileW);
                });
            }
            catch (AggregateException exception) when (exception.InnerException is Jpeg2000Exception inner)
            {
                throw inner;
            }
            finally
            {
                Array.Clear(jobs, 0, jobCount);
            }
        }
    }

    /// <summary>opj_tcd_is_subband_area_of_interest with the decode window set to the whole image.</summary>
    private bool IsSubbandAreaOfInterest(TileComponent tilec, TileComponentParameters tccp, uint resNo, uint bandNo, uint bandX0, uint bandY0, uint bandX1, uint bandY1)
    {
        var filterMargin = tccp.QmfbId == 1 ? 2u : 3u;
        var imageComp = _comps[tilec.CompNo];
        var tcx0 = Math.Max((uint)tilec.X0, IntMath.UIntCeilDiv(_imageX0, imageComp.Dx));
        var tcy0 = Math.Max((uint)tilec.Y0, IntMath.UIntCeilDiv(_imageY0, imageComp.Dy));
        var tcx1 = Math.Min((uint)tilec.X1, IntMath.UIntCeilDiv(_imageX1, imageComp.Dx));
        var tcy1 = Math.Min((uint)tilec.Y1, IntMath.UIntCeilDiv(_imageY1, imageComp.Dy));
        var nb = resNo == 0 ? tilec.NumResolutions - 1 : tilec.NumResolutions - resNo;
        var x0b = bandNo & 1;
        var y0b = bandNo >> 1;
        uint tbx0, tby0, tbx1, tby1;
        if (nb == 0)
        {
            tbx0 = tcx0;
            tby0 = tcy0;
            tbx1 = tcx1;
            tby1 = tcy1;
        }
        else
        {
            var half = 1u << (int)(nb - 1);
            tbx0 = tcx0 <= half * x0b ? 0 : IntMath.UIntCeilDivPow2(tcx0 - half * x0b, nb);
            tby0 = tcy0 <= half * y0b ? 0 : IntMath.UIntCeilDivPow2(tcy0 - half * y0b, nb);
            tbx1 = tcx1 <= half * x0b ? 0 : IntMath.UIntCeilDivPow2(tcx1 - half * x0b, nb);
            tby1 = tcy1 <= half * y0b ? 0 : IntMath.UIntCeilDivPow2(tcy1 - half * y0b, nb);
        }
        tbx0 = tbx0 < filterMargin ? 0 : tbx0 - filterMargin;
        tby0 = tby0 < filterMargin ? 0 : tby0 - filterMargin;
        tbx1 = IntMath.UIntAddSaturate(tbx1, filterMargin);
        tby1 = IntMath.UIntAddSaturate(tby1, filterMargin);
        return bandX0 < tbx1 && bandY0 < tby1 && bandX1 > tbx0 && bandY1 > tby0;
    }

    /// <summary>opj_tcd_mct_decode (whole tile).</summary>
    private void McDecode()
    {
        var tcp = _tcp;
        if (tcp.Mct == 0)
        {
            return;
        }
        var comp0 = _tileComps[0];
        var res0 = comp0.Resolutions[comp0.MinimumNumResolutions - 1];
        var samples = (long)(res0.X1 - res0.X0) * (res0.Y1 - res0.Y0);
        if (_numComps < 3)
        {
            // Upstream only warns: the MCT needs three components.
            return;
        }
        var comp1 = _tileComps[1];
        var comp2 = _tileComps[2];
        if (comp0.MinimumNumResolutions != comp1.MinimumNumResolutions || comp0.MinimumNumResolutions != comp2.MinimumNumResolutions)
        {
            throw Fail("Tiles don't all have the same dimension. Skip the MCT step.");
        }
        var res1 = comp1.Resolutions[comp0.MinimumNumResolutions - 1];
        var res2 = comp2.Resolutions[comp0.MinimumNumResolutions - 1];
        if (_comps[0].ResNoDecoded != _comps[1].ResNoDecoded || _comps[0].ResNoDecoded != _comps[2].ResNoDecoded
            || (long)(res1.X1 - res1.X0) * (res1.Y1 - res1.Y0) != samples
            || (long)(res2.X1 - res2.X0) * (res2.Y1 - res2.Y0) != samples)
        {
            throw Fail("Tiles don't all have the same dimension. Skip the MCT step.");
        }

        var n = (int)samples;
        if (tcp.Tccps[0].QmfbId == 1)
        {
            Mct.DecodeReversible(comp0.Data.AsSpan(0, n), comp1.Data.AsSpan(0, n), comp2.Data.AsSpan(0, n));
        }
        else
        {
            Mct.DecodeIrreversible(
                MemoryMarshal.Cast<int, float>(comp0.Data.AsSpan(0, n)),
                MemoryMarshal.Cast<int, float>(comp1.Data.AsSpan(0, n)),
                MemoryMarshal.Cast<int, float>(comp2.Data.AsSpan(0, n)));
        }
    }

    /// <summary>opj_tcd_dc_level_shift_decode (whole tile).</summary>
    private void DcLevelShift()
    {
        for (var compNo = 0; compNo < UsedComponents; compNo++)
        {
            DcLevelShiftComponent(compNo);
        }
    }

    private void DcLevelShiftComponent(int compNo)
    {
        var tilec = _tileComps[compNo];
        var tccp = _tcp.Tccps[compNo];
        var imageComp = _comps[compNo];
        var res = tilec.Resolutions[imageComp.ResNoDecoded];
        var width = (uint)(res.X1 - res.X0);
        var height = (uint)(res.Y1 - res.Y0);
        var lowest = tilec.Resolutions[tilec.MinimumNumResolutions - 1];
        var stride = (int)(lowest.X1 - lowest.X0);
        int min, max;
        if (imageComp.Signed)
        {
            min = -(1 << (int)(imageComp.Prec - 1));
            max = (1 << (int)(imageComp.Prec - 1)) - 1;
        }
        else
        {
            min = 0;
            max = (int)((1u << (int)imageComp.Prec) - 1);
        }
        if (width == 0 || height == 0)
        {
            return;
        }
        var data = tilec.Data;
        if (tccp.QmfbId == 1)
        {
            Mct.DcShiftReversible(data, stride, (int)width, (int)height, tccp.DcLevelShift, min, max);
        }
        else
        {
            Mct.DcShiftIrreversible(data, stride, (int)width, (int)height, tccp.DcLevelShift, min, max);
        }
    }
}
