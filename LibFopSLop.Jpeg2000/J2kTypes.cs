// Port of OpenJPEG j2k.h / tcd.h / opj_intmath.h decoder structures (see docs/jpeg2000-upstream.md).
// Copyright (c) 2002-2014, Universite catholique de Louvain (UCL), Belgium, and the OpenJPEG contributors.
// SPDX-License-Identifier: BSD-2-Clause (see LICENSE-OpenJPEG.txt)

using System.Runtime.CompilerServices;

namespace LibFopSLop.Jpeg2000;

/// <summary>Codestream constants (j2k.h, openjpeg.h).</summary>
internal static class J2k
{
    public const int MsSoc = 0xff4f;
    public const int MsSot = 0xff90;
    public const int MsSod = 0xff93;
    public const int MsEoc = 0xffd9;
    public const int MsCap = 0xff50;
    public const int MsSiz = 0xff51;
    public const int MsCod = 0xff52;
    public const int MsCoc = 0xff53;
    public const int MsCpf = 0xff59;
    public const int MsRgn = 0xff5e;
    public const int MsQcd = 0xff5c;
    public const int MsQcc = 0xff5d;
    public const int MsPoc = 0xff5f;
    public const int MsTlm = 0xff55;
    public const int MsPlm = 0xff57;
    public const int MsPlt = 0xff58;
    public const int MsPpm = 0xff60;
    public const int MsPpt = 0xff61;
    public const int MsSop = 0xff91;
    public const int MsEph = 0xff92;
    public const int MsCrg = 0xff63;
    public const int MsCom = 0xff64;
    public const int MsCbd = 0xff78;
    public const int MsMcc = 0xff75;
    public const int MsMct = 0xff74;
    public const int MsMco = 0xff77;

    public const uint CpCstyPrt = 0x01;
    public const uint CpCstySop = 0x02;
    public const uint CpCstyEph = 0x04;
    public const uint CcpCstyPrt = 0x01;

    public const uint CblkStyLazy = 0x01;
    public const uint CblkStyReset = 0x02;
    public const uint CblkStyTermAll = 0x04;
    public const uint CblkStyVsc = 0x08;
    public const uint CblkStyPterm = 0x10;
    public const uint CblkStySegSym = 0x20;
    public const uint CblkStyHt = 0x40;
    public const uint CblkStyHtMixed = 0x80;

    public const uint QntStyNoQnt = 0;
    public const uint QntStySiQnt = 1;
    public const uint QntStySeQnt = 2;

    public const int MaxResolutionLevels = 33; // OPJ_J2K_MAXRLVLS
    public const int MaxBands = 3 * MaxResolutionLevels - 2; // OPJ_J2K_MAXBANDS
    public const int MaxPocs = 32; // J2K_MAX_POCS
    public const int DefaultSegments = 10; // OPJ_J2K_DEFAULT_NB_SEGS
    public const int CodeBlockDataExtra = 2; // OPJ_COMMON_CBLK_DATA_EXTRA
}

internal enum ProgressionOrder
{
    Unknown = -1,
    Lrcp = 0,
    Rlcp = 1,
    Rpcl = 2,
    Pcrl = 3,
    Cprl = 4,
}

/// <summary>opj_stepsize_t.</summary>
internal struct StepSize
{
    public int Expn;
    public int Mant;
}

/// <summary>opj_tccp_t: tile-component coding parameters.</summary>
internal sealed class TileComponentParameters
{
    public uint Csty;
    public uint NumResolutions;
    public uint CblkW;
    public uint CblkH;
    public uint CblkSty;
    public uint QmfbId;
    public uint QntSty;
    public readonly StepSize[] StepSizes = new StepSize[J2k.MaxBands];
    public uint NumGuardBits;
    public int RoiShift;
    public readonly uint[] PrcW = new uint[J2k.MaxResolutionLevels];
    public readonly uint[] PrcH = new uint[J2k.MaxResolutionLevels];
    public int DcLevelShift;

    public void CopyFrom(TileComponentParameters source)
    {
        Csty = source.Csty;
        NumResolutions = source.NumResolutions;
        CblkW = source.CblkW;
        CblkH = source.CblkH;
        CblkSty = source.CblkSty;
        QmfbId = source.QmfbId;
        QntSty = source.QntSty;
        source.StepSizes.AsSpan().CopyTo(StepSizes);
        NumGuardBits = source.NumGuardBits;
        RoiShift = source.RoiShift;
        source.PrcW.AsSpan().CopyTo(PrcW);
        source.PrcH.AsSpan().CopyTo(PrcH);
        DcLevelShift = source.DcLevelShift;
    }

