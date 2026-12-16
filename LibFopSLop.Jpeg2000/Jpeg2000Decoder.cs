namespace LibFopSLop.Jpeg2000;

/// <summary>Main-header information of a JPEG 2000 codestream.</summary>
public readonly record struct Jpeg2000Info(int Width, int Height, int Components, int ResolutionLevels, int Layers);

/// <summary>A decoded image as top-down RGBA8 (4 bytes per pixel).</summary>
public sealed class Jpeg2000Bitmap
{
    public Jpeg2000Bitmap(int width, int height, int components, byte[] rgba, bool hasAlpha)
    {
        Width = width;
        Height = height;
        Components = components;
        Rgba = rgba;
        HasAlpha = hasAlpha;
    }

    public int Width { get; }
    public int Height { get; }

    /// <summary>Number of codestream components (1 = luminance, 2 = luminance + alpha, 3 = RGB, 4 = RGBA).</summary>
    public int Components { get; }

    public byte[] Rgba { get; }

    /// <summary>True when the image carries an alpha component with at least one value below 255.</summary>
    public bool HasAlpha { get; }
}

/// <summary>
/// Decoder for raw JPEG 2000 codestreams (J2C, as used by Second Life textures), a C# port of the OpenJPEG
/// decoder (see UPSTREAM.md). Thread-safe: each thread uses its own decoder state with reusable buffers.
/// </summary>
public static class Jpeg2000Decoder
{
    [ThreadStatic]
    private static J2kDecoder? t_decoder;

    private static J2kDecoder Instance => t_decoder ??= new J2kDecoder();

    /// <summary>
    /// Largest image component (in samples) the decoder will allocate; larger headers are rejected with
    /// <see cref="Jpeg2000Exception"/>. Bounds the memory a corrupt or hostile codestream can request (upstream
    /// relies on allocation failure). Default 4096 x 4096; Second Life textures are at most 2048 x 2048.
    /// </summary>
    public static long MaxComponentPixels { get; set; } = 4096L * 4096;

    /// <summary>Reads the main header. Returns false when the data is not a readable codestream.</summary>
    public static bool TryReadInfo(ReadOnlySpan<byte> codestream, out Jpeg2000Info info)
    {
        try
        {
            var header = Instance.ReadHeader(Unwrap(codestream));
            info = new Jpeg2000Info(header.Width, header.Height, header.Components, header.ResolutionLevels, header.Layers);
            return true;
        }
        catch (Jpeg2000Exception)
        {
            info = default;
            return false;
        }
    }

