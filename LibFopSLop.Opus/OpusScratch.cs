// Per-thread scratch buffers for the static CELT helpers, so encode/decode do not allocate per frame.
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE-Opus.txt)

namespace LibFopSLop.Opus;

/// <summary>
/// Reusable zeroed scratch arrays keyed by call site. Each slot belongs to one function, so nested calls never share a
/// buffer; arrays are per thread because the helpers are static and encoders/decoders may run on several threads.
/// </summary>
internal static class OpusScratch
{
    public const int BandsNorm = 0;
    public const int BandsScratch = 1;
    public const int BandsXSave = 2;
    public const int BandsYSave = 3;
    public const int BandsXSave2 = 4;
    public const int BandsYSave2 = 5;
    public const int BandsNormSave2 = 6;
    public const int PitchXLp4 = 7;
    public const int PitchYLp4 = 8;
    public const int PitchXcorr = 9;
    public const int PitchYyLookup = 10;
    public const int IirY = 11;
    private const int SlotCount = 12;

    [ThreadStatic]
    private static float[]?[]? _floats;

    [ThreadStatic]
    private static byte[]? _thetaBytes;

    [ThreadStatic]
    private static RangeCoder? _ecSave;

    [ThreadStatic]
    private static RangeCoder? _ecSave2;

    /// <summary>A zeroed array of at least <paramref name="length"/> floats for <paramref name="slot"/>.</summary>
    public static float[] Floats(int slot, int length)
    {
        var slots = _floats ??= new float[]?[SlotCount];
        var array = slots[slot];
        if (array is null || array.Length < length)
        {
            array = new float[Math.Max(length, 16)];
            slots[slot] = array;
        }
        else
        {
            Array.Clear(array, 0, length);
        }

        return array;
    }

    public static byte[] ThetaRdoBytes() => _thetaBytes ??= new byte[1275];

    public static RangeCoder EcSave() => _ecSave ??= new RangeCoder();

    public static RangeCoder EcSave2() => _ecSave2 ??= new RangeCoder();
}