    public void Clear()
    {
        Csty = NumResolutions = CblkW = CblkH = CblkSty = QmfbId = QntSty = NumGuardBits = 0;
        RoiShift = DcLevelShift = 0;
        StepSizes.AsSpan().Clear();
        PrcW.AsSpan().Clear();
        PrcH.AsSpan().Clear();
    }
}

/// <summary>opj_poc_t (decoder subset).</summary>
internal struct ProgressionChange
{
    public uint ResNo0;
    public uint CompNo0;
    public uint LayNo1;
    public uint ResNo1;
    public uint CompNo1;
    public ProgressionOrder Prg;
}

/// <summary>A byte range of the codestream (or of a decoder-owned buffer).</summary>
internal struct ByteRange
{
    public int Offset;
    public int Length;
}

/// <summary>opj_tcp_t: tile coding parameters plus the collected tile-part data.</summary>
internal sealed class TileParameters
{
    public uint Csty;
    public ProgressionOrder Prg;
    public uint NumLayers;
    public uint NumLayersToDecode;
    public uint Mct;
    public readonly ProgressionChange[] Pocs = new ProgressionChange[J2k.MaxPocs];
    public uint NumPocs;
    public bool HasPoc;
    public bool Cod;
    public TileComponentParameters[] Tccps = [];

    // PPT markers (Zppt index -> source range); merged at decode time.
    public bool Ppt;
    public ByteRange[] PptMarkers = [];
    public int PptMarkerCount;

    // Tile-part bookkeeping and data (ranges of the source codestream, in tile-part order).
    public int CurrentTilePartNumber = -1;
    public uint NbTileParts;
    public ByteRange[] DataParts = new ByteRange[1];
    public int DataPartCount;
    public bool HasData;

    public void EnsureComponents(int count)
    {
        if (Tccps.Length < count)
        {
            var grown = new TileComponentParameters[count];
            Array.Copy(Tccps, grown, Tccps.Length);
            for (var i = Tccps.Length; i < count; i++)
            {
                grown[i] = new TileComponentParameters();
            }
            Tccps = grown;
        }
    }

    /// <summary>opj_j2k_copy_default_tcp_and_create_tcd: copy the main-header defaults into a tile.</summary>
    public void CopyDefaults(TileParameters source, int componentCount)
    {
        Csty = source.Csty;
        Prg = source.Prg;
        NumLayers = source.NumLayers;
        NumLayersToDecode = source.NumLayersToDecode;
        Mct = source.Mct;
        source.Pocs.AsSpan().CopyTo(Pocs);
        NumPocs = source.NumPocs;
        HasPoc = source.HasPoc;
        Cod = false;
        Ppt = false;
        PptMarkerCount = 0;
        CurrentTilePartNumber = -1;
        NbTileParts = 0;
        DataPartCount = 0;
        HasData = false;
        EnsureComponents(componentCount);
        for (var i = 0; i < componentCount; i++)
        {
            Tccps[i].CopyFrom(source.Tccps[i]);
        }
    }

    public void ResetDefaults(int componentCount)
    {
        Csty = 0;
        Prg = ProgressionOrder.Lrcp;
        NumLayers = NumLayersToDecode = Mct = NumPocs = 0;
        HasPoc = Cod = Ppt = HasData = false;
        PptMarkerCount = 0;
        CurrentTilePartNumber = -1;
        NbTileParts = 0;
        DataPartCount = 0;
        Pocs.AsSpan().Clear();
        EnsureComponents(componentCount);
        for (var i = 0; i < componentCount; i++)
        {
            Tccps[i].Clear();
        }
    }

    public void AddDataPart(int offset, int length)
    {
        if (DataPartCount == DataParts.Length)
        {
            Array.Resize(ref DataParts, DataParts.Length * 2);
        }
        DataParts[DataPartCount++] = new ByteRange { Offset = offset, Length = length };
        HasData = true;
    }
}

/// <summary>opj_image_comp_t (decoder subset).</summary>
internal sealed class ImageComponent
{
    public uint Dx;
    public uint Dy;
    public uint W;
    public uint H;
    public uint X0;
    public uint Y0;
    public uint Prec;
    public bool Signed;
    public uint ResNoDecoded;
    public uint Factor;
    public int[] Data = [];
    public bool HasData;

