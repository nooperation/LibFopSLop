// Port of OpenJPEG j2k.c (decoder: header/marker parsing, tile-part collection, image update) (see docs/jpeg2000-upstream.md).
// Copyright (c) 2002-2014, Universite catholique de Louvain (UCL), Belgium, and the OpenJPEG contributors.
// SPDX-License-Identifier: BSD-2-Clause (see LICENSE-OpenJPEG.txt)

using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace LibFopSLop.Jpeg2000;

/// <summary>
/// JPEG 2000 Part 1 codestream decoder ported from OpenJPEG. One instance is not thread-safe; it keeps
/// its working buffers between calls so steady-state decoding allocates only the output.
/// </summary>
internal sealed unsafe partial class J2kDecoder
{
    private const int StateMainHeaderSoc = 0x0001; // J2K_STATE_MHSOC
    private const int StateMainHeaderSiz = 0x0002; // J2K_STATE_MHSIZ
    private const int StateMainHeader = 0x0004; // J2K_STATE_MH
    private const int StateTilePartHeader = 0x0008; // J2K_STATE_TPH

    // Source codestream (valid only during a call).
    private byte* _src;
    private int _srcLength;

    // opj_image_t
    private uint _imageX0;
    private uint _imageY0;
    private uint _imageX1;
    private uint _imageY1;
    private int _numComps;
    private ImageComponent[] _comps = [];

    // opj_cp_t
    private uint _tdx;
    private uint _tdy;
    private uint _tx0;
    private uint _ty0;
    private uint _tw;
    private uint _th;
    private TileParameters[] _tcps = [];
    private readonly TileParameters _defaultTcp = new();
    private bool _ppm;
    private ByteRange[] _ppmMarkers = new ByteRange[256];
    private bool[] _ppmMarkerPresent = new bool[256];
    private int _ppmMarkerCount;
    private byte* _ppmData;
    private uint _ppmLen;

    // decoder parameters / state
    private uint _reduce;
    private uint _layerLimit;
    private int _state;
    private int _currentTileNumber;

