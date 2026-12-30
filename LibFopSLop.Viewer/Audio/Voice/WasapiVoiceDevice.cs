using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using LibFopSLop.Client.Voice;

namespace LibFopSLop.Avalonia.Audio.Voice
{
    /// <summary>
    /// Windows voice endpoint over WASAPI shared mode (COM interop, no packages). Each stream runs on its own MTA thread
    /// registered with MMCSS ("Pro Audio"). Streams are event driven, ask Windows to convert from 48 kHz float
    /// (AUTOCONVERTPCM), and use ~20 ms buffers. Voice uses the communications role by default, as VoIP clients do; the
    /// sounds of the world use the ordinary one. An invalidated device (unplugged) is reopened on the default endpoint
    /// after 500 ms. A stream on the default endpoint moves along when Windows gets another one, and a stream whose chosen
    /// endpoint was missing goes there as soon as it is back.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class WasapiVoiceDevice : IVoiceAudioDevice
    {
        private const int SampleRate = 48000;
        /// <summary>
        /// Device buffer: 200 ms of room. Render keeps only an adaptive queue in it (see <see cref="StreamWorker"/>), and
        /// capture drains whatever arrived, so the size adds no latency by itself. A 20 ms buffer starved whenever a
        /// garbage collection paused the (managed) audio thread for longer, which is what made voice choppy (V14).
        /// </summary>
        private const long BufferDuration100Ns = 2_000_000;

        /// <summary>Render queue bounds and steps in milliseconds (V14).</summary>
        private const int MinimumQueueMs = 40;
        private const int MaximumQueueMs = 160;
        private const int QueueGrowMs = 20;
        private const int QueueShrinkMs = 10;
        private static readonly long QueueShrinkAfterTicks = System.Diagnostics.Stopwatch.Frequency * 30;
        private const int AudclntShareModeShared = 0;
        private const int AudclntStreamFlagsEventCallback = 0x00040000;
        private const int AudclntStreamFlagsAutoConvertPcm = unchecked((int)0x80000000);
        private const int AudclntStreamFlagsSrcDefaultQuality = 0x08000000;
        private const int AudclntBufferFlagsSilent = 0x2;
        private const int DeviceStateActive = 0x1;
        private const int ClsCtxAll = 0x17;
        private const int StgmRead = 0;
        private const int EDataFlowRender = 0;
        private const int EDataFlowCapture = 1;
        private const int ERoleConsole = 0;
        private const int ERoleCommunications = 2;

        private static readonly Guid IidAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
        private static readonly Guid IidAudioRenderClient = new("F294ACFC-3146-4483-A7BF-ADDCA7C260E2");
        private static readonly Guid IidAudioCaptureClient = new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
        private static readonly Guid SubtypeIeeeFloat = new("00000003-0000-0010-8000-00aa00389b71");

        private readonly object _gate = new();
        private readonly int _role;
        private StreamWorker? _render;
        private StreamWorker? _capture;

        public WasapiVoiceDevice(bool isForVoice = true)
        {
            _role = isForVoice ? ERoleCommunications : ERoleConsole;
        }

        public string OutputName => _render?.EndpointName ?? string.Empty;
        public string InputName => _capture?.EndpointName ?? string.Empty;
        public bool IsPlaying => _render?.Running == true;
        public bool IsCapturing => _capture?.Running == true;
        public string? LastError => _render?.LastError ?? _capture?.LastError;
        public long RenderStarvations => _render?.Starvations ?? 0;
        public long RenderLateWakes => _render?.LateWakes ?? 0;
        public int RenderMoves => _render?.Moves ?? 0;
        public double TakeMaxRenderFillMs() => _render?.TakeMaxFillMs() ?? 0;

        /// <summary>Audio the render loop currently keeps queued in the device, in milliseconds (adaptive, V14).</summary>
        public int RenderQueueMs => _render?.QueueMs ?? 0;

        public void StartPlayback(IVoiceAudioSource source, string? outputId = null)
        {
            lock (_gate)
            {
                _render?.Stop();
                _render = new StreamWorker(EDataFlowRender, _role, outputId, 2, source, null);
                _render.Start();
            }
        }

        public void StopPlayback()
        {
            lock (_gate)
            {
                _render?.Stop();
                _render = null;
            }
        }

        public void StartCapture(Action<ReadOnlySpan<float>> onSamples, string? inputId = null)
        {
            lock (_gate)
            {
                _capture?.Stop();
                _capture = new StreamWorker(EDataFlowCapture, _role, inputId, 1, null, onSamples);
                _capture.Start();
            }
        }

        public void StopCapture()
        {
            lock (_gate)
            {
                _capture?.Stop();
                _capture = null;
            }
        }

        public IReadOnlyList<VoiceAudioEndpoint> ListOutputs() => ListEndpoints(EDataFlowRender, _role);

        public IReadOnlyList<VoiceAudioEndpoint> ListInputs() => ListEndpoints(EDataFlowCapture, _role);

        /// <summary>Diagnostics: as if Windows had said that the default output is another one now.</summary>
        internal void PretendDefaultChanged() => _render?.OnDefaultDeviceChanged(EDataFlowRender, _role, "pretended");

        public void Dispose()
        {
            StopPlayback();
            StopCapture();
        }

        private static IReadOnlyList<VoiceAudioEndpoint> ListEndpoints(int flow, int role)
        {
            var result = new List<VoiceAudioEndpoint>();
            try
            {
                var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                string? defaultId = null;
                if (enumerator.GetDefaultAudioEndpoint(flow, role, out var defaultDevice) == 0)
                {
                    defaultDevice.GetId(out defaultId);
                }

                Check(enumerator.EnumAudioEndpoints(flow, DeviceStateActive, out var collection));
                Check(collection.GetCount(out var count));
                for (var i = 0; i < count; i++)
                {
                    if (collection.Item(i, out var device) == 0 && device.GetId(out var id) == 0)
                    {
                        result.Add(new VoiceAudioEndpoint(id, FriendlyName(device), id == defaultId));
                    }
                }
            }
            catch (COMException)
            {
                // No audio service or endpoints: an empty list.
            }

            return result;
        }

        private static string FriendlyName(IMMDevice device)
        {
            if (device.OpenPropertyStore(StgmRead, out var store) != 0)
            {
                return string.Empty;
            }

            var key = new PropertyKey(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14); // PKEY_Device_FriendlyName
            if (store.GetValue(ref key, out var value) != 0)
            {
                return string.Empty;
            }

            try
            {
                return value.Vt == 31 && value.Pointer != IntPtr.Zero ? Marshal.PtrToStringUni(value.Pointer) ?? string.Empty : string.Empty;
            }
            finally
            {
                PropVariantClear(ref value);
            }
        }

        private static void Check(int hr)
        {
            if (hr < 0)
            {
                Marshal.ThrowExceptionForHR(hr);
            }
        }

        private static WaveFormatExtensible FloatFormat(int channels) => new()
        {
            FormatTag = 0xFFFE,
            Channels = (ushort)channels,
            SamplesPerSec = SampleRate,
            AvgBytesPerSec = SampleRate * channels * 4,
            BlockAlign = (ushort)(channels * 4),
            BitsPerSample = 32,
            Size = 22,
            ValidBitsPerSample = 32,
            ChannelMask = channels == 2 ? 0x3 : 0x4, // front left|right, or front center
            SubFormat = SubtypeIeeeFloat,
        };

        /// <summary>One render or capture stream and its thread.</summary>
        private sealed class StreamWorker : IMMNotificationClient
        {
            private readonly int _flow;
            private readonly int _role;
            private readonly string? _deviceId;
            private readonly int _channels;
            private readonly IVoiceAudioSource? _source;
            private readonly Action<ReadOnlySpan<float>>? _sink;
            private readonly Thread _thread;
            private volatile bool _stop;
            // The endpoint in use, and whether Windows said since that the stream belongs on another one
            private volatile string? _endpointId;
            private volatile bool _move;

            public StreamWorker(int flow, int role, string? deviceId, int channels, IVoiceAudioSource? source, Action<ReadOnlySpan<float>>? sink)
            {
                _flow = flow;
                _role = role;
                _deviceId = deviceId;
                _channels = channels;
                _source = source;
                _sink = sink;
                _thread = new Thread(Run)
                {
                    IsBackground = true,
                    Name = flow == EDataFlowRender ? "Voice render (WASAPI)" : "Voice capture (WASAPI)",
                    Priority = ThreadPriority.Highest,
                };
                _thread.SetApartmentState(ApartmentState.MTA);
            }

            public string EndpointName { get; private set; } = string.Empty;
            public bool Running { get; private set; }
            public int Moves { get; private set; }
            public long Starvations => Interlocked.Read(ref _starvations);
            public long LateWakes => Interlocked.Read(ref _lateWakes);
            public int QueueMs => Volatile.Read(ref _queueMs);
            private int _queueMs = MinimumQueueMs;

            public double TakeMaxFillMs() => Interlocked.Exchange(ref _maxFillTicks, 0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

            private long _starvations;
            private long _lateWakes;
            private long _maxFillTicks;
            public string? LastError { get; private set; }

            public void Start() => _thread.Start();

            public void Stop()
            {
                _stop = true;
                if (Thread.CurrentThread != _thread)
                {
                    _thread.Join(1000);
                }
            }

            // Windows calls these on a thread of its own and must not be kept waiting
            public int OnDefaultDeviceChanged(int flow, int role, string? id)
            {
                if (flow == _flow && role == _role && _endpointId is { } current && current != id && current != _deviceId)
                {
                    _move = true;
                }

                return 0;
            }

            public int OnDeviceStateChanged(string? id, int state)
            {
                if (state == DeviceStateActive && _deviceId is not null && id == _deviceId && _endpointId is { } current && current != id)
                {
                    _move = true;
                }

                return 0;
            }

            public int OnDeviceAdded(string? id) => 0;

            public int OnDeviceRemoved(string? id) => 0;

            public int OnPropertyValueChanged(string? id, PropertyKey key) => 0;

            private void Run()
            {
                var taskIndex = 0;
                var mmcss = AvSetMmThreadCharacteristicsW("Pro Audio", ref taskIndex);
                var watched = Watch();
                try
                {
                    var useRequested = true;
                    while (!_stop)
                    {
                        try
                        {
                            RunStream(useRequested ? _deviceId : null);
                        }
                        catch (Exception exception) when (exception is COMException or InvalidCastException or ArgumentException)
                        {
                            LastError = exception.Message;
                        }

                        Running = false;
                        if (_move)
                        {
                            Moves++;
                            useRequested = true;
                            continue;
                        }

                        useRequested = false;
                        for (var waited = 0; waited < 500 && !_stop; waited += 50)
                        {
                            Thread.Sleep(50);
                        }
                    }
                }
                finally
                {
                    watched?.UnregisterEndpointNotificationCallback(this);
                    if (mmcss != IntPtr.Zero)
                    {
                        AvRevertMmThreadCharacteristics(mmcss);
                    }
                }
            }

            /// <summary>Asks to be told about other endpoints. Without that the stream only moves when its own one is gone.</summary>
            private IMMDeviceEnumerator? Watch()
            {
                try
                {
                    var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                    return enumerator.RegisterEndpointNotificationCallback(this) == 0 ? enumerator : null;
                }
                catch (Exception exception) when (exception is COMException or InvalidCastException)
                {
                    return null;
                }
            }

            private void RunStream(string? deviceId)
            {
                _move = false;
                var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                IMMDevice device;
                if (deviceId != null)
                {
                    Check(enumerator.GetDevice(deviceId, out device));
                }
                else
                {
                    Check(enumerator.GetDefaultAudioEndpoint(_flow, _role, out device));
                }

                Check(device.GetId(out var endpointId));
                _endpointId = endpointId;
                EndpointName = FriendlyName(device);
                var iid = IidAudioClient;
                Check(device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out var clientObject));
                var client = (IAudioClient)clientObject;
                var format = FloatFormat(_channels);
                Check(client.Initialize(AudclntShareModeShared,
                    AudclntStreamFlagsEventCallback | AudclntStreamFlagsAutoConvertPcm | AudclntStreamFlagsSrcDefaultQuality,
                    BufferDuration100Ns, 0, ref format, IntPtr.Zero));
                Check(client.GetBufferSize(out var bufferFrames));
                using var wake = new AutoResetEvent(false);
                Check(client.SetEventHandle(wake.SafeWaitHandle.DangerousGetHandle()));
                var scratch = new float[Math.Max(bufferFrames, 4800) * _channels];
                if (_flow == EDataFlowRender)
                {
                    var serviceIid = IidAudioRenderClient;
                    Check(client.GetService(ref serviceIid, out var renderObject));
                    var render = (IAudioRenderClient)renderObject;
                    var queueFrames = Math.Min(bufferFrames, MinimumQueueMs * SampleRate / 1000);
                    Volatile.Write(ref _queueMs, MinimumQueueMs);
                    Render(render, queueFrames, scratch);
                    Check(client.Start());
                    Running = true;
                    LastError = null;
                    try
                    {
                        // V14 counters: an empty buffer at wake-up is an audible glitch; a wake-up more than one
                        // 10 ms shared-mode period late is how one starts.
                        // The queue grows by 20 ms after each starvation (up to 160 ms) and shrinks by 10 ms after 30 s
                        // without one, so latency is only added on a machine whose pauses need it.
                        var lastWake = System.Diagnostics.Stopwatch.GetTimestamp();
                        var lastQueueChange = lastWake;
                        var lateTicks = System.Diagnostics.Stopwatch.Frequency * 20 / 1000;
                        while (!_stop && !_move)
                        {
                            wake.WaitOne(100);
                            var woke = System.Diagnostics.Stopwatch.GetTimestamp();
                            if (woke - lastWake > lateTicks)
                            {
                                Interlocked.Increment(ref _lateWakes);
                            }

                            lastWake = woke;
                            Check(client.GetCurrentPadding(out var padding));
                            var queueMs = _queueMs;
                            if (padding == 0)
                            {
                                Interlocked.Increment(ref _starvations);
                                if (queueMs < MaximumQueueMs)
                                {
                                    queueMs = Math.Min(MaximumQueueMs, queueMs + QueueGrowMs);
                                    lastQueueChange = woke;
                                }
                            }
                            else if (queueMs > MinimumQueueMs && woke - lastQueueChange > QueueShrinkAfterTicks)
                            {
                                queueMs = Math.Max(MinimumQueueMs, queueMs - QueueShrinkMs);
                                lastQueueChange = woke;
                            }

                            Volatile.Write(ref _queueMs, queueMs);
                            var target = Math.Min(bufferFrames, queueMs * SampleRate / 1000);
                            var frames = target - padding;
                            if (padding >= MinimumQueueMs / 2 * SampleRate / 1000)
                            {
                                // Enough is queued to wait 10 ms for the receive thread: take only what the source holds,
                                // so the refill after a pause does not conceal ahead of the packets still in the socket.
                                frames = Math.Min(frames, _source!.BufferedFrames);
                            }

                            Render(render, frames, scratch);
                            var fill = System.Diagnostics.Stopwatch.GetTimestamp() - woke;
                            if (fill > Interlocked.Read(ref _maxFillTicks))
                            {
                                Interlocked.Exchange(ref _maxFillTicks, fill);
                            }
                        }
                    }
                    finally
                    {
                        client.Stop();
                    }
                }
                else
                {
                    var serviceIid = IidAudioCaptureClient;
                    Check(client.GetService(ref serviceIid, out var captureObject));
                    var capture = (IAudioCaptureClient)captureObject;
                    Check(client.Start());
                    Running = true;
                    LastError = null;
                    try
                    {
                        while (!_stop && !_move)
                        {
                            wake.WaitOne(100);
                            Capture(capture, ref scratch);
                        }
                    }
                    finally
                    {
                        client.Stop();
                    }
                }
            }

            private void Render(IAudioRenderClient render, int frames, float[] scratch)
            {
                if (frames <= 0)
                {
                    return;
                }

                Check(render.GetBuffer(frames, out var data));
                var span = scratch.AsSpan(0, frames * _channels);
                _source!.Read(span);
                Marshal.Copy(scratch, 0, data, span.Length);
                Check(render.ReleaseBuffer(frames, 0));
            }

            private void Capture(IAudioCaptureClient capture, ref float[] scratch)
            {
                while (true)
                {
                    Check(capture.GetNextPacketSize(out var packetFrames));
                    if (packetFrames == 0)
                    {
                        return;
                    }

                    Check(capture.GetBuffer(out var data, out var frames, out var flags, out _, out _));
                    var count = frames * _channels;
                    if (scratch.Length < count)
                    {
                        scratch = new float[count];
                    }

                    if ((flags & AudclntBufferFlagsSilent) != 0)
                    {
                        Array.Clear(scratch, 0, count);
                    }
                    else
                    {
                        Marshal.Copy(data, scratch, 0, count);
                    }

                    Check(capture.ReleaseBuffer(frames));
                    _sink!(scratch.AsSpan(0, count));
                }
            }
        }

        // ---- Interop ----

        [DllImport("avrt.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr AvSetMmThreadCharacteristicsW(string taskName, ref int taskIndex);

        [DllImport("avrt.dll")]
        private static extern bool AvRevertMmThreadCharacteristics(IntPtr handle);

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PropVariant value);

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct WaveFormatExtensible
        {
            public ushort FormatTag;
            public ushort Channels;
            public int SamplesPerSec;
            public int AvgBytesPerSec;
            public ushort BlockAlign;
            public ushort BitsPerSample;
            public ushort Size;
            public ushort ValidBitsPerSample;
            public int ChannelMask;
            public Guid SubFormat;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PropertyKey(Guid formatId, int propertyId)
        {
            public Guid FormatId = formatId;
            public int PropertyId = propertyId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PropVariant
        {
            public ushort Vt;
            public ushort Reserved1;
            public ushort Reserved2;
            public ushort Reserved3;
            public IntPtr Pointer;
            public IntPtr Pointer2;
        }

        [ComImport]
        [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumeratorComObject
        {
        }

        [ComImport]
        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig]
            int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);

            [PreserveSig]
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);

            [PreserveSig]
            int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);

            [PreserveSig]
            int RegisterEndpointNotificationCallback(IMMNotificationClient client);

            [PreserveSig]
            int UnregisterEndpointNotificationCallback(IMMNotificationClient client);
        }

