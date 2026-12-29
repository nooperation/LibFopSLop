using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Controls;

/// <summary>
/// Writes texture array layers through Direct3D itself where OpenGL ES is ANGLE on Direct3D 11. ANGLE makes a texture in system memory for
/// every mip level of every layer it writes, copies into that and drops it; <c>UpdateSubresource</c> leaves the copying to the driver.
/// <para>ANGLE does not tell which Direct3D texture is behind one of OpenGL's. It does bind that texture for a draw, though, so a draw of one
/// pixel from it shows which it is (<see cref="Resolve"/>). The one of our own that is drawn from just before proves that the
/// binding is the new draw's and not a leftover.</para>
/// <para>Tried on a texture of its own when the context is made; anything unexpected leaves the viewer with OpenGL's way.</para>
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class DirectTextureWriter
{
    private const uint CurrentProgram = 0x8B8D;
    private const uint VertexArrayBinding = 0x85B5;
    private const uint DrawFramebufferBinding = 0x8CA6;
    private const uint ReadFramebufferBinding = 0x8CAA;
    private const uint ViewportState = 0x0BA2;
    // Without a mipmapped filter a shader is given the first level only
    private const int NearestMipmapNearest = 0x2700;
    private const int Rgba8 = 0x8058;
    private const int Dxt1 = 0x83F0;
    private static readonly Guid s_texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    // One BC1 block each of plain red and plain green
    private static readonly byte[] s_red = [0x00, 0xF8, 0x00, 0xF8, 0, 0, 0, 0];
    private static readonly byte[] s_green = [0xE0, 0x07, 0xE0, 0x07, 0, 0, 0, 0];
    private readonly OpenGlApi _api;
    private readonly uint _program;
    private readonly int _placeLocation;
    private readonly uint _textureUnit;
    private readonly GetShaderResources _getShaderResources;
    private readonly UpdateSubresource _updateSubresource;
    private readonly HashSet<IntPtr> _known = [];
    private IntPtr _device;
    private IntPtr _context;
    private uint _vertexArray;
    private uint _framebuffer;
    private uint _target;
    private uint _ownTexture;
    private IntPtr _ownPointer;

    private DirectTextureWriter(OpenGlApi api, IntPtr device, uint program, int textureUnit)
    {
        _api = api;
        _program = program;
        _textureUnit = OpenGlApi.Texture0 + (uint)textureUnit;
        _device = device;
        Marshal.AddRef(_device);
        ComCalls.Method<GetImmediateContext>(device, 40)(device, out _context);
        _getShaderResources = ComCalls.Method<GetShaderResources>(_context, 73);
        _updateSubresource = ComCalls.Method<UpdateSubresource>(_context, 48);
        _placeLocation = api.GetUniformLocation(program, "uPlace");
        api.GetIntegerv!(CurrentProgram, out var before);
        // Past the shader variants' bookkeeping, which is not to notice
        api.RawUseProgram(program);
        api.RawUniform1i(api.GetUniformLocation(program, "uPage"), textureUnit);
        api.RawUseProgram((uint)before);
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void GetImmediateContext(IntPtr self, out IntPtr context);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void GetShaderResources(IntPtr self, uint first, uint count, out IntPtr view);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void UpdateSubresource(IntPtr self, IntPtr resource, uint subresource, IntPtr box, IntPtr data, uint rowPitch, uint depthPitch);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void GetResource(IntPtr self, out IntPtr resource);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void GetDescription(IntPtr self, out TextureDescription description);

    [StructLayout(LayoutKind.Sequential)]
    internal struct TextureDescription
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public uint SampleCount;
        public uint SampleQuality;
        public uint Usage;
        public uint BindFlags;
        public uint CpuAccess;
        public uint MiscFlags;
    }

    /// <summary>What became of it, for /status.</summary>
    public static string State { get; private set; } = "not asked for";

    /// <summary>Why the last texture was not found, for /status.</summary>
    public static string? LastFailure { get; private set; }

    /// <summary>
    /// Null where it cannot be used. The array texture to write is expected on <paramref name="textureUnit"/>; the context is new and current.
    /// </summary>
    public static DirectTextureWriter? TryCreate(OpenGlApi api, IGlContext glContext, Func<string, string, uint> link, int textureUnit)
    {
        if (api.GetIntegerv is null || api.GetIntegervArray is null || api.GenFramebuffers is null || api.DeleteFramebuffers is null
            || api.FramebufferTexture2D is null || api.ReadPixels is null || api.TexStorage3D is null || api.TexStorage2D is null)
        {
            State = "not used: functions are missing";
            return null;
        }

        DirectTextureWriter? writer = null;
        try
        {
            var display = glContext.GetType().GetProperty("Display")?.GetValue(glContext);
            var device = (IntPtr)(display?.GetType().GetMethod("GetDirect3DDevice", Type.EmptyTypes)?.Invoke(display, null) ?? IntPtr.Zero);
            if (device == IntPtr.Zero)
            {
                State = "not used: the display has no Direct3D device";
                return null;
            }

            writer = new DirectTextureWriter(api, device, link(VertexSource, FragmentSource), textureUnit);
            State = writer.Prepare(textureUnit);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            State = "failed: " + (exception.InnerException ?? exception).Message;
        }

        if (State == "in use")
        {
            return writer;
        }

        writer?.Delete(api);
        return null;
    }

    private const string VertexSource = """
        #version 300 es
        void main()
        {
            gl_Position = vec4(gl_VertexID == 1 ? 3.0 : -1.0, gl_VertexID == 2 ? 3.0 : -1.0, 0.0, 1.0);
        }
        """;

    private const string FragmentSource = """
        #version 300 es
        precision mediump float;
        uniform mediump sampler2DArray uPage;
        uniform int uPlace;
        out vec4 outputColor;
        void main()
        {
            outputColor = texelFetch(uPage, ivec3(0, 0, uPlace >> 4), uPlace & 15);
        }
        """;

    /// <summary>
    /// The Direct3D texture behind an array texture, with a reference held until <see cref="Forget"/>; zero when that cannot be told for
    /// certain. Leaves the texture bound to the unit, and the unit active.
    /// </summary>
    public IntPtr Resolve(uint texture, WorldTextureArrayClass shape, int layers)
    {
        using var state = new SavedState(_api);
        // Said again: what the caller believes to be the active unit may be out of date
        _api.ActiveTexture(_textureUnit);
        _api.BindTexture(OpenGlApi.Texture2DArray, _ownTexture);
        Draw(0, 0);
        var first = BoundTexture();
        _api.BindTexture(OpenGlApi.Texture2DArray, texture);
        if (first != IntPtr.Zero)
        {
            Marshal.Release(first);
        }

        if (first == IntPtr.Zero || first != _ownPointer)
        {
            LastFailure = first == IntPtr.Zero ? "no texture was bound for the first draw" : "another texture was bound for the first draw";
            return IntPtr.Zero;
        }

        Draw(0, 0);
        return Accept(BoundTexture(), shape, layers);
    }

    /// <summary>Gives a texture back that is about to be deleted.</summary>
    public void Forget(ref IntPtr texture)
    {
        _known.Remove(texture);
        ComCalls.Release(ref texture);
    }

    /// <summary>Writes one whole mip level of one layer. The bytes are taken over before it returns.</summary>
    public void Write(IntPtr texture, WorldTextureArrayClass shape, int layer, int level, byte[] data)
    {
        var (rowPitch, bytes) = LevelSize(shape, level);
        if (data.Length < bytes)
        {
            throw new ArgumentException("The mip level is shorter than its size asks for.", nameof(data));
        }

        var pixels = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            _updateSubresource(
                _context, texture, (uint)((layer * shape.Levels) + level), IntPtr.Zero, pixels.AddrOfPinnedObject(), (uint)rowPitch, (uint)bytes);
        }
        finally
        {
            pixels.Free();
        }
    }

    /// <summary>Bytes of a row of blocks and of the whole level.</summary>
    internal static (int RowPitch, int Bytes) LevelSize(WorldTextureArrayClass shape, int level)
    {
        var across = (Math.Max(1, shape.Width >> level) + 3) / 4;
        var down = (Math.Max(1, shape.Height >> level) + 3) / 4;
        var rowPitch = across * WorldViewport.SeasoningBlockBytes(shape.InternalFormat);
        return (rowPitch, rowPitch * down);
    }

    /// <summary>Whether a texture is what OpenGL was asked for, block-compressed of the same block size included.</summary>
    internal static bool Matches(in TextureDescription description, WorldTextureArrayClass shape, int layers)
    {
        // DXGI: BC1 is 70 to 72, BC2 73 to 75, BC3 76 to 78, BC4 79 to 81, BC5 82 to 84, BC7 97 to 99
        var blockBytes = description.Format switch
        {
            >= 70 and <= 72 or >= 79 and <= 81 => 8,
            >= 73 and <= 78 or >= 82 and <= 84 or >= 97 and <= 99 => 16,
            _ => 0,
        };
        return blockBytes == WorldViewport.SeasoningBlockBytes(shape.InternalFormat)
            && description.Width == shape.Width
            && description.Height == shape.Height
            && description.MipLevels == shape.Levels
            && description.ArraySize == layers
            && description.SampleCount == 1
            // D3D11_USAGE_DEFAULT: the others cannot be written this way
            && description.Usage == 0;
    }

    /// <summary>Deletes everything, through an interface that does nothing when the context is gone already.</summary>
    public void Delete(OpenGlApi api)
    {
        if (_vertexArray != 0)
        {
            api.DeleteVertexArrays(1, ref _vertexArray);
        }

        if (_framebuffer != 0)
        {
            api.DeleteFramebuffers!(1, ref _framebuffer);
        }

        if (_target != 0)
        {
            api.DeleteTextures(1, ref _target);
        }

        if (_ownTexture != 0)
        {
            api.DeleteTextures(1, ref _ownTexture);
        }

        api.DeleteProgram(_program);
        _known.Clear();
        ComCalls.Release(ref _ownPointer);
        ComCalls.Release(ref _context);
        ComCalls.Release(ref _device);
    }

    /// <summary>Makes what the draws need and tries everything once; answers "in use" or what was wrong.</summary>
    private string Prepare(int textureUnit)
    {
        _api.ActiveTexture(OpenGlApi.Texture0 + (uint)textureUnit);
        _api.GenTextures(1, out _target);
        _api.BindTexture(OpenGlApi.Texture2D, _target);
        _api.TexStorage2D!(OpenGlApi.Texture2D, 1, Rgba8, 1, 1);
        _api.BindTexture(OpenGlApi.Texture2D, 0);
        _api.GenVertexArrays(1, out _vertexArray);
        _api.GenFramebuffers!(1, out _framebuffer);
        var trial = 0u;
        var trialPointer = IntPtr.Zero;
        try
        {
            using var state = new SavedState(_api);
            _api.BindFramebuffer(OpenGlApi.Framebuffer, _framebuffer);
            _api.FramebufferTexture2D!(OpenGlApi.Framebuffer, OpenGlApi.ColorAttachment0, OpenGlApi.Texture2D, _target, 0);
            var ownShape = new WorldTextureArrayClass(Dxt1, 4, 4, 1);
            _ownTexture = CreateArray(ownShape, 2);
            Draw(0, 0);
            _ownPointer = Accept(BoundTexture(), ownShape, 2);
            if (_ownPointer == IntPtr.Zero)
            {
                return "not used: the texture behind OpenGL's was not found";
            }

            var trialShape = new WorldTextureArrayClass(Dxt1, 8, 8, 2);
            trial = CreateArray(trialShape, 3);
            trialPointer = Resolve(trial, trialShape, 3);
            if (trialPointer == IntPtr.Zero)
            {
                return "not used: a second texture was not found";
            }

            byte[] red = [.. s_red, .. s_red, .. s_red, .. s_red];
            byte[] green = [.. s_green, .. s_green, .. s_green, .. s_green];
            for (var layer = 0; layer < 3; layer++)
            {
                Write(trialPointer, trialShape, layer, 0, layer == 1 ? red : green);
                Write(trialPointer, trialShape, layer, 1, layer == 1 ? s_green : s_red);
            }

            for (var layer = 0; layer < 3; layer++)
            {
                for (var level = 0; level < 2; level++)
                {
                    if (ReadsRed(layer, level) != ((layer == 1) == (level == 0)))
                    {
                        return "not used: what was written did not come back";
                    }
                }
            }

            return (_api.GetError?.Invoke() ?? 0) == 0 ? "in use" : "not used: OpenGL reported an error";
        }
        finally
        {
            _api.BindTexture(OpenGlApi.Texture2DArray, 0);
            if (trialPointer != IntPtr.Zero)
            {
                Forget(ref trialPointer);
            }

            if (trial != 0)
            {
                _api.DeleteTextures(1, ref trial);
            }

            _api.ActiveTexture(OpenGlApi.Texture0);
        }
    }

    private uint CreateArray(WorldTextureArrayClass shape, int layers)
    {
        _api.GenTextures(1, out var texture);
        _api.BindTexture(OpenGlApi.Texture2DArray, texture);
        _api.TexParameteri(OpenGlApi.Texture2DArray, OpenGlApi.TextureMinFilter, NearestMipmapNearest);
        _api.TexParameteri(OpenGlApi.Texture2DArray, OpenGlApi.TextureMagFilter, OpenGlApi.Nearest);
        _api.TexParameteri(OpenGlApi.Texture2DArray, OpenGlApi.TextureMaxLevel, shape.Levels - 1);
        _api.TexStorage3D!(OpenGlApi.Texture2DArray, shape.Levels, shape.InternalFormat, shape.Width, shape.Height, layers);
        return texture;
    }

    private void Draw(int layer, int level)
    {
        _api.BindFramebuffer(OpenGlApi.Framebuffer, _framebuffer);
        _api.Viewport(0, 0, 1, 1);
        _api.BindVertexArray(_vertexArray);
        _api.RawUseProgram(_program);
        _api.RawUniform1i(_placeLocation, (layer << 4) | level);
        _api.RawDrawArrays(OpenGlApi.Triangles, 0, 3);
    }

    private bool ReadsRed(int layer, int level)
    {
        Draw(layer, level);
        var pixel = new byte[4];
        var pinned = GCHandle.Alloc(pixel, GCHandleType.Pinned);
        try
        {
            _api.ReadPixels!(0, 0, 1, 1, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, pinned.AddrOfPinnedObject());
        }
        finally
        {
            pinned.Free();
        }

        return pixel[0] > 200 && pixel[1] < 50;
    }

    /// <summary>What the last draw read from, with a reference; zero for nothing. The program has this one texture, so it is in the first place.</summary>
    private IntPtr BoundTexture()
    {
        _getShaderResources(_context, 0, 1, out var view);
        if (view == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        var resource = IntPtr.Zero;
        try
        {
            // ID3D11View
            ComCalls.Method<GetResource>(view, 7)(view, out resource);
            return resource != IntPtr.Zero && Marshal.QueryInterface(resource, in s_texture2D, out var texture) == 0 ? texture : IntPtr.Zero;
        }
        finally
        {
            ComCalls.Release(ref resource);
            ComCalls.Release(ref view);
        }
    }

    private IntPtr Accept(IntPtr texture, WorldTextureArrayClass shape, int layers)
    {
        if (texture == IntPtr.Zero)
        {
            LastFailure = "no texture was bound";
            return IntPtr.Zero;
        }

        // ID3D11Texture2D
        ComCalls.Method<GetDescription>(texture, 10)(texture, out var description);
        if (Matches(description, shape, layers) && _known.Add(texture))
        {
            return texture;
        }

        LastFailure = $"{description.Width}x{description.Height}, {description.MipLevels} levels, {description.ArraySize} layers, format {description.Format}, usage {description.Usage} for {shape}, {layers} layers";
        Marshal.Release(texture);
        return IntPtr.Zero;
    }

    /// <summary>What a draw changes and the frame relies on. ANGLE answers these questions without the graphics card.</summary>
    private readonly struct SavedState : IDisposable
    {
        private readonly OpenGlApi _api;
        private readonly int _program;
        private readonly int _vertexArray;
        private readonly int _drawFramebuffer;
        private readonly int _readFramebuffer;
        private readonly int[] _viewport = new int[4];

        public SavedState(OpenGlApi api)
        {
            _api = api;
            api.GetIntegerv!(CurrentProgram, out _program);
            api.GetIntegerv(VertexArrayBinding, out _vertexArray);
            api.GetIntegerv(DrawFramebufferBinding, out _drawFramebuffer);
            api.GetIntegerv(ReadFramebufferBinding, out _readFramebuffer);
            api.GetIntegervArray!(ViewportState, _viewport);
        }

        public void Dispose()
        {
            _api.RawUseProgram((uint)_program);
            _api.BindVertexArray((uint)_vertexArray);
            _api.BindFramebuffer(OpenGlApi.DrawFramebuffer, (uint)_drawFramebuffer);
            _api.BindFramebuffer(OpenGlApi.ReadFramebuffer, (uint)_readFramebuffer);
            _api.Viewport(_viewport[0], _viewport[1], _viewport[2], _viewport[3]);
        }
    }
}