    /// <summary>
    /// Port extension: <see cref="Data"/> still holds pre-shift samples (ints for 5/3, float bits for 9/7) because
    /// the RGBA output fuses opj_tcd_dc_level_shift_decode into its interleave pass.
    /// </summary>
    public bool DcShiftPending;
    public int DcShift;
    public bool DcShiftFloat;
}

/// <summary>opj_tcd_seg_t.</summary>
internal struct Segment
{
    public uint Len;
    public uint NumPasses;
    public uint RealNumPasses;
    public uint MaxPasses;
    public uint NumNewPasses;
    public uint NewLen;
}

/// <summary>opj_tcd_seg_data_chunk_t: offset into the tile data buffer.</summary>
internal struct DataChunk
{
    public int Offset;
    public uint Len;
}

/// <summary>opj_tcd_cblk_dec_t.</summary>
internal sealed class CodeBlock
{
    public int X0;
    public int Y0;
    public int X1;
    public int Y1;
    public uint Mb;
    public uint NumBps;
    public uint NumLenBits;
    public uint NumNewPasses;
    public uint NumSegs;
    public uint RealNumSegs;
    public Segment[] Segs = [];
    public DataChunk[] Chunks = [];
    public uint NumChunks;
    /// <summary>Data was missing: later packets add nothing to this block any more.</summary>
    public bool Corrupted;

    /// <summary>opj_tcd_code_block_dec_allocate: keep the buffers, reset the state.</summary>
    public void Reset()
    {
        Mb = NumBps = NumLenBits = NumNewPasses = NumSegs = RealNumSegs = NumChunks = 0;
        Corrupted = false;
        Segs.AsSpan().Clear();
    }
}

/// <summary>opj_tcd_precinct_t.</summary>
internal sealed class Precinct
{
    public int X0;
    public int Y0;
    public int X1;
    public int Y1;
    public uint Cw;
    public uint Ch;
    public CodeBlock[] Blocks = [];
    public readonly TagTree InclusionTree = new();
    public readonly TagTree ImsbTree = new();
}

/// <summary>opj_tcd_band_t.</summary>
internal sealed class Band
{
    public int X0;
    public int Y0;
    public int X1;
    public int Y1;
    public uint BandNo;
    public Precinct[] Precincts = [];
    public uint PrecinctCount;
    public int NumBps;
    public float StepSize;

    public bool IsEmpty
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => X1 - X0 == 0 || Y1 - Y0 == 0;
    }
}

/// <summary>opj_tcd_resolution_t.</summary>
internal sealed class Resolution
{
    public int X0;
    public int Y0;
    public int X1;
    public int Y1;
    public uint Pw;
    public uint Ph;
    public uint NumBands;
    public readonly Band[] Bands = [new Band(), new Band(), new Band()];
}

/// <summary>opj_tcd_tilecomp_t.</summary>
internal sealed class TileComponent
{
    public int X0;
    public int Y0;
    public int X1;
    public int Y1;
    public uint CompNo;
    public uint NumResolutions;
    public uint MinimumNumResolutions;
    public Resolution[] Resolutions = [];

    /// <summary>Decoded samples (int for 5/3, float bits for 9/7), stride = width of the lowest decoded resolution.</summary>
    public int[] Data = [];
}

/// <summary>opj_intmath.h helpers.</summary>
internal static class IntMath
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int IntCeilDiv(int a, int b) => (int)(((long)a + b - 1) / b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint UIntCeilDiv(uint a, uint b) => (uint)(((ulong)a + b - 1) / b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int IntCeilDivPow2(int a, int b) => (int)((a + ((long)1 << b) - 1) >> b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Int64CeilDivPow2(long a, int b) => (int)((a + ((long)1 << b) - 1) >> b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint UIntCeilDivPow2(uint a, uint b) => (uint)((a + ((ulong)1 << (int)b) - 1) >> (int)b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int IntFloorDivPow2(int a, int b) => a >> b;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint UIntFloorDivPow2(uint a, uint b) => a >> (int)b;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint UIntAddSaturate(uint a, uint b)
    {
        var sum = (ulong)a + b;
        return sum > uint.MaxValue ? uint.MaxValue : (uint)sum;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint UInt64CeilDivResUInt32(ulong a, ulong b) => (uint)((a + b - 1) / b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint UIntFloorLog2(uint a)
    {
        uint l;
        for (l = 0; a > 1; l++)
        {
            a >>= 1;
        }
        return l;
    }
}

/// <summary>Thrown for malformed or unsupported codestreams.</summary>
public sealed class Jpeg2000Exception : Exception
{
    public Jpeg2000Exception(string message) : base(message)
    {
    }
}
