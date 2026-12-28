using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Egl;
using Avalonia.OpenGL.Surfaces;
using Avalonia.Platform;
using Avalonia.Platform.Surfaces;

namespace LibFopSLop.Avalonia.Services;

/// <summary>
/// A window surface for the low-latency composition mode whose buffers keep their pictures. The framework's own
/// (<c>DxgiRenderTarget</c>) does not say so, and then every frame is drawn into a layer as large as the window which is
/// copied to the window whole, whatever changed. With this one the framework draws the changed part straight into the window's buffer; it
/// keeps account of what each of the buffers has missed (<see cref="IPartialPresentationFeature"/>).
/// <para>Any failure to set it up leaves the window with the framework's own surface.</para>
/// </summary>
[SupportedOSPlatform("windows")]
public static class RetainedSwapChain
{
    private static volatile bool s_direct = Environment.GetEnvironmentVariable("LIBFOPSLOP_PRESENT")?.Trim().ToLowerInvariant() != "copy";
    private static int s_generation;
    private static long s_frames;
    private static long s_wholeFrames;

    /// <summary>What became of it, for /status.</summary>
    public static string State { get; private set; } = "not asked for";

    public static long Frames => Interlocked.Read(ref s_frames);

    /// <summary>Frames of which nearly the whole window was drawn.</summary>
    public static long WholeFrames => Interlocked.Read(ref s_wholeFrames);

    /// <summary>False takes the framework's way by a layer, for comparisons; can be switched at any time.</summary>
    public static bool Direct
    {
        get => s_direct;
        set
        {
            if (s_direct != value)
            {
                s_direct = value;
                // The framework has no record of what was drawn in the other way
                Interlocked.Increment(ref s_generation);
            }
        }
    }

    /// <summary>Called when the framework has set up its services and before the first window.</summary>
    public static void Install()
    {
        try
        {
            var contract = typeof(Win32PlatformOptions).Assembly.GetType("Avalonia.Win32.IWindowsSurfaceFactory", throwOnError: true)!;
            var factory = AvaloniaLocator.Current.GetService(contract);
            if (factory?.GetType().Name != "DxgiConnection")
            {
                State = $"not used: windows are made by {factory?.GetType().Name ?? "no factory"}";
                return;
            }

            var proxy = DispatchProxy.Create(contract, typeof(FactoryProxy));
            ((FactoryProxy)proxy).Inner = factory;
            var binding = typeof(AvaloniaLocator).GetMethods()
                .First(static method => method is { Name: "Bind", IsGenericMethodDefinition: true } && method.GetParameters().Length == 0)
                .MakeGenericMethod(contract)
                .Invoke(AvaloniaLocator.CurrentMutable, null)!;
            binding.GetType().GetMethods()
                .First(static method => method.Name == "ToConstant")
                .MakeGenericMethod(contract)
                .Invoke(binding, [proxy]);
            State = "waiting for a window";
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            State = "failed: " + (exception.InnerException ?? exception).Message;
        }
    }

    /// <summary>Stands in for the framework's factory, whose contract is internal.</summary>
    public class FactoryProxy : DispatchProxy
    {
        internal object? Inner { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var result = targetMethod!.Invoke(Inner, args);
            return OperatingSystem.IsWindows()
                && result is IGlPlatformSurface surface
                && args is [EglGlPlatformSurface.IEglWindowGlPlatformSurfaceInfo window]
                ? new Surface(window, surface)
                : result;
        }
    }

    [SupportedOSPlatform("windows")]
    private sealed class Surface(EglGlPlatformSurface.IEglWindowGlPlatformSurfaceInfo window, IGlPlatformSurface original) : IGlPlatformSurface
    {
        public IGlPlatformSurfaceRenderTarget CreateGlRenderTarget(IGlContext context)
        {
            try
            {
                var target = new Target(window, (EglContext)context);
                State = "in use";
                return target;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                State = "failed: " + (exception.InnerException ?? exception).Message;
                return original.CreateGlRenderTarget(context);
            }
        }
    }

    /// <summary>One of the window's buffers. After a resize, a failure or a switch there are new ones, so that nothing old is relied on.</summary>
    internal sealed class RetainedBuffer : IPartialPresentationBuffer
    {
        public bool IsValid { get; set; } = true;

        public bool Equals(IPartialPresentationBuffer? other) => ReferenceEquals(this, other);
    }

    /// <summary>Which buffer comes next: a sequential swap chain hands them out in turn.</summary>
    internal sealed class BufferRing
    {
        private readonly RetainedBuffer[] _buffers;
        private int _next;

        public BufferRing(int count)
        {
            _buffers = new RetainedBuffer[count];
            Invalidate();
        }

        public RetainedBuffer Next => _buffers[_next];

        public void Presented()
        {
            _next = (_next + 1) % _buffers.Length;
        }

