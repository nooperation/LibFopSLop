using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Disk cache of linked GL program binaries. ANGLE translates GLSL ES to HLSL and compiles it with
    /// the D3D compiler at link time, which takes 10-40 s for the world shader on integrated GPUs; a
    /// program binary from a previous run links in milliseconds. Entries are keyed by the driver
    /// (GL_RENDERER + GL_VERSION) and the exact shader sources, so any shader edit or driver update
    /// simply misses. A binary the driver rejects is deleted and the program is rebuilt from source.
    /// Set <c>LIBFOPSLOP_SHADER_CACHE=0</c> to disable.
    /// </summary>
    internal static class GlProgramBinaryCache
    {
        private const uint Magic = 0x4250464C; // "LFPB"
        private const int FormatVersion = 1;
        private static readonly object Gate = new();
        private static string? _driverKey;
        private static bool? _supported;

        public static bool Enabled { get; set; } =
            Environment.GetEnvironmentVariable("LIBFOPSLOP_SHADER_CACHE") != "0";

        public static string Directory { get; set; } =
            Path.Combine(ViewerPaths.RootDirectory, "shader-cache");

        public static int Hits;
        public static int Misses;
        public static int Stores;
        public static int Rejected;
        public static double LoadMilliseconds;

        public static object Snapshot() => new
        {
            enabled = Enabled,
            supported = _supported,
            hits = Volatile.Read(ref Hits),
            misses = Volatile.Read(ref Misses),
            stores = Volatile.Read(ref Stores),
            rejected = Volatile.Read(ref Rejected),
            loadMilliseconds = Math.Round(LoadMilliseconds, 2),
        };

        /// <summary>Cache key for a program, or null when program binaries are unavailable.</summary>
        public static string? ComputeKey(OpenGlApi api, string vertexSource, string fragmentSource)
        {
            if (Enabled == false || IsSupported(api) == false)
            {
                return null;
            }

            var driver = DriverKey(api);
            var text = $"{FormatVersion}\n{driver}\n{vertexSource.Length}\n{vertexSource}\n{fragmentSource}";
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
            return Convert.ToHexString(hash, 0, 20);
        }

        /// <summary>Requests a retrievable binary before linking a program that will be stored.</summary>
        public static void PrepareForLink(OpenGlApi api, uint program, string? key)
        {
            if (key is not null)
            {
                api.ProgramParameteri?.Invoke(program, OpenGlApi.ProgramBinaryRetrievableHint, 1);
            }
        }

        /// <summary>A linked program from the cache, or 0 on a miss or a rejected binary.</summary>
        public static uint TryLoad(OpenGlApi api, string? key)
        {
            if (key is null || api.ProgramBinary is null)
            {
                return 0;
            }

            var path = PathFor(key);
            byte[] bytes;
            try
            {
                if (File.Exists(path) == false)
                {
                    Interlocked.Increment(ref Misses);
                    return 0;
                }

                bytes = File.ReadAllBytes(path);
            }
            catch (IOException)
            {
                Interlocked.Increment(ref Misses);
                return 0;
            }
            catch (UnauthorizedAccessException)
            {
                Interlocked.Increment(ref Misses);
                return 0;
            }

            if (bytes.Length <= 8 || BinaryPrimitives.ReadUInt32LittleEndian(bytes) != Magic)
            {
                TryDelete(path);
                Interlocked.Increment(ref Rejected);
                return 0;
            }

            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var format = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4));
            var program = api.CreateProgram();
            var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                api.ProgramBinary(program, format, handle.AddrOfPinnedObject() + 8, bytes.Length - 8);
            }
            finally
            {
                handle.Free();
            }

            api.GetProgramiv(program, OpenGlApi.LinkStatus, out var linked);
            if (linked == 0)
            {
                // Driver changed underneath the same strings, or a corrupt file: rebuild from source.
                api.GetError?.Invoke();
                api.DeleteProgram(program);
                TryDelete(path);
                Interlocked.Increment(ref Rejected);
                return 0;
            }

            LoadMilliseconds += System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            Interlocked.Increment(ref Hits);
            return program;
        }

        /// <summary>Saves a freshly linked program's binary; the file write runs off the render thread.</summary>
        public static void Store(OpenGlApi api, uint program, string? key)
        {
            if (key is null || api.GetProgramBinary is null)
            {
                return;
            }

            api.GetProgramiv(program, OpenGlApi.ProgramBinaryLength, out var length);
            if (length <= 0)
            {
                return;
            }

            var bytes = new byte[length + 8];
            int written;
            uint format;
            var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                api.GetProgramBinary(program, length, out written, out format, handle.AddrOfPinnedObject() + 8);
            }
            finally
            {
                handle.Free();
            }

            if (written <= 0)
            {
                api.GetError?.Invoke();
                return;
            }

            BinaryPrimitives.WriteUInt32LittleEndian(bytes, Magic);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), format);
            var path = PathFor(key);
            var total = written + 8;
            _ = Task.Run(() =>
            {
                try
                {
                    System.IO.Directory.CreateDirectory(Directory);
                    var temporary = path + "." + Environment.ProcessId + ".tmp";
                    using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        stream.Write(bytes, 0, total);
                    }

                    File.Move(temporary, path, overwrite: true);
                    Interlocked.Increment(ref Stores);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            });
        }

        private static bool IsSupported(OpenGlApi api)
        {
            if (_supported is { } known)
            {
                return known;
            }

            lock (Gate)
            {
                var formats = 0;
                if (api.GetProgramBinary is not null && api.ProgramBinary is not null && api.GetIntegerv is not null)
                {
                    api.GetIntegerv(OpenGlApi.NumProgramBinaryFormats, out formats);
                }

                _supported = formats > 0;
                return formats > 0;
            }
        }

        private static string DriverKey(OpenGlApi api)
        {
            if (_driverKey is not null)
            {
                return _driverKey;
            }

            static string Read(OpenGlApi api, uint name)
            {
                var pointer = api.GetString?.Invoke(name) ?? IntPtr.Zero;
                return pointer == IntPtr.Zero ? string.Empty : Marshal.PtrToStringAnsi(pointer) ?? string.Empty;
            }

            _driverKey = Read(api, OpenGlApi.Renderer) + "|" + Read(api, OpenGlApi.Version);
            return _driverKey;
        }

        private static string PathFor(string key) => Path.Combine(Directory, key + ".bin");

        private static void TryDelete(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