    /// <summary>
    /// Returns the codestream inside a JP2 file (the contents of its first 'jp2c' box), or the input unchanged
    /// when it is not a JP2 file. JP2 colour/palette/channel boxes are not interpreted (OpenJPEG's jp2.c is not
    /// ported); Second Life assets are raw codestreams.
    /// </summary>
    public static ReadOnlySpan<byte> Unwrap(ReadOnlySpan<byte> data)
    {
        // JP2 signature box: length 12, type 'jP  ', contents 0D 0A 87 0A.
        if (data.Length < 12 || data[0] != 0 || data[1] != 0 || data[2] != 0 || data[3] != 12
            || data[4] != 0x6a || data[5] != 0x50 || data[6] != 0x20 || data[7] != 0x20)
        {
            return data;
        }
        var position = 0;
        while (position + 8 <= data.Length)
        {
            ulong length = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data[position..]);
            var type = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data[(position + 4)..]);
            var header = 8;
            if (length == 1)
            {
                if (position + 16 > data.Length)
                {
                    break;
                }
                length = System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(data[(position + 8)..]);
                header = 16;
            }
            else if (length == 0)
            {
                length = (ulong)(data.Length - position); // box extends to the end of the file
            }
            if (length < (ulong)header)
            {
                break;
            }
            if (type == 0x6a703263) // 'jp2c'
            {
                var available = data.Length - position - header;
                var contents = (int)Math.Min(length - (ulong)header, (ulong)available);
                return data.Slice(position + header, contents);
            }
            if (length > (ulong)(data.Length - position))
            {
                break;
            }
            position += (int)length;
        }
        throw new Jpeg2000Exception("JP2 file without a contiguous codestream box.");
    }

    /// <summary>
    /// The number of resolution levels to discard for a <paramref name="maxDimension"/> cap: the decoded image
    /// stays at least as large as the cap (callers downsample the rest); 0 means no cap.
    /// </summary>
    public static int SelectReduction(in Jpeg2000Info info, int maxDimension)
    {
        if (maxDimension <= 0)
        {
            return 0;
        }
        // Discard a level only while the next level down still covers the cap, so callers downsample the
        // remainder (a 700 px image capped at 600 stays full size; 2048 capped at 1024 decodes at half).
        var longest = Math.Max(info.Width, info.Height);
        var reduce = 0;
        while (reduce < info.ResolutionLevels - 1 && (longest >> (reduce + 1)) >= maxDimension)
        {
            reduce++;
        }
        return reduce;
    }

    /// <summary>
    /// Decodes to top-down RGBA8. <paramref name="reduce"/> discards that many resolution levels;
    /// <paramref name="layers"/> limits the quality layers (0 = all). Truncated codestreams decode what is present.
    /// </summary>
    /// <param name="maxThreads">
    /// Upper bound on threads decoding the code-blocks of one tile (1 = the calling thread only). Large images
    /// split their tier-1 work across the thread pool; small ones always stay on the caller.
    /// </param>
    /// <exception cref="Jpeg2000Exception">The codestream is invalid or unsupported.</exception>
    public static Jpeg2000Bitmap DecodeRgba(ReadOnlySpan<byte> codestream, int reduce = 0, int layers = 0, int maxThreads = 1)
    {
        var decoder = Instance;
        try
        {
            var comps = decoder.Decode(Unwrap(codestream), reduce, layers, maxThreads);
            if (comps.Length == 0)
            {
                throw new Jpeg2000Exception("The codestream has no components.");
            }
            var first = comps[0];
            var width = (int)first.W;
            var height = (int)first.H;
            if (width <= 0 || height <= 0)
            {
                throw new Jpeg2000Exception("The decoded image is empty.");
            }
            var rgba = GC.AllocateUninitializedArray<byte>(checked(width * height * 4));
            var hasAlpha = ToRgba(comps, width, height, rgba);
            return new Jpeg2000Bitmap(width, height, comps.Length, rgba, hasAlpha);
        }
        finally
        {
            decoder.TrimBuffers();
        }
    }

    /// <summary>
    /// Decodes the raw component samples (after DC level shift; one int per sample). For tests and tools.
    /// </summary>
    public static int[][] DecodeComponents(ReadOnlySpan<byte> codestream, int reduce, int layers, out int[] widths, out int[] heights, out int[] precisions, out bool[] signed, int maxThreads = 1)
    {
        var decoder = Instance;
        try
        {
            return CopyComponents(decoder.Decode(Unwrap(codestream), reduce, layers, maxThreads), out widths, out heights, out precisions, out signed);
        }
        finally
        {
            decoder.TrimBuffers();
        }
    }

    private static int[][] CopyComponents(ReadOnlySpan<ImageComponent> comps, out int[] widths, out int[] heights, out int[] precisions, out bool[] signed)
    {
        var result = new int[comps.Length][];
        widths = new int[comps.Length];
        heights = new int[comps.Length];
        precisions = new int[comps.Length];
        signed = new bool[comps.Length];
        for (var i = 0; i < comps.Length; i++)
        {
            var comp = comps[i];
            widths[i] = (int)comp.W;
            heights[i] = (int)comp.H;
            precisions[i] = (int)comp.Prec;
            signed[i] = comp.Signed;
            result[i] = comp.Data.AsSpan(0, (int)(comp.W * comp.H)).ToArray();
        }
        return result;
    }

    private static unsafe bool ToRgba(ReadOnlySpan<ImageComponent> comps, int width, int height, byte[] rgba)
    {
        var count = comps.Length;
        var pixels = width * height;
        fixed (byte* dst = rgba)
        {
            if (count >= 3)
            {
                WriteChannel(comps[0], width, height, dst, 0);
                WriteChannel(comps[1], width, height, dst, 1);
                WriteChannel(comps[2], width, height, dst, 2);
                if (count >= 4)
                {
                    WriteChannel(comps[3], width, height, dst, 3);
                    return AnyAlphaBelowOpaque(dst, pixels);
                }
                FillAlpha(dst, pixels);
                return false;
            }

            WriteChannel(comps[0], width, height, dst, 0);
            for (var i = 0; i < pixels; i++)
            {
                var l = dst[i * 4];
                dst[i * 4 + 1] = l;
                dst[i * 4 + 2] = l;
            }
            if (count == 2)
            {
                WriteChannel(comps[1], width, height, dst, 3);
                return AnyAlphaBelowOpaque(dst, pixels);
            }
            FillAlpha(dst, pixels);
            return false;
        }
    }

    private static unsafe void FillAlpha(byte* dst, int pixels)
    {
        for (var i = 0; i < pixels; i++)
        {
            dst[i * 4 + 3] = 255;
        }
    }

    private static unsafe bool AnyAlphaBelowOpaque(byte* dst, int pixels)
    {
        for (var i = 0; i < pixels; i++)
        {
            if (dst[i * 4 + 3] != 255)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Converts one component to 8 bits into channel <paramref name="channel"/>. 8-bit unsigned samples are
    /// truncated to a byte exactly like the official viewer (LLImageJ2COJ); other precisions are rescaled and
    /// signed samples re-centred. Sub-sampled components are expanded by nearest sample.
    /// </summary>
    private static unsafe void WriteChannel(ImageComponent comp, int width, int height, byte* dst, int channel)
    {
        var compW = (int)comp.W;
        var compH = (int)comp.H;
        var prec = (int)comp.Prec;
        var offset = comp.Signed ? 1 << (prec - 1) : 0;
        fixed (int* src = comp.Data)
        {
            if (compW == width && compH == height && prec == 8 && offset == 0)
            {
                var pixels = width * height;
                for (var i = 0; i < pixels; i++)
                {
                    dst[i * 4 + channel] = (byte)src[i];
                }
                return;
            }

            for (var y = 0; y < height; y++)
            {
                var sy = compH == height ? y : Math.Min(compH - 1, (int)((long)y * compH / height));
                var row = src + (long)sy * compW;
                var outRow = dst + (long)y * width * 4 + channel;
                for (var x = 0; x < width; x++)
                {
                    var sx = compW == width ? x : Math.Min(compW - 1, (int)((long)x * compW / width));
                    var v = row[sx] + offset;
                    if (prec > 8)
                    {
                        v >>= prec - 8;
                    }
                    else if (prec < 8)
                    {
                        v = (v << (8 - prec)) | (v >> Math.Max(0, 2 * prec - 8));
                    }
                    outRow[x * 4] = (byte)Math.Clamp(v, 0, 255);
                }
            }
        }
    }
}
