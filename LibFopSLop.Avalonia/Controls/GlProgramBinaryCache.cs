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
    /// What a new version or driver no longer asks for is deleted after a while (<see cref="Trim"/>).
    /// Set <c>LIBFOPSLOP_SHADER_CACHE=0</c> to disable.
    /// </summary>
    internal static class GlProgramBinaryCache
    {
        private const uint Magic = 0x4250464C; // "LFPB"
        private const int FormatVersion = 1;
        /// <summary>Several full sets of programs; one is about 20 MB.</summary>
        internal const long MaximumBytes = 128L * 1024 * 1024;

        internal static readonly TimeSpan MaximumAge = TimeSpan.FromDays(60);

        /// <summary>The time of a file that is used is renewed when it is older than this.</summary>
        internal static readonly TimeSpan TouchInterval = TimeSpan.FromDays(1);

        /// <summary>By then a session has asked for most of its programs, which renews their files.</summary>
        private static readonly TimeSpan TrimDelay = TimeSpan.FromMinutes(3);
        private static readonly object Gate = new();
        private static int _trimPlanned;
        private static long _trimmedBytes;
        private static int _trimmedFiles;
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
            trimmedFiles = Volatile.Read(ref _trimmedFiles),
            trimmedBytes = Volatile.Read(ref _trimmedBytes),
        };

        /// <summary>
        /// Deletes the files nobody has used for <see cref="MaximumAge"/>, and the oldest beyond the size limit. Every new
        /// version of a shader and every driver update leaves a set behind that is never read again.
        /// </summary>
        internal static (int Files, long Bytes) Trim(string directory, DateTime utcNow, long maximumBytes)
        {
            var deleted = 0;
            long freed = 0;
            try
            {
                if (System.IO.Directory.Exists(directory) == false)
                {
                    return default;
                }

                DiskCacheTrimSchedule.DeleteAbandonedTemporaryFiles(directory, utcNow);
                long kept = 0;
                foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*.bin").OrderByDescending(static file => file.LastWriteTimeUtc).ToArray())
                {
                    var length = file.Length;
                    if (kept + length <= maximumBytes && utcNow - file.LastWriteTimeUtc <= MaximumAge)
                    {
                        kept += length;
                        continue;
                    }

                    // Whatever is older than one that did not fit goes too
                    maximumBytes = Math.Min(maximumBytes, kept);
                    TryDelete(file.FullName);
                    if (File.Exists(file.FullName) == false)
                    {
                        deleted++;
                        freed += length;
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Another viewer may be trimming the same folder
            }

            return (deleted, freed);
        }

        private static void PlanTrim()
        {
            if (Interlocked.Exchange(ref _trimPlanned, 1) != 0)
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                await Task.Delay(TrimDelay).ConfigureAwait(false);
                var (files, bytes) = Trim(Directory, DateTime.UtcNow, MaximumBytes);
                Volatile.Write(ref _trimmedFiles, files);
                Volatile.Write(ref _trimmedBytes, bytes);
                if (files > 0)
                {
                    DiagnosticsHub.Record("shader-cache", "Old programs deleted.", new { files, bytes });
                }
            });
        }

        /// <summary>Marks a file as used, off the render thread.</summary>
        private static void Touch(string path)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    var now = DateTime.UtcNow;
                    if (now - File.GetLastWriteTimeUtc(path) > TouchInterval)
                    {
                        File.SetLastWriteTimeUtc(path, now);
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                }
            });
        }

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

            PlanTrim();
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
            Touch(path);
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