    /// <summary>Header information read without decoding (opj_read_header subset).</summary>
    internal readonly struct HeaderInfo
    {
        public HeaderInfo(int width, int height, int components, int resolutionLevels, int layers, uint tileWidth, uint tileHeight)
        {
            Width = width;
            Height = height;
            Components = components;
            ResolutionLevels = resolutionLevels;
            Layers = layers;
            TileWidth = tileWidth;
            TileHeight = tileHeight;
        }

        public int Width { get; }
        public int Height { get; }
        public int Components { get; }
        /// <summary>Number of resolution levels of component 0 (decomposition levels + 1).</summary>
        public int ResolutionLevels { get; }
        public int Layers { get; }
        public uint TileWidth { get; }
        public uint TileHeight { get; }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint ReadUInt16(byte* p) => (uint)((p[0] << 8) | p[1]);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint ReadUInt32(byte* p) => BinaryPrimitives.ReadUInt32BigEndian(new ReadOnlySpan<byte>(p, 4));

    private static Jpeg2000Exception Fail(string message) => new(message);

    /// <summary>opj_j2k_read_header_procedure: parses the main header up to the first SOT.</summary>
    private int ReadMainHeader()
    {
        _state = StateMainHeaderSoc;
        var pos = 0;
        if (_srcLength < 2 || ReadUInt16(_src) != J2k.MsSoc)
        {
            throw Fail("Expected a SOC marker.");
        }
        pos = 2;
        _state = StateMainHeaderSiz;

        var hasSiz = false;
        var hasCod = false;
        var hasQcd = false;
        _ppm = false;
        _ppmMarkerCount = 0;
        Array.Clear(_ppmMarkerPresent);

        while (true)
        {
            if (pos + 2 > _srcLength)
            {
                throw Fail("Truncated main header.");
            }
            var marker = ReadUInt16(_src + pos);
            if (marker == J2k.MsSot)
            {
                break;
            }
            if (marker < 0xff00)
            {
                throw Fail("A marker ID was expected in the main header.");
            }
            if (pos + 4 > _srcLength)
            {
                throw Fail("Truncated main header.");
            }
            var markerSize = ReadUInt16(_src + pos + 2);
            if (markerSize < 2)
            {
                throw Fail("Invalid marker size.");
            }
            markerSize -= 2;
            var data = pos + 4;
            if (data + markerSize > _srcLength)
            {
                throw Fail("Truncated main header marker.");
            }

            switch (marker)
            {
                case J2k.MsSiz:
                    if ((_state & StateMainHeaderSiz) == 0)
                    {
                        throw Fail("SIZ marker out of place.");
                    }
                    ReadSiz(_src + data, markerSize);
                    hasSiz = true;
                    break;
                case J2k.MsCod:
                    RequireMainHeader();
                    ReadCod(_src + data, markerSize);
                    hasCod = true;
                    break;
                case J2k.MsCoc:
                    RequireMainHeader();
                    ReadCoc(_src + data, markerSize);
                    break;
                case J2k.MsQcd:
                    RequireMainHeader();
                    ReadQcd(_src + data, markerSize);
                    hasQcd = true;
                    break;
                case J2k.MsQcc:
                    RequireMainHeader();
                    ReadQcc(_src + data, markerSize);
                    break;
                case J2k.MsRgn:
                    RequireMainHeader();
                    ReadRgn(_src + data, markerSize);
                    break;
                case J2k.MsPoc:
                    RequireMainHeader();
                    ReadPoc(_src + data, markerSize);
                    break;
                case J2k.MsPpm:
                    RequireMainHeader();
                    ReadPpm(data, markerSize);
                    break;
                case J2k.MsMct:
                case J2k.MsMcc:
                case J2k.MsMco:
                case J2k.MsCbd:
                    throw Fail("JPEG 2000 Part 2 multi-component transforms are not supported.");
                default:
                    // TLM, PLM, CRG, COM, CPF and unknown markers carry nothing the decoder needs.
                    RequireMainHeader();
                    break;
            }
            pos = data + (int)markerSize;
        }

        if (!hasSiz)
        {
            throw Fail("Required SIZ marker not found in main header.");
        }
        if (!hasCod)
        {
            throw Fail("Required COD marker not found in main header.");
        }
        if (!hasQcd)
        {
            throw Fail("Required QCD marker not found in main header.");
        }
        return pos;
    }

    private void RequireMainHeader()
    {
        if ((_state & StateMainHeader) == 0)
        {
            throw Fail("Marker is not compliant with its position (SIZ must come first).");
        }
    }

    /// <summary>The tcp a header marker applies to (opj_j2k_read_cod: TPH -> current tile, else default).</summary>
    private TileParameters CurrentTcp => _state == StateTilePartHeader ? _tcps[_currentTileNumber] : _defaultTcp;

    /// <summary>opj_j2k_read_siz.</summary>
    private void ReadSiz(byte* p, uint size)
    {
        if (size < 36)
        {
            throw Fail("Error with SIZ marker size.");
        }
        var remaining = size - 36;
        var nbComp = remaining / 3;
        if (remaining % 3 != 0)
        {
            throw Fail("Error with SIZ marker size.");
        }

        _ = ReadUInt16(p); // Rsiz
        _imageX1 = ReadUInt32(p + 2);
        _imageY1 = ReadUInt32(p + 6);
        _imageX0 = ReadUInt32(p + 10);
        _imageY0 = ReadUInt32(p + 14);
        _tdx = ReadUInt32(p + 18);
        _tdy = ReadUInt32(p + 22);
        _tx0 = ReadUInt32(p + 26);
        _ty0 = ReadUInt32(p + 30);
        var csiz = ReadUInt16(p + 34);
        if (csiz >= 16385)
        {
            throw Fail("Error with SIZ marker: number of components is illegal.");
        }
        if (csiz != nbComp)
        {
            throw Fail("Error with SIZ marker: number of components is not compatible with the remaining number of parameters.");
        }
        if (csiz == 0)
        {
            throw Fail("Error with SIZ marker: no components.");
        }
        if (_imageX0 >= _imageX1 || _imageY0 >= _imageY1)
        {
            throw Fail("Error with SIZ marker: negative or zero image size.");
        }
        if (_tdx == 0 || _tdy == 0)
        {
            throw Fail("Error with SIZ marker: invalid tile size.");
        }
        var tx1 = IntMath.UIntAddSaturate(_tx0, _tdx);
        var ty1 = IntMath.UIntAddSaturate(_ty0, _tdy);
        if (_tx0 > _imageX0 || _ty0 > _imageY0 || tx1 <= _imageX0 || ty1 <= _imageY0)
        {
            throw Fail("Error with SIZ marker: illegal tile offset.");
        }
        // opj_j2k_update_image_dimensions rejects these later; reject up front.
        if (_imageX1 > int.MaxValue || _imageY1 > int.MaxValue)
        {
            throw Fail("Image coordinates above INT_MAX are not supported.");
        }

        _numComps = (int)csiz;
        if (_comps.Length < _numComps)
        {
            var grown = new ImageComponent[_numComps];
            Array.Copy(_comps, grown, _comps.Length);
            for (var i = _comps.Length; i < _numComps; i++)
            {
                grown[i] = new ImageComponent();
            }
            _comps = grown;
        }

        var c = p + 36;
        for (var i = 0; i < _numComps; i++)
        {
            var comp = _comps[i];
            uint tmp = c[0];
            comp.Prec = (tmp & 0x7f) + 1;
            comp.Signed = (tmp >> 7) != 0;
            comp.Dx = c[1];
            comp.Dy = c[2];
            c += 3;
            if (comp.Dx < 1 || comp.Dx > 255 || comp.Dy < 1 || comp.Dy > 255)
            {
                throw Fail("Invalid component sub-sampling (should be between 1 and 255).");
            }
            if (comp.Prec > 31)
            {
                throw Fail("Invalid component precision (OpenJPEG only supports up to 31).");
            }
            comp.ResNoDecoded = 0;
            comp.Factor = _reduce;
            comp.HasData = false;
        }

        _tw = IntMath.UIntCeilDiv(_imageX1 - _tx0, _tdx);
        _th = IntMath.UIntCeilDiv(_imageY1 - _ty0, _tdy);
        if (_tw == 0 || _th == 0 || _tw > 65535 / _th)
        {
            throw Fail("Invalid number of tiles (maximum fixed by the standard is 65535).");
        }

        var nbTiles = (int)(_tw * _th);
        if (_tcps.Length < nbTiles)
        {
            var grown = new TileParameters[nbTiles];
            Array.Copy(_tcps, grown, _tcps.Length);
            for (var i = _tcps.Length; i < nbTiles; i++)
            {
                grown[i] = new TileParameters();
            }
            _tcps = grown;
        }

        _defaultTcp.ResetDefaults(_numComps);
        for (var i = 0; i < _numComps; i++)
        {
            if (!_comps[i].Signed)
            {
                _defaultTcp.Tccps[i].DcLevelShift = 1 << (int)(_comps[i].Prec - 1);
            }
        }
        _state = StateMainHeader;
    }

    /// <summary>opj_j2k_read_cod.</summary>
    private void ReadCod(byte* p, uint size)
    {
        var tcp = CurrentTcp;
        tcp.Cod = true;
        if (size < 5)
        {
            throw Fail("Error reading COD marker.");
        }
        tcp.Csty = p[0];
        if ((tcp.Csty & ~(J2k.CpCstyPrt | J2k.CpCstySop | J2k.CpCstyEph)) != 0)
        {
            throw Fail("Unknown Scod value in COD marker.");
        }
        uint prg = p[1];
        tcp.Prg = prg > (uint)ProgressionOrder.Cprl ? ProgressionOrder.Unknown : (ProgressionOrder)prg;
        tcp.NumLayers = ReadUInt16(p + 2);
        if (tcp.NumLayers < 1 || tcp.NumLayers > 65535)
        {
            throw Fail("Invalid number of layers in COD marker.");
        }
        tcp.NumLayersToDecode = _layerLimit != 0 ? _layerLimit : tcp.NumLayers;
        tcp.Mct = p[4];
        if (tcp.Mct > 1)
        {
            throw Fail("Invalid multiple component transformation.");
        }
        size -= 5;
        for (var i = 0; i < _numComps; i++)
        {
            tcp.Tccps[i].Csty = tcp.Csty & J2k.CcpCstyPrt;
        }
        ReadSpCodSpCoc(tcp, 0, p + 5, ref size);
        if (size != 0)
        {
            throw Fail("Error reading COD marker.");
        }
        CopyTileComponentParameters(tcp);
    }

    /// <summary>opj_j2k_read_coc.</summary>
    private void ReadCoc(byte* p, uint size)
    {
        var tcp = CurrentTcp;
        var compRoom = _numComps <= 256 ? 1u : 2u;
        if (size < compRoom + 1)
        {
            throw Fail("Error reading COC marker.");
        }
        size -= compRoom + 1;
        var compNo = compRoom == 1 ? p[0] : ReadUInt16(p);
        p += compRoom;
        if (compNo >= _numComps)
        {
            throw Fail("Error reading COC marker (bad number of components).");
        }
        tcp.Tccps[compNo].Csty = p[0];
        ReadSpCodSpCoc(tcp, (int)compNo, p + 1, ref size);
        if (size != 0)
        {
            throw Fail("Error reading COC marker.");
        }
    }

    /// <summary>opj_j2k_read_SPCod_SPCoc.</summary>
    private void ReadSpCodSpCoc(TileParameters tcp, int compNo, byte* p, ref uint size)
    {
        var tccp = tcp.Tccps[compNo];
        if (size < 5)
        {
            throw Fail("Error reading SPCod SPCoc element.");
        }
        tccp.NumResolutions = (uint)p[0] + 1;
        if (tccp.NumResolutions > J2k.MaxResolutionLevels)
        {
            throw Fail("Invalid number of resolutions.");
        }
        if (_reduce >= tccp.NumResolutions)
        {
            throw Fail("The number of resolutions to remove is higher than the number of resolutions of this component.");
        }
        tccp.CblkW = (uint)p[1] + 2;
        tccp.CblkH = (uint)p[2] + 2;
        if (tccp.CblkW > 10 || tccp.CblkH > 10 || tccp.CblkW + tccp.CblkH > 12)
        {
            throw Fail("Invalid code-block size.");
        }
        tccp.CblkSty = p[3];
        if ((tccp.CblkSty & (J2k.CblkStyHt | J2k.CblkStyHtMixed)) != 0)
        {
            // Upstream decodes HT code-blocks with ht_dec.c; that port is out of scope (see docs/jpeg2000-upstream.md).
            throw Fail("High-throughput code-blocks are not supported.");
        }
        tccp.QmfbId = p[4];
        if (tccp.QmfbId > 1)
        {
            throw Fail("Invalid transformation in SPCod SPCoc element.");
        }
        size -= 5;
        p += 5;

        if ((tccp.Csty & J2k.CcpCstyPrt) != 0)
        {
            if (size < tccp.NumResolutions)
            {
                throw Fail("Error reading SPCod SPCoc element.");
            }
            for (var i = 0; i < tccp.NumResolutions; i++)
            {
                uint tmp = p[i];
                if (i != 0 && ((tmp & 0xf) == 0 || (tmp >> 4) == 0))
                {
                    throw Fail("Invalid precinct size.");
                }
                tccp.PrcW[i] = tmp & 0xf;
                tccp.PrcH[i] = tmp >> 4;
            }
            size -= tccp.NumResolutions;
        }
        else
        {
            for (var i = 0; i < tccp.NumResolutions; i++)
            {
                tccp.PrcW[i] = 15;
                tccp.PrcH[i] = 15;
            }
        }
    }

    /// <summary>opj_j2k_copy_tile_component_parameters.</summary>
    private void CopyTileComponentParameters(TileParameters tcp)
    {
        var reference = tcp.Tccps[0];
        var count = (int)reference.NumResolutions;
        for (var i = 1; i < _numComps; i++)
        {
            var copied = tcp.Tccps[i];
            copied.NumResolutions = reference.NumResolutions;
            copied.CblkW = reference.CblkW;
            copied.CblkH = reference.CblkH;
            copied.CblkSty = reference.CblkSty;
            copied.QmfbId = reference.QmfbId;
            reference.PrcW.AsSpan(0, count).CopyTo(copied.PrcW);
            reference.PrcH.AsSpan(0, count).CopyTo(copied.PrcH);
        }
    }

    /// <summary>opj_j2k_read_qcd.</summary>
    private void ReadQcd(byte* p, uint size)
    {
        var tcp = CurrentTcp;
        ReadSqcdSqcc(tcp, 0, p, ref size);
        if (size != 0)
        {
            throw Fail("Error reading QCD marker.");
        }
        // opj_j2k_copy_tile_quantization_parameters
        var reference = tcp.Tccps[0];
        for (var i = 1; i < _numComps; i++)
        {
            var copied = tcp.Tccps[i];
            copied.QntSty = reference.QntSty;
            copied.NumGuardBits = reference.NumGuardBits;
            reference.StepSizes.AsSpan().CopyTo(copied.StepSizes);
        }
    }

    /// <summary>opj_j2k_read_qcc.</summary>
    private void ReadQcc(byte* p, uint size)
    {
        uint compNo;
        if (_numComps <= 256)
        {
            if (size < 1)
            {
                throw Fail("Error reading QCC marker.");
            }
            compNo = p[0];
            p++;
            size--;
        }
        else
        {
            if (size < 2)
            {
                throw Fail("Error reading QCC marker.");
            }
            compNo = ReadUInt16(p);
            p += 2;
            size -= 2;
        }
        if (compNo >= _numComps)
        {
            throw Fail("Invalid component number in QCC marker.");
        }
        ReadSqcdSqcc(CurrentTcp, (int)compNo, p, ref size);
        if (size != 0)
        {
            throw Fail("Error reading QCC marker.");
        }
    }

    /// <summary>opj_j2k_read_SQcd_SQcc.</summary>
    private static void ReadSqcdSqcc(TileParameters tcp, int compNo, byte* p, ref uint size)
    {
        var tccp = tcp.Tccps[compNo];
        if (size < 1)
        {
            throw Fail("Error reading SQcd or SQcc element.");
        }
        size -= 1;
        uint tmp = p[0];
        p++;
        tccp.QntSty = tmp & 0x1f;
        tccp.NumGuardBits = tmp >> 5;

        uint numBands;
        if (tccp.QntSty == J2k.QntStySiQnt)
        {
            numBands = 1;
        }
        else
        {
            numBands = tccp.QntSty == J2k.QntStyNoQnt ? size : size / 2;
        }

        if (tccp.QntSty == J2k.QntStyNoQnt)
        {
            if (size < numBands)
            {
                throw Fail("Error reading SQcd or SQcc element.");
            }
            for (var bandNo = 0; bandNo < numBands; bandNo++)
            {
                tmp = p[bandNo];
                if (bandNo < J2k.MaxBands)
                {
                    tccp.StepSizes[bandNo].Expn = (int)(tmp >> 3);
                    tccp.StepSizes[bandNo].Mant = 0;
                }
            }
            size -= numBands;
        }
        else
        {
            if (size < 2 * numBands)
            {
                throw Fail("Error reading SQcd or SQcc element.");
            }
            for (var bandNo = 0; bandNo < numBands; bandNo++)
            {
                tmp = ReadUInt16(p + 2 * bandNo);
                if (bandNo < J2k.MaxBands)
                {
                    tccp.StepSizes[bandNo].Expn = (int)(tmp >> 11);
                    tccp.StepSizes[bandNo].Mant = (int)(tmp & 0x7ff);
                }
            }
            size -= 2 * numBands;
        }

        if (tccp.QntSty == J2k.QntStySiQnt)
        {
            for (var bandNo = 1; bandNo < J2k.MaxBands; bandNo++)
            {
                var expn = tccp.StepSizes[0].Expn - (bandNo - 1) / 3;
                tccp.StepSizes[bandNo].Expn = expn > 0 ? expn : 0;
                tccp.StepSizes[bandNo].Mant = tccp.StepSizes[0].Mant;
            }
        }
    }

    /// <summary>opj_j2k_read_rgn.</summary>
    private void ReadRgn(byte* p, uint size)
    {
        var compRoom = _numComps <= 256 ? 1u : 2u;
        if (size != 2 + compRoom)
        {
            throw Fail("Error reading RGN marker.");
        }
        var compNo = compRoom == 1 ? p[0] : ReadUInt16(p);
        if (compNo >= _numComps)
        {
            throw Fail("Bad component number in RGN marker.");
        }
        // Srgn (p[compRoom]) is ignored upstream too.
        CurrentTcp.Tccps[compNo].RoiShift = p[compRoom + 1];
    }

    /// <summary>opj_j2k_read_poc.</summary>
    private void ReadPoc(byte* p, uint size)
    {
        var compRoom = _numComps <= 256 ? 1u : 2u;
        var chunkSize = 5 + 2 * compRoom;
        var currentPocCount = size / chunkSize;
        if (currentPocCount == 0 || size % chunkSize != 0)
        {
            throw Fail("Error reading POC marker.");
        }
        var tcp = CurrentTcp;
        var oldPocCount = tcp.HasPoc ? tcp.NumPocs + 1 : 0;
        currentPocCount += oldPocCount;
        if (currentPocCount >= J2k.MaxPocs)
        {
            throw Fail("Too many POCs.");
        }
        tcp.HasPoc = true;
        for (var i = oldPocCount; i < currentPocCount; i++)
        {
            ref var poc = ref tcp.Pocs[i];
            poc.ResNo0 = p[0];
            p++;
            poc.CompNo0 = compRoom == 1 ? p[0] : ReadUInt16(p);
            p += compRoom;
            poc.LayNo1 = Math.Min(ReadUInt16(p), tcp.NumLayers);
            p += 2;
            poc.ResNo1 = p[0];
            p++;
            poc.CompNo1 = compRoom == 1 ? p[0] : ReadUInt16(p);
            p += compRoom;
            uint prg = p[0];
            p++;
            poc.Prg = prg > (uint)ProgressionOrder.Cprl ? ProgressionOrder.Unknown : (ProgressionOrder)prg;
            poc.CompNo1 = Math.Min(poc.CompNo1, (uint)_numComps);
        }
        tcp.NumPocs = currentPocCount - 1;
    }

    /// <summary>opj_j2k_read_ppm: remembers the marker's payload range; merged by MergePpm.</summary>
    private void ReadPpm(int data, uint size)
    {
        if (size < 2)
        {
            throw Fail("Error reading PPM marker.");
        }
        _ppm = true;
        int zppm = _src[data];
        if (_ppmMarkerPresent[zppm])
        {
            throw Fail("Zppm already read.");
        }
        _ppmMarkerPresent[zppm] = true;
        _ppmMarkers[zppm] = new ByteRange { Offset = data + 1, Length = (int)size - 1 };
        _ppmMarkerCount = Math.Max(_ppmMarkerCount, zppm + 1);
    }

    /// <summary>opj_j2k_merge_ppm: strips the Nppm length fields into one packed packet-header buffer.</summary>
    private void MergePpm()
    {
        _ppmData = null;
        _ppmLen = 0;
        if (!_ppm)
        {
            return;
        }

        // First pass: total size and validation.
        uint total = 0;
        uint remaining = 0;
        for (var i = 0; i < _ppmMarkerCount; i++)
        {
            if (!_ppmMarkerPresent[i])
            {
                continue;
            }
            var data = _src + _ppmMarkers[i].Offset;
            var dataSize = (uint)_ppmMarkers[i].Length;
            if (remaining >= dataSize)
            {
                remaining -= dataSize;
                dataSize = 0;
            }
            else
            {
                data += remaining;
                dataSize -= remaining;
                remaining = 0;
            }
            while (dataSize > 0)
            {
                if (dataSize < 4)
                {
                    throw Fail("Not enough bytes to read Nppm.");
                }
                var nppm = ReadUInt32(data);
                data += 4;
                dataSize -= 4;
                if (total > uint.MaxValue - nppm)
                {
                    throw Fail("Too large value for Nppm.");
                }
                total += nppm;
                if (dataSize >= nppm)
                {
                    dataSize -= nppm;
                    data += nppm;
                }
                else
                {
                    remaining = nppm - dataSize;
                    dataSize = 0;
                }
            }
        }
        if (remaining != 0)
        {
            throw Fail("Corrupted PPM markers.");
        }
        if (total > (uint)_srcLength)
        {
            throw Fail("Corrupted PPM markers.");
        }

        var buffer = EnsurePinned(ref _ppmBuffer, (int)total);
        var output = 0u;
        remaining = 0;
        for (var i = 0; i < _ppmMarkerCount; i++)
        {
            if (!_ppmMarkerPresent[i])
            {
                continue;
            }
            var data = _src + _ppmMarkers[i].Offset;
            var dataSize = (uint)_ppmMarkers[i].Length;
            if (remaining >= dataSize)
            {
                Buffer.MemoryCopy(data, buffer + output, dataSize, dataSize);
                output += dataSize;
                remaining -= dataSize;
                dataSize = 0;
            }
            else
            {
                Buffer.MemoryCopy(data, buffer + output, remaining, remaining);
                output += remaining;
                data += remaining;
                dataSize -= remaining;
                remaining = 0;
            }
            while (dataSize > 0)
            {
                var nppm = ReadUInt32(data);
                data += 4;
                dataSize -= 4;
                if (dataSize >= nppm)
                {
                    Buffer.MemoryCopy(data, buffer + output, nppm, nppm);
                    output += nppm;
                    dataSize -= nppm;
                    data += nppm;
                }
                else
                {
                    Buffer.MemoryCopy(data, buffer + output, dataSize, dataSize);
                    output += dataSize;
                    remaining = nppm - dataSize;
                    dataSize = 0;
                }
            }
        }
        _ppmData = buffer;
        _ppmLen = total;
    }

    /// <summary>opj_j2k_read_ppt.</summary>
    private void ReadPpt(int data, uint size)
    {
        if (size < 2)
        {
            throw Fail("Error reading PPT marker.");
        }
        if (_ppm)
        {
            throw Fail("Error reading PPT marker: packet header have been previously found in the main header (PPM marker).");
        }
        var tcp = _tcps[_currentTileNumber];
        tcp.Ppt = true;
        int zppt = _src[data];
        if (tcp.PptMarkers.Length < 256)
        {
            tcp.PptMarkers = new ByteRange[256];
        }
        if (zppt < tcp.PptMarkerCount && tcp.PptMarkers[zppt].Length >= 0 && tcp.PptMarkers[zppt].Offset != 0)
        {
            throw Fail("Zppt already read.");
        }
        for (var i = tcp.PptMarkerCount; i < zppt; i++)
        {
            tcp.PptMarkers[i] = default;
        }
        tcp.PptMarkers[zppt] = new ByteRange { Offset = data + 1, Length = (int)size - 1 };
        tcp.PptMarkerCount = Math.Max(tcp.PptMarkerCount, zppt + 1);
    }

    /// <summary>opj_j2k_merge_ppt: concatenates the tile's PPT payloads in Zppt order.</summary>
    private void MergePpt(TileParameters tcp, out byte* data, out uint length)
    {
        data = null;
        length = 0;
        if (!tcp.Ppt)
        {
            return;
        }
        var total = 0;
        for (var i = 0; i < tcp.PptMarkerCount; i++)
        {
            total += tcp.PptMarkers[i].Offset != 0 ? tcp.PptMarkers[i].Length : 0;
        }
        var buffer = EnsurePinned(ref _pptBuffer, total);
        var output = 0;
        for (var i = 0; i < tcp.PptMarkerCount; i++)
        {
            if (tcp.PptMarkers[i].Offset == 0)
            {
                continue;
            }
            Buffer.MemoryCopy(_src + tcp.PptMarkers[i].Offset, buffer + output, tcp.PptMarkers[i].Length, tcp.PptMarkers[i].Length);
            output += tcp.PptMarkers[i].Length;
        }
        data = buffer;
        length = (uint)total;
    }

    /// <summary>
    /// opj_j2k_read_tile_header / opj_j2k_read_sot / opj_j2k_read_sod, restructured: collects every tile-part's
    /// header markers and data range in one pass. Decoding then runs per tile in index order, which matches the
    /// upstream result because tiles are decoded independently.
    /// </summary>
    private void ReadTileParts(int pos)
    {
        var nbTiles = (int)(_tw * _th);
        for (var i = 0; i < nbTiles; i++)
        {
            _tcps[i].CopyDefaults(_defaultTcp, _numComps);
        }

        while (pos + 2 <= _srcLength)
        {
            var marker = ReadUInt16(_src + pos);
            if (marker == J2k.MsEoc)
            {
                break;
            }
            if (marker != J2k.MsSot)
            {
                // Upstream errors on anything but SOT here (after data it may also stop on a truncated tail);
                // keep what was collected so far, which is what the progressive-fetch path wants.
                break;
            }
            if (pos + 12 > _srcLength)
            {
                // opj_j2k_read_tile_header: "Stream too short" fails the whole decode, also in non-strict mode.
                throw Fail("Stream too short (SOT marker).");
            }
            var lsot = ReadUInt16(_src + pos + 2);
            if (lsot != 10)
            {
                throw Fail("Error reading SOT marker.");
            }
            var tileNo = ReadUInt16(_src + pos + 4);
            var totalLength = ReadUInt32(_src + pos + 6);
            uint currentPart = _src[pos + 10];
            uint numParts = _src[pos + 11];
            pos += 12;

            if (tileNo >= nbTiles)
            {
                throw Fail("Invalid tile number.");
            }
            _currentTileNumber = (int)tileNo;
            var tcp = _tcps[tileNo];
            if (tcp.CurrentTilePartNumber + 1 != (int)currentPart)
            {
                throw Fail("Invalid tile part index.");
            }
            tcp.CurrentTilePartNumber = (int)currentPart;
            if (totalLength != 0 && totalLength < 14 && totalLength != 12)
            {
                throw Fail("Psot value is not correct.");
            }
            var lastTilePart = totalLength == 0;
            if (tcp.NbTileParts != 0 && currentPart >= tcp.NbTileParts)
            {
                throw Fail("Invalid tile part index for tile number.");
            }
            if (numParts != 0)
            {
                if (currentPart >= numParts)
                {
                    throw Fail("Invalid tile part index for tile number.");
                }
                tcp.NbTileParts = numParts;
            }

            // Tile-part header markers up to SOD.
            _state = StateTilePartHeader;
            var sotLength = lastTilePart ? 0u : totalLength - 12;
            var truncated = false;
            while (true)
            {
                if (pos + 2 > _srcLength)
                {
                    truncated = true;
                    break;
                }
                marker = ReadUInt16(_src + pos);
                if (marker == J2k.MsSod)
                {
                    pos += 2;
                    break;
                }
                if (pos + 4 > _srcLength)
                {
                    truncated = true;
                    break;
                }
                var markerSize = ReadUInt16(_src + pos + 2);
                if (markerSize < 2)
                {
                    throw Fail("Invalid marker size.");
                }
                if (!lastTilePart && sotLength != 0)
                {
                    if (sotLength < markerSize + 2)
                    {
                        throw Fail("Sot length is invalid.");
                    }
                    sotLength -= markerSize + 2;
                }
                markerSize -= 2;
                var data = pos + 4;
                if (data + markerSize > _srcLength)
                {
                    throw Fail("Truncated tile-part header marker.");
                }
                switch (marker)
                {
                    case J2k.MsCod:
                        ReadCod(_src + data, markerSize);
                        break;
                    case J2k.MsCoc:
                        ReadCoc(_src + data, markerSize);
                        break;
                    case J2k.MsQcd:
                        ReadQcd(_src + data, markerSize);
                        break;
                    case J2k.MsQcc:
                        ReadQcc(_src + data, markerSize);
                        break;
                    case J2k.MsRgn:
                        ReadRgn(_src + data, markerSize);
                        break;
                    case J2k.MsPoc:
                        ReadPoc(_src + data, markerSize);
                        break;
                    case J2k.MsPpt:
                        ReadPpt(data, markerSize);
                        break;
                    case J2k.MsMct:
                    case J2k.MsMcc:
                    case J2k.MsMco:
                        throw Fail("JPEG 2000 Part 2 multi-component transforms are not supported.");
                    case J2k.MsSiz:
                    case J2k.MsPpm:
                    case J2k.MsTlm:
                    case J2k.MsPlm:
                    case J2k.MsCrg:
                    case J2k.MsSot:
                        throw Fail("Marker is not compliant with its position.");
                    default:
                        // PLT, COM and unknown markers.
                        break;
                }
                pos = data + (int)markerSize;
            }
            _state = 0;
            if (truncated)
            {
                throw Fail("Stream too short (tile-part header).");
            }

            // opj_j2k_read_sod
            uint dataLength;
            var bytesLeft = (uint)(_srcLength - pos);
            if (lastTilePart)
            {
                // Upstream assumes the stream ends with EOC; if fewer than 2 bytes remain it reads them all.
                dataLength = bytesLeft >= 2 ? bytesLeft - 2 : bytesLeft;
            }
            else
            {
                dataLength = sotLength >= 2 ? sotLength - 2 : 0;
            }
            if (bytesLeft == 0 && (lastTilePart || dataLength > 0))
            {
                // opj_stream_read_data returns -1 when nothing at all is left: "Stream too short".
                throw Fail("Stream too short (tile-part data).");
            }
            var available = Math.Min(dataLength, bytesLeft);
            if (dataLength > 0)
            {
                // Upstream allocates tile data whenever the tile-part announces some, even if none arrives.
                tcp.HasData = true;
            }
            if (available > 0)
            {
                tcp.AddDataPart(pos, (int)available);
            }
            pos += (int)available;

            // opj_j2k_read_tile_header: unless this tile-part completes its tile (m_can_decode), the next marker
            // must be readable; a stream that ends here fails, except for upstream's SPOT6 workaround.
            var canDecode = tcp.NbTileParts != 0 && currentPart + 1 == tcp.NbTileParts;
            if (!canDecode && pos + 2 > _srcLength && !IsSpot6Tail(nbTiles))
            {
                throw Fail("Stream too short (incomplete tile).");
            }
            if (available != dataLength)
            {
                break; // truncated codestream (non-strict mode): decode what is present
            }
        }
    }

    /// <summary>
    /// The SPOT6 workaround: the last tile was just read, a tile has TPsot == 0 and TNsot == 0 and the stream
    /// ends without EOC; upstream then decodes as if EOC had been found.
    /// </summary>
    private bool IsSpot6Tail(int nbTiles)
    {
        if (_currentTileNumber + 1 != nbTiles)
        {
            return false;
        }
        for (var i = 0; i < nbTiles; i++)
        {
            if (_tcps[i].CurrentTilePartNumber == 0 && _tcps[i].NbTileParts == 0)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>opj_j2k_update_image_dimensions.</summary>
    private void UpdateImageDimensions()
    {
        for (var i = 0; i < _numComps; i++)
        {
            var comp = _comps[i];
            comp.X0 = IntMath.UIntCeilDiv(_imageX0, comp.Dx);
            comp.Y0 = IntMath.UIntCeilDiv(_imageY0, comp.Dy);
            var compX1 = IntMath.IntCeilDiv((int)_imageX1, (int)comp.Dx);
            var compY1 = IntMath.IntCeilDiv((int)_imageY1, (int)comp.Dy);
            var w = IntMath.IntCeilDivPow2(compX1, (int)comp.Factor) - IntMath.IntCeilDivPow2((int)comp.X0, (int)comp.Factor);
            var h = IntMath.IntCeilDivPow2(compY1, (int)comp.Factor) - IntMath.IntCeilDivPow2((int)comp.Y0, (int)comp.Factor);
            if (w < 0 || h < 0)
            {
                throw Fail("Size of the image component is negative.");
            }
            if ((long)w * h > MaxComponentSamples)
            {
                // Upstream relies on the allocation failing; bound it so a corrupt SIZ cannot request gigabytes.
                throw Fail("Image component is too large.");
            }
            comp.W = (uint)w;
            comp.H = (uint)h;
        }
    }

    /// <summary>Largest decoded component in samples (see <see cref="Jpeg2000Decoder.MaxComponentPixels"/>).</summary>
    internal static long MaxComponentSamples => Jpeg2000Decoder.MaxComponentPixels;

    /// <summary>opj_j2k_update_image_data: copies the decoded tile component into the output image component.</summary>
    private void UpdateImageData()
    {
        for (var i = 0; i < _numComps; i++)
        {
            var dest = _comps[i];
            var tilec = _tileComps[i];
            var res = tilec.Resolutions[dest.ResNoDecoded];
            var resX0 = res.X0;
            var resY0 = res.Y0;
            var resX1 = res.X1;
            var resY1 = res.Y1;
            var lowest = tilec.Resolutions[tilec.MinimumNumResolutions - 1];
            var srcStride = (uint)(lowest.X1 - lowest.X0);

            var widthSrc = (uint)(resX1 - resX0);
            var heightSrc = (uint)(resY1 - resY0);
            var x0Dest = IntMath.UIntCeilDivPow2(dest.X0, dest.Factor);
            var y0Dest = IntMath.UIntCeilDivPow2(dest.Y0, dest.Factor);
            var x1Dest = x0Dest + dest.W;
            var y1Dest = y0Dest + dest.H;

            uint startXDest, widthDest, startYDest, heightDest;
            int offsetX0Src, offsetY0Src, offsetX1Src, offsetY1Src;
            if (x0Dest < (uint)resX0)
            {
                startXDest = (uint)resX0 - x0Dest;
                offsetX0Src = 0;
                if (x1Dest >= (uint)resX1)
                {
                    widthDest = widthSrc;
                    offsetX1Src = 0;
                }
                else
                {
                    widthDest = x1Dest - (uint)resX0;
                    offsetX1Src = (int)(widthSrc - widthDest);
                }
            }
            else
            {
                startXDest = 0;
                offsetX0Src = (int)x0Dest - resX0;
                if (x1Dest >= (uint)resX1)
                {
                    widthDest = widthSrc - (uint)offsetX0Src;
                    offsetX1Src = 0;
                }
                else
                {
                    widthDest = dest.W;
                    offsetX1Src = resX1 - (int)x1Dest;
                }
            }
            if (y0Dest < (uint)resY0)
            {
                startYDest = (uint)resY0 - y0Dest;
                offsetY0Src = 0;
                if (y1Dest >= (uint)resY1)
                {
                    heightDest = heightSrc;
                    offsetY1Src = 0;
                }
                else
                {
                    heightDest = y1Dest - (uint)resY0;
                    offsetY1Src = (int)(heightSrc - heightDest);
                }
            }
            else
            {
                startYDest = 0;
                offsetY0Src = (int)y0Dest - resY0;
                if (y1Dest >= (uint)resY1)
                {
                    heightDest = heightSrc - (uint)offsetY0Src;
                    offsetY1Src = 0;
                }
                else
                {
                    heightDest = dest.H;
                    offsetY1Src = resY1 - (int)y1Dest;
                }
            }
            if (offsetX0Src < 0 || offsetY0Src < 0 || offsetX1Src < 0 || offsetY1Src < 0)
            {
                throw Fail("Inconsistent tile/image geometry.");
            }
            if ((int)widthDest < 0 || (int)heightDest < 0)
            {
                throw Fail("Inconsistent tile/image geometry.");
            }

            var destLength = (int)(dest.W * dest.H);

            // Single tile covering the whole component with a matching stride (every Second Life texture):
            // hand the tile buffer to the image instead of copying it; the old image buffer becomes the next
            // tile buffer. Saves a full-size copy and halves the retained memory.
            if (_tw * _th == 1 && startXDest == 0 && startYDest == 0 && offsetX0Src == 0 && offsetY0Src == 0
                && widthDest == dest.W && heightDest == dest.H && srcStride == dest.W)
            {
                (dest.Data, tilec.Data) = (tilec.Data, dest.Data);
                dest.HasData = true;
                continue;
            }

            if (dest.DcShiftPending)
            {
                // Only the whole-buffer hand-over above keeps the shift deferred; a copied region is shifted
                // first so uncovered samples keep upstream's zero.
                DcLevelShiftComponent(i);
                dest.DcShiftPending = false;
            }

            if (!dest.HasData)
            {
                if (dest.Data.Length < destLength)
                {
                    RentSamples(ref dest.Data, destLength);
                    dest.Data.AsSpan(0, destLength).Clear();
                }
                else if (dest.W != widthDest || dest.H != heightDest)
                {
                    dest.Data.AsSpan(0, destLength).Clear();
                }
                dest.HasData = true;
            }

            var srcOffset = (long)offsetX0Src + (long)offsetY0Src * srcStride;
            var destOffset = (long)startXDest + (long)startYDest * dest.W;
            var src = tilec.Data;
            var dst = dest.Data;
            for (var j = 0; j < heightDest; j++)
            {
                Array.Copy(src, srcOffset, dst, destOffset, widthDest);
                srcOffset += srcStride;
                destOffset += dest.W;
            }
        }
    }

    /// <summary>Header-only parse (opj_read_header): image size, components and coding style of the main header.</summary>
    public HeaderInfo ReadHeader(ReadOnlySpan<byte> codestream)
    {
        fixed (byte* p = codestream)
        {
            _src = p;
            _srcLength = codestream.Length;
            _reduce = 0;
            _layerLimit = 0;
            try
            {
                ReadMainHeader();
                return new HeaderInfo(
                    (int)(_imageX1 - _imageX0),
                    (int)(_imageY1 - _imageY0),
                    _numComps,
                    (int)_defaultTcp.Tccps[0].NumResolutions,
                    (int)_defaultTcp.NumLayers,
                    _tdx,
                    _tdy);
            }
            finally
            {
                _src = null;
                _srcLength = 0;
            }
        }
    }

    /// <summary>
    /// Decodes the codestream (opj_read_header + opj_decode). <paramref name="reduce"/> discards that many
    /// resolution levels (cp_reduce); <paramref name="layers"/> limits quality layers (0 = all).
    /// Returns the image components; their Data arrays are owned by this decoder and valid until the next call.
    /// </summary>
    public ReadOnlySpan<ImageComponent> Decode(ReadOnlySpan<byte> codestream, int reduce, int layers, int maxThreads = 1)
    {
        _maxThreads = Math.Max(1, maxThreads);
        _dwt.MaxThreads = _maxThreads;
        fixed (byte* p = codestream)
        {
            _src = p;
            _srcLength = codestream.Length;
            _reduce = (uint)Math.Max(0, reduce);
            _layerLimit = (uint)Math.Max(0, layers);
            try
            {
                var pos = ReadMainHeader();
                MergePpm();
                UpdateImageDimensions();
                ReadTileParts(pos);

                for (var i = 0; i < _numComps; i++)
                {
                    _comps[i].DcShiftPending = false;
                }

                var nbTiles = (int)(_tw * _th);
                for (var tileNo = 0; tileNo < nbTiles; tileNo++)
                {
                    var tcp = _tcps[tileNo];
                    if (!tcp.HasData)
                    {
                        continue;
                    }
                    DecodeTile(tileNo);
                    UpdateImageData();
                }

                for (var i = 0; i < _numComps; i++)
                {
                    var comp = _comps[i];
                    if (!comp.HasData)
                    {
                        // No tile carried data for this component: upstream leaves it zeroed/unallocated.
                        var length = (int)(comp.W * comp.H);
                        if (comp.Data.Length < length)
                        {
                            RentSamples(ref comp.Data, length);
                        }
                        comp.Data.AsSpan(0, length).Clear();
                        comp.HasData = true;
                        comp.DcShiftPending = false;
                    }
                }
                return new ReadOnlySpan<ImageComponent>(_comps, 0, _numComps);
            }
            finally
            {
                _src = null;
                _srcLength = 0;
                _ppmData = null;
            }
        }
    }

    /// <summary>Byte buffers above this size are released after a decode instead of being kept for reuse.</summary>
    internal const int RetainedBytes = 4 * 1024 * 1024;

    /// <summary>
    /// Sample buffers shared by every thread's decoder. A bounded pool rather than <c>ArrayPool.Shared</c>: the
    /// shared pool keeps one array per size per thread plus per-core stacks, so a viewer with many pool threads
    /// decoding 1024² textures retained 55 four-megabyte component buffers (231 MB). Sixteen per size covers four
    /// concurrent full-size RGBA decodes; arrays above a million samples (2048² components) are not pooled.
    /// </summary>
    internal static System.Buffers.ArrayPool<int> SamplePool => Volatile.Read(ref s_samplePool);

    private static System.Buffers.ArrayPool<int> s_samplePool = CreateSamplePool();

    private static System.Buffers.ArrayPool<int> CreateSamplePool() =>
        System.Buffers.ArrayPool<int>.Create(maxArrayLength: 1 << 20, maxArraysPerBucket: 16);

    /// <summary>
    /// Drops every pooled sample buffer (up to ~130 MB once 1024² textures have been decoded concurrently) by
    /// swapping in an empty pool. Buffers rented from the old pool are returned to the new one, which has the same
    /// bucket sizes. For memory-pressure trims; decoding simply refills the pool.
    /// </summary>
    internal static void TrimSamplePool()
    {
        Volatile.Write(ref s_samplePool, CreateSamplePool());
        Interlocked.Exchange(ref s_rentsSinceTrim, 0);
    }

    // Idle trim bookkeeping: the last rent (Environment.TickCount64) and whether anything was rented since the last
    // swap, so an idle pool is dropped once and an empty one is never replaced.
    private static long s_lastRentTicks;
    private static long s_rentsSinceTrim;

    /// <summary>
    /// Drops the pool when no decode has rented a buffer for <paramref name="idleMilliseconds"/> and something was
    /// rented since the last trim. Returns true when it trimmed.
    /// </summary>
    internal static bool TrimSamplePoolIfIdle(long idleMilliseconds)
    {
        if (Interlocked.Read(ref s_rentsSinceTrim) == 0
            || Environment.TickCount64 - Interlocked.Read(ref s_lastRentTicks) < idleMilliseconds)
        {
            return false;
        }

        TrimSamplePool();
        return true;
    }

    /// <summary>
    /// Replaces <paramref name="data"/> with a pooled array of at least <paramref name="length"/> samples (contents
    /// undefined), returning the old one to <see cref="SamplePool"/>.
    /// </summary>
    internal static void RentSamples(ref int[] data, int length)
    {
        if (data.Length != 0)
        {
            SamplePool.Return(data);
        }
        data = SamplePool.Rent(length);
        Volatile.Write(ref s_lastRentTicks, Environment.TickCount64);
        if (Volatile.Read(ref s_rentsSinceTrim) == 0)
        {
            Interlocked.Exchange(ref s_rentsSinceTrim, 1);
        }
    }

    /// <summary>
    /// Returns the sample buffers to the shared pool and drops oversized scratch (call once the decoded
    /// components have been consumed).
    /// </summary>
    public void TrimBuffers()
    {
        for (var i = 0; i < _comps.Length; i++)
        {
            if (_comps[i].Data.Length != 0)
            {
                SamplePool.Return(_comps[i].Data);
                _comps[i].Data = [];
            }
        }
        for (var i = 0; i < _tileComps.Length; i++)
        {
            if (_tileComps[i].Data.Length != 0)
            {
                SamplePool.Return(_tileComps[i].Data);
                _tileComps[i].Data = [];
            }
        }
        if (_tileDataBuffer is { Length: > RetainedBytes })
        {
            _tileDataBuffer = null;
        }
        if (_ppmBuffer is { Length: > RetainedBytes })
        {
            _ppmBuffer = null;
        }
        if (_pptBuffer is { Length: > RetainedBytes })
        {
            _pptBuffer = null;
        }
        if (_tcps.Length > 256)
        {
            _tcps = [];
        }
    }

    // Pinned scratch buffers (pinned object heap), grown on demand and reused across calls.
    private byte[]? _ppmBuffer;
    private byte[]? _pptBuffer;

    private static byte* EnsurePinned(ref byte[]? buffer, int length)
    {
        if (buffer is null || buffer.Length < length)
        {
            buffer = GC.AllocateUninitializedArray<byte>(Math.Max(length, 64), pinned: true);
        }
        return (byte*)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(buffer));
    }
}
