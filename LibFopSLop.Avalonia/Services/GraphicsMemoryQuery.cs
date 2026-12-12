using System.Runtime.InteropServices;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// One graphics adapter's memory as reported by DXGI, plus the viewer's VRAM budget estimate.
    /// <see cref="BudgetBytes"/> follows the Windows viewer's fallback when OpenGL exposes no total:
    /// the local budget is capped to 25% of physical memory for Intel shared-memory parts, while
    /// discrete adapters use their dedicated memory (llwindowwin32.cpp:5599-5716).
    /// </summary>
    public sealed record GraphicsMemoryInfo(
        string AdapterName,
        uint VendorId,
        long DedicatedVideoMemoryBytes,
        long SharedSystemMemoryBytes,
        long PhysicalMemoryBytes,
        long BudgetBytes)
    {
        public bool IsIntel => VendorId == 0x8086
            || AdapterName.Contains("Intel", StringComparison.OrdinalIgnoreCase);

        public long DedicatedMegabytes => DedicatedVideoMemoryBytes / (1024 * 1024);

        public long SharedMegabytes => SharedSystemMemoryBytes / (1024 * 1024);

        public long PhysicalMegabytes => PhysicalMemoryBytes / (1024 * 1024);

        public long BudgetMegabytes => BudgetBytes / (1024 * 1024);
    }

    /// <summary>
    /// Reads the graphics adapter's dedicated/shared memory and the machine's physical memory.
    /// OpenGL ES (ANGLE/D3D11) has no portable VRAM total, so on Windows this asks DXGI for the same
    /// adapter descriptors the official viewer logs, matching the adapter named in GL_RENDERER when
    /// one does. Returns null on non-Windows hosts or when DXGI is unavailable; callers keep their
    /// name-based preset choice in that case. <see cref="LastResult"/> records the reason for /status.
    /// </summary>
    public static class GraphicsMemoryQuery
    {
        private static readonly Guid IidIdxgiFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
        private static string? s_cachedRenderer;
        private static GraphicsMemoryInfo? s_cachedInfo;
        private static bool s_queried;

        /// <summary>
        /// Why the last <see cref="Query"/> produced (or failed to produce) a result, for /status. A
        /// missing memory total must never break rendering, so failures are recorded instead of thrown.
        /// </summary>
        public static string LastResult { get; private set; } = "not-queried";

        /// <summary>
        /// The adapter memory for <paramref name="rendererName"/> (the GL_RENDERER string), or null.
        /// The result is computed once per distinct renderer string.
        /// </summary>
        public static GraphicsMemoryInfo? Query(string? rendererName)
        {
            rendererName ??= string.Empty;
            if (s_queried == true && string.Equals(s_cachedRenderer, rendererName, StringComparison.Ordinal) == true)
            {
                return s_cachedInfo;
            }

            s_cachedInfo = QueryCore(rendererName);
            s_cachedRenderer = rendererName;
            s_queried = true;
            return s_cachedInfo;
        }

        /// <summary>
        /// The official fallback budget in bytes. Intel shared-memory parts cap the local budget at
        /// 25% of physical memory (falling back to a 2048 MB cap when physical memory is unknown);
        /// other adapters use dedicated memory.
        /// </summary>
        public static long EstimateBudgetBytes(
            uint vendorId,
            string adapterName,
            long dedicatedVideoMemoryBytes,
            long sharedSystemMemoryBytes,
            long physicalMemoryBytes)
        {
            var isIntel = vendorId == 0x8086
                || adapterName.Contains("Intel", StringComparison.OrdinalIgnoreCase);
            if (isIntel)
            {
                var cap = physicalMemoryBytes > 0
                    ? physicalMemoryBytes / 4
                    : 2048L * 1024 * 1024;
                var shared = sharedSystemMemoryBytes > 0 ? sharedSystemMemoryBytes : cap;
                return Math.Max(dedicatedVideoMemoryBytes, Math.Min(shared, cap));
            }

            return dedicatedVideoMemoryBytes > 0 ? dedicatedVideoMemoryBytes : sharedSystemMemoryBytes;
        }

        private static GraphicsMemoryInfo? QueryCore(string rendererName)
        {
            if (OperatingSystem.IsWindows() == false)
            {
                LastResult = "not-windows";
                return null;
            }

            try
            {
                var physical = QueryPhysicalMemoryBytes();
                var adapters = new List<DxgiAdapterDescription>();
                if (TryQueryAdapters(adapters) == false || adapters.Count == 0)
                {
                    LastResult = "no-adapters";
                    return null;
                }

                // Prefer the adapter whose description appears in GL_RENDERER; ANGLE spells it inside
                // its "ANGLE (vendor, description, ...)" wrapper. Otherwise take the adapter with the
                // most dedicated memory, like the official viewer's adapter selection.
                var best = adapters[0];
                var matched = rendererName.Length > 0
                    && rendererName.Contains(best.Description, StringComparison.OrdinalIgnoreCase);
                if (matched == false)
                {
                    foreach (var adapter in adapters)
                    {
                        if (adapter.DedicatedVideoMemory > best.DedicatedVideoMemory)
                        {
                            best = adapter;
                        }

                        if (rendererName.Length > 0
                            && adapter.Description.Length > 0
                            && rendererName.Contains(adapter.Description, StringComparison.OrdinalIgnoreCase))
                        {
                            best = adapter;
                            matched = true;
                            break;
                        }
                    }
                }

                var dedicated = (long)best.DedicatedVideoMemory;
                var shared = (long)best.SharedSystemMemory;
                LastResult = matched
                    ? "ok (matched GL_RENDERER)"
                    : "ok (adapter with most dedicated memory)";
                return new GraphicsMemoryInfo(
                    best.Description,
                    best.VendorId,
                    dedicated,
                    shared,
                    physical,
                    EstimateBudgetBytes(best.VendorId, best.Description, dedicated, shared, physical));
            }
            catch (Exception exception)
            {
                // The query feeds a preset and a diagnostic; it must never take the renderer down with it.
                LastResult = $"{exception.GetType().Name}: {exception.Message}";
                return null;
            }
        }

        private static bool TryQueryAdapters(List<DxgiAdapterDescription> adapters)
        {
            var iid = IidIdxgiFactory1;
            if (CreateDXGIFactory1(ref iid, out var factory) < 0 || factory == IntPtr.Zero)
            {
                return false;
            }

            try
            {
                var enumerate = Marshal.GetDelegateForFunctionPointer<EnumAdapters1Delegate>(
                    MethodPointer(factory, FactoryEnumAdapters1Slot));
                for (uint index = 0; ; index++)
                {
                    if (enumerate(factory, index, out var adapter) != 0 || adapter == IntPtr.Zero)
                    {
                        break;
                    }

                    try
                    {
                        var getDescription = Marshal.GetDelegateForFunctionPointer<GetDesc1Delegate>(
                            MethodPointer(adapter, AdapterGetDesc1Slot));
                        if (getDescription(adapter, out var description) >= 0
                            && (description.Flags & AdapterFlagSoftware) == 0)
                        {
                            description.Description ??= string.Empty;
                            if (description.Description.Contains("Microsoft Basic Render Driver", StringComparison.OrdinalIgnoreCase) == false)
                            {
                                adapters.Add(description);
                            }
                        }
                    }
                    finally
                    {
                        Release(adapter);
                    }
                }
            }
            finally
            {
                Release(factory);
            }

            return adapters.Count > 0;
        }

        private static IntPtr MethodPointer(IntPtr instance, int slot)
        {
            var table = Marshal.ReadIntPtr(instance);
            return Marshal.ReadIntPtr(table, slot * IntPtr.Size);
        }

        private static long QueryPhysicalMemoryBytes()
        {
            var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            return GlobalMemoryStatusEx(ref status) ? (long)status.TotalPhysical : 0;
        }

        private const int FactoryEnumAdapters1Slot = 12;
        private const int AdapterGetDesc1Slot = 10;
        private const int IUnknownReleaseSlot = 2;
        private const uint AdapterFlagSoftware = 2;

        private delegate int EnumAdapters1Delegate(IntPtr self, uint index, out IntPtr adapter);

        private delegate int GetDesc1Delegate(IntPtr self, out DxgiAdapterDescription description);

        private delegate uint ReleaseDelegate(IntPtr self);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DxgiAdapterDescription
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string Description;

            public uint VendorId;

            public uint DeviceId;

            public uint SubSysId;

            public uint Revision;

            public nuint DedicatedVideoMemory;

            public nuint DedicatedSystemMemory;

            public nuint SharedSystemMemory;

            public long AdapterLuid;

            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatusEx
        {
            public uint Length;

            public uint MemoryLoad;

            public ulong TotalPhysical;

            public ulong AvailablePhysical;

            public ulong TotalPageFile;

            public ulong AvailablePageFile;

            public ulong TotalVirtual;

            public ulong AvailableVirtual;

            public ulong AvailableExtendedVirtual;
        }

        private static uint Release(IntPtr instance)
        {
            var release = Marshal.GetDelegateForFunctionPointer<ReleaseDelegate>(
                MethodPointer(instance, IUnknownReleaseSlot));
            return release(instance);
        }

        [DllImport("dxgi.dll", ExactSpelling = true)]
        private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
    }
}