        [ComImport]
        [Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMNotificationClient
        {
            [PreserveSig]
            int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string? id, int state);

            [PreserveSig]
            int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string? id);

            [PreserveSig]
            int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string? id);

            [PreserveSig]
            int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string? id);

            [PreserveSig]
            int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string? id, PropertyKey key);
        }

        [ComImport]
        [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection
        {
            [PreserveSig]
            int GetCount(out int count);

            [PreserveSig]
            int Item(int index, out IMMDevice device);
        }

        [ComImport]
        [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig]
            int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);

            [PreserveSig]
            int OpenPropertyStore(int access, out IPropertyStore properties);

            [PreserveSig]
            int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);

            [PreserveSig]
            int GetState(out int state);
        }

        [ComImport]
        [Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig]
            int GetCount(out int count);

            [PreserveSig]
            int GetAt(int index, out PropertyKey key);

            [PreserveSig]
            int GetValue(ref PropertyKey key, out PropVariant value);

            [PreserveSig]
            int SetValue(ref PropertyKey key, ref PropVariant value);

            [PreserveSig]
            int Commit();
        }

        [ComImport]
        [Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioClient
        {
            [PreserveSig]
            int Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, ref WaveFormatExtensible format, IntPtr audioSessionGuid);

            [PreserveSig]
            int GetBufferSize(out int bufferFrames);

            [PreserveSig]
            int GetStreamLatency(out long latency);

            [PreserveSig]
            int GetCurrentPadding(out int paddingFrames);

            [PreserveSig]
            int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closestMatch);

            [PreserveSig]
            int GetMixFormat(out IntPtr format);

            [PreserveSig]
            int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);

            [PreserveSig]
            int Start();

            [PreserveSig]
            int Stop();

            [PreserveSig]
            int Reset();

            [PreserveSig]
            int SetEventHandle(IntPtr eventHandle);

            [PreserveSig]
            int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        }

        [ComImport]
        [Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioRenderClient
        {
            [PreserveSig]
            int GetBuffer(int framesRequested, out IntPtr data);

            [PreserveSig]
            int ReleaseBuffer(int framesWritten, int flags);
        }

        [ComImport]
        [Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioCaptureClient
        {
            [PreserveSig]
            int GetBuffer(out IntPtr data, out int framesToRead, out int flags, out long devicePosition, out long qpcPosition);

            [PreserveSig]
            int ReleaseBuffer(int framesRead);

            [PreserveSig]
            int GetNextPacketSize(out int framesInNextPacket);
        }
    }

    /// <summary>Creates the platform voice device: WASAPI on Windows, what the app of another system brings, or a silent pull-clock.</summary>
    public static class VoiceAudioDevices
    {
        /// <summary>The device of a system other than Windows, given by the app that runs there; the argument is whether it is for voice.</summary>
        public static Func<bool, IVoiceAudioDevice>? Factory { get; set; }

        /// <param name="isForVoice">Windows can have one default for calls and another for everything else.</param>
        public static IVoiceAudioDevice CreateDefault(bool isForVoice = true) =>
            OperatingSystem.IsWindows() ? new WasapiVoiceDevice(isForVoice) : Factory?.Invoke(isForVoice) ?? new NullVoiceAudioDevice();
    }
}