        public void Invalidate()
        {
            for (var index = 0; index < _buffers.Length; index++)
            {
                if (_buffers[index] is { } old)
                {
                    old.IsValid = false;
                }

                _buffers[index] = new RetainedBuffer();
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private sealed class Target : EglPlatformSurfaceRenderTargetBase, IGlPlatformSurfaceRenderTarget
    {
        private const int BufferCount = 2;
        private readonly EglGlPlatformSurface.IEglWindowGlPlatformSurfaceInfo _window;
        private readonly MethodInfo _wrapTexture;
        private readonly BufferRing _buffers = new(BufferCount);
        private readonly Dxgi.Present _present;
        private readonly Dxgi.GetBuffer _getBuffer;
        private readonly Dxgi.ResizeBuffers _resizeBuffers;
        private IntPtr _swapChain;
        private IntPtr _texture;
        private EglSurface? _surface;
        private (int Width, int Height) _client;
        private int _generation = Volatile.Read(ref s_generation);

        public Target(EglGlPlatformSurface.IEglWindowGlPlatformSurfaceInfo window, EglContext context)
            : base(context)
        {
            _window = window;
            var display = context.Display.GetType();
            _wrapTexture = display.GetMethod("WrapDirect3D11Texture", [typeof(IntPtr), typeof(int), typeof(int), typeof(int), typeof(int)])
                ?? throw new NotSupportedException("The display cannot wrap a Direct3D texture.");
            var device = (IntPtr)(display.GetMethod("GetDirect3DDevice", Type.EmptyTypes)?.Invoke(context.Display, null)
                ?? throw new NotSupportedException("The display has no Direct3D device."));
            _client = Dxgi.ClientSize(window.Handle);
            _swapChain = Dxgi.CreateSequentialSwapChain(device, window.Handle, _client.Width, _client.Height, BufferCount);
            _present = ComCalls.Method<Dxgi.Present>(_swapChain, 8);
            _getBuffer = ComCalls.Method<Dxgi.GetBuffer>(_swapChain, 9);
            _resizeBuffers = ComCalls.Method<Dxgi.ResizeBuffers>(_swapChain, 13);
        }

        // Not the base's own property: the base would ask EGL for the age of the buffer, which ANGLE does not know
        RenderTargetProperties IGlPlatformSurfaceRenderTarget.Properties => new()
        {
            SupportsPartialPresentation = s_direct,
            IsSuitableForDirectRendering = s_direct && Context.StencilSize >= 8,
        };

        public override IGlPlatformSurfaceRenderingSession BeginDrawCore(IRenderTarget.RenderTargetSceneInfo sceneInfo)
        {
            ObjectDisposedException.ThrowIf(_swapChain == IntPtr.Zero, this);
            var restore = Context.EnsureCurrent();
            var isStarted = false;
            try
            {
                var client = Dxgi.ClientSize(_window.Handle);
                if (client != _client)
                {
                    _client = client;
                    ReleaseBuffer();
                    Marshal.ThrowExceptionForHR(_resizeBuffers(_swapChain, BufferCount, (uint)client.Width, (uint)client.Height, Dxgi.FormatBgra8, Dxgi.AllowTearing));
                    _buffers.Invalidate();
                }

                var generation = Volatile.Read(ref s_generation);
                if (generation != _generation)
                {
                    _generation = generation;
                    _buffers.Invalidate();
                }

                var size = _window.Size;
                if (_surface is null)
                {
                    var textureId = Dxgi.Texture2D;
                    Marshal.ThrowExceptionForHR(_getBuffer(_swapChain, 0, ref textureId, out _texture));
                    _surface = (EglSurface)_wrapTexture.Invoke(Context.Display, [_texture, 0, 0, size.Width, size.Height])!;
                }

                var session = new Session(this, size, s_direct);
                session.Inner = BeginDraw(_surface, size, _window.Scaling, session.Finish, isYFlipped: true);
                session.Restore = restore;
                isStarted = true;
                return session;
            }
            finally
            {
                if (isStarted == false)
                {
                    ReleaseBuffer();
                    _buffers.Invalidate();
                    restore.Dispose();
                }
            }
        }

        public override void Dispose()
        {
            base.Dispose();
            _buffers.Invalidate();
            ReleaseBuffer();
            ComCalls.Release(ref _swapChain);
        }

        private void ReleaseBuffer()
        {
            _surface?.Dispose();
            _surface = null;
            ComCalls.Release(ref _texture);
        }

        private sealed class Session(Target target, PixelSize size, bool direct) : IGlPlatformSurfaceRenderingSessionWithPartialPresentation, IPartialPresentationFeature
        {
            private bool _succeeded = direct == false;

            public IGlPlatformSurfaceRenderingSession Inner { get; set; } = null!;

            public IDisposable? Restore { get; set; }

            public IGlContext Context => Inner.Context;

            public PixelSize Size => Inner.Size;

            public double Scaling => Inner.Scaling;

            public bool IsYFlipped => Inner.IsYFlipped;

            public IPartialPresentationFeature? PartialPresentation => direct ? this : null;

            public IPartialPresentationBuffer? Buffer { get; } = target._buffers.Next;

            public void SetDirtyRects(ReadOnlySpan<PixelRect> frameDirtyRects, ReadOnlySpan<PixelRect> bufferDirtyRects)
            {
                var area = 0L;
                foreach (var rect in bufferDirtyRects)
                {
                    area += (long)rect.Width * rect.Height;
                }

                if (area * 10 >= (long)size.Width * size.Height * 9)
                {
                    Interlocked.Increment(ref s_wholeFrames);
                }
            }

            public void Succeeded()
            {
                _succeeded = true;
            }

            /// <summary>The drawing commands are on their way: show the buffer, if they are all there.</summary>
            public void Finish()
            {
                if (_succeeded == false)
                {
                    target._buffers.Invalidate();
                    return;
                }

                // Not for the display's refresh: the framework's timer waits for that before it draws
                var result = target._present(target._swapChain, 0, 0);
                Interlocked.Increment(ref s_frames);
                if (result == 0)
                {
                    target._buffers.Presented();
                }
                else
                {
                    // Covered, minimised or lost: no telling which buffer is next
                    target._buffers.Invalidate();
                }
            }

            public void Dispose()
            {
                try
                {
                    Inner.Dispose();
                }
                finally
                {
                    Restore?.Dispose();
                    Restore = null;
                }
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static class Dxgi
    {
        public const uint FormatBgra8 = 87;
        public const uint AllowTearing = 2048;
        private const uint UsageRenderTarget = 0x20;
        private const uint FlipSequential = 3;
        private const uint AlphaIgnore = 3;
        private const uint NoAltEnterOrPrintScreen = 2 | 4;
        public static readonly Guid Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
        private static readonly Guid s_device = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
        private static readonly Guid s_factory2 = new("50c83a1c-e072-4c48-87b0-3630fa36a6d0");

        [StructLayout(LayoutKind.Sequential)]
        private struct SwapChainDescription
        {
            public uint Width;
            public uint Height;
            public uint Format;
            public int Stereo;
            public uint SampleCount;
            public uint SampleQuality;
            public uint Usage;
            public uint BufferCount;
            public uint Scaling;
            public uint SwapEffect;
            public uint AlphaMode;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        public delegate int Present(IntPtr self, uint interval, uint flags);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        public delegate int GetBuffer(IntPtr self, uint index, ref Guid id, out IntPtr buffer);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        public delegate int ResizeBuffers(IntPtr self, uint count, uint width, uint height, uint format, uint flags);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetAdapter(IntPtr self, out IntPtr adapter);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetParent(IntPtr self, ref Guid id, out IntPtr parent);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int MakeWindowAssociation(IntPtr self, IntPtr window, uint flags);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateSwapChainForHwnd(
            IntPtr self, IntPtr device, IntPtr window, ref SwapChainDescription description, IntPtr fullScreen, IntPtr output, out IntPtr swapChain);

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern int GetClientRect(IntPtr window, out Rect rect);

        public static (int Width, int Height) ClientSize(IntPtr window)
        {
            GetClientRect(window, out var rect);
            return (rect.Right - rect.Left, rect.Bottom - rect.Top);
        }

        public static IntPtr CreateSequentialSwapChain(IntPtr device, IntPtr window, int width, int height, uint buffers)
        {
            var dxgiDevice = IntPtr.Zero;
            var adapter = IntPtr.Zero;
            var factory = IntPtr.Zero;
            try
            {
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(device, in s_device, out dxgiDevice));
                Marshal.ThrowExceptionForHR(ComCalls.Method<GetAdapter>(dxgiDevice, 7)(dxgiDevice, out adapter));
                var factoryId = s_factory2;
                Marshal.ThrowExceptionForHR(ComCalls.Method<GetParent>(adapter, 6)(adapter, ref factoryId, out factory));
                var description = new SwapChainDescription
                {
                    Width = (uint)width,
                    Height = (uint)height,
                    Format = FormatBgra8,
                    SampleCount = 1,
                    Usage = UsageRenderTarget,
                    BufferCount = buffers,
                    SwapEffect = FlipSequential,
                    AlphaMode = AlphaIgnore,
                    Flags = AllowTearing,
                };
                Marshal.ThrowExceptionForHR(ComCalls.Method<CreateSwapChainForHwnd>(factory, 15)(
                    factory, dxgiDevice, window, ref description, IntPtr.Zero, IntPtr.Zero, out var swapChain));
                ComCalls.Method<MakeWindowAssociation>(factory, 8)(factory, window, NoAltEnterOrPrintScreen);
                return swapChain;
            }
            finally
            {
                ComCalls.Release(ref factory);
                ComCalls.Release(ref adapter);
                ComCalls.Release(ref dxgiDevice);
            }
        }
    }
}
