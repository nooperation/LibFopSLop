using System.Collections;
using System.IO.Compression;
using System.Numerics;
using System.Reflection;
using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed class ObjectCacheFileTests
    {
        private static readonly JsonSerializerOptions s_json = new() { IncludeFields = true };

        [Fact]
        public void EveryFieldOfAnObjectSurvives()
        {
            // Filled by reflection: a field that is added later and forgotten in the file fails here
            var number = 0;
            var full = (WorldObjectSnapshot)Fill(typeof(WorldObjectSnapshot), ref number)! with { RegionHandle = 77, LocalId = 5 };
            var bare = new WorldObjectSnapshot(Guid.NewGuid(), 77, 6, uint.MaxValue, null, null, null, 0, null);
            // Fields that are there, but empty or zero
            var empty = bare with
            {
                LocalId = 7,
                Position = Vector3.Zero,
                Text = "",
                TextureEntry = [],
                TextColor = [],
                MaterialFlags = 0,
                LinksetPrimCount = -1,
                Velocity = new Vector3(float.NaN, -0f, float.PositiveInfinity),
                NameValues = new Dictionary<string, string>(),
                ReadOnlyNameValues = [],
                ExtraParams = new SimExtraParams(),
            };
            var file = new ObjectCacheFile
            {
                RegionHandle = 77,
                CacheId = Guid.NewGuid(),
                Objects = [Row(full, 1000), Row(bare, 0), Row(empty, 739_976), Row(full with { LocalId = 8 }, 1)],
                MaterialOverrides = [new() { LocalId = 5, Message = [1, 2, 3] }],
            };

            var read = ObjectCacheFile.Read(Bytes(file))!;
            Assert.Equal(file.CacheId, read.CacheId);
            Assert.Equal(4, read.Objects.Count);
            foreach (var (expected, actual) in file.Objects.Zip(read.Objects))
            {
                Assert.Equal((expected.LocalId, expected.Crc, expected.Seen), (actual.LocalId, actual.Crc, actual.Seen));
                foreach (var property in typeof(WorldObjectSnapshot).GetProperties())
                {
                    var name = property.Name;
                    Assert.True(Text(property.GetValue(expected.Snapshot)) == Text(property.GetValue(actual.Snapshot)), name);
                }
            }

            Assert.Equal(5u, read.MaterialOverrides!.Single().LocalId);
            Assert.Equal(new byte[] { 1, 2, 3 }, read.MaterialOverrides!.Single().Message);
            // Equal parts are there once, in the file and in memory
            Assert.Same(read.Objects[0].Snapshot!.TextureEntry, read.Objects[3].Snapshot!.TextureEntry);
            Assert.Same(read.Objects[0].Snapshot!.Shape, read.Objects[3].Snapshot!.Shape);
            Assert.Same(read.Objects[0].Snapshot!.ExtraParams, read.Objects[3].Snapshot!.ExtraParams);
        }

        [Fact]
        public void ADamagedFileIsNoFile()
        {
            var number = 0;
            var snapshot = (WorldObjectSnapshot)Fill(typeof(WorldObjectSnapshot), ref number)!;
            var bytes = Bytes(new ObjectCacheFile { RegionHandle = 1, Objects = [Row(snapshot, 1)] });
            Assert.NotNull(ObjectCacheFile.Read(bytes));
            for (var length = 0; length < bytes.Length; length++)
            {
                Assert.Null(ObjectCacheFile.Read(bytes.AsSpan(0, length)));
            }

            for (var index = 0; index < bytes.Length; index++)
            {
                var damaged = (byte[])bytes.Clone();
                damaged[index] ^= 0x10;
                Assert.Null(ObjectCacheFile.Read(damaged));
            }
        }

        [Fact]
        public void AJsonFileFromBeforeIsReadAndReplaced()
        {
            var root = Path.Combine(Path.GetTempPath(), "fopslop-object-file-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(root);
                const ulong Handle = 0x000003E800000140UL;
                var cacheId = Guid.NewGuid();
                var number = 0;
                var snapshot = (WorldObjectSnapshot)Fill(typeof(WorldObjectSnapshot), ref number)!
                    with { RegionHandle = Handle, LocalId = 5, ParentLocalId = 0, AttachmentItemId = Guid.Empty, Flags = 0 };
                var old = Path.Combine(root, $"{Handle:X16}.objects.gz");
                using (var gzip = new GZipStream(File.Create(old), CompressionLevel.Fastest))
                {
                    JsonSerializer.Serialize(
                        gzip,
                        new { Version = 2, RegionHandle = Handle, CacheId = cacheId, Objects = new[] { new { LocalId = 5u, Crc = 9u, Seen = 1000, Snapshot = snapshot } } },
                        s_json);
                }

                var options = new ObjectCacheOptions { Directory = root };
                using (var cache = new ObjectDiskCache(options) { Today = static () => 1001 })
                {
                    Assert.True(cache.HasEntries(Handle, cacheId));
                    Assert.True(cache.TryGet(Handle, 5, 9, out _));
                }

                Assert.False(File.Exists(old));
                using var again = new ObjectDiskCache(options) { Today = static () => 1001 };
                Assert.True(again.HasEntries(Handle, cacheId));
                Assert.True(again.TryGet(Handle, 5, 9, out var read));
                Assert.Equal(Text(snapshot), Text(read));
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        private static ObjectCacheFile.Row Row(WorldObjectSnapshot snapshot, int seen)
        {
            return new ObjectCacheFile.Row { LocalId = snapshot.LocalId, Crc = snapshot.LocalId * 3, Seen = seen, Snapshot = snapshot };
        }

        private static byte[] Bytes(ObjectCacheFile file)
        {
            using var stream = new MemoryStream();
            file.Write(stream);
            return stream.ToArray();
        }

        private static string Text(object? value)
        {
            var options = new JsonSerializerOptions(s_json) { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };
            return JsonSerializer.Serialize(value, options);
        }

        /// <summary>A value of the type with something other than its default in every field.</summary>
        private static object? Fill(Type type, ref int number)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            number++;
            if (type.IsEnum)
            {
                return Enum.ToObject(type, 1 + (number % 5));
            }

            if (type == typeof(string))
            {
                return $"tëxt {number}";
            }

            if (type == typeof(Guid))
            {
                return Guid.NewGuid();
            }

            if (type.IsPrimitive)
            {
                return type == typeof(bool) ? true : Convert.ChangeType(1 + (number % 120), type);
            }

            if (type == typeof(Vector2) || type == typeof(Vector3) || type == typeof(Vector4) || type == typeof(Quaternion))
            {
                var vector = new Vector4(number + 0.25f, -number, number / 3f, 1f / number);
                return type == typeof(Vector2) ? new Vector2(vector.X, vector.Y)
                    : type == typeof(Vector3) ? new Vector3(vector.X, vector.Y, vector.Z)
                    : type == typeof(Vector4) ? vector
                    : new Quaternion(vector.X, vector.Y, vector.Z, vector.W);
            }

            if (type == typeof(byte[]) || type == typeof(ReadOnlyMemory<byte>))
            {
                var bytes = new byte[] { (byte)number, 0, 255, 7 };
                return type == typeof(byte[]) ? (object)bytes : new ReadOnlyMemory<byte>(bytes);
            }

            if (type == typeof(IReadOnlyDictionary<string, string>))
            {
                return new Dictionary<string, string> { ["a"] = "b", ["ç"] = $"{number}" };
            }

            if (type.IsGenericType && typeof(IEnumerable).IsAssignableFrom(type))
            {
                var element = type.GetGenericArguments()[0];
                var list = Array.CreateInstance(element, 2);
                list.SetValue(Fill(element, ref number), 0);
                list.SetValue(Fill(element, ref number), 1);
                return list;
            }

            var constructor = type.GetConstructors().OrderByDescending(static candidate => candidate.GetParameters().Length).First();
            var arguments = new List<object?>();
            foreach (var parameter in constructor.GetParameters())
            {
                arguments.Add(Fill(parameter.ParameterType, ref number));
            }

            var made = constructor.Invoke([.. arguments]);
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (property.CanWrite && constructor.GetParameters().Any(parameter => parameter.Name == property.Name) == false)
                {
                    property.SetValue(made, Fill(property.PropertyType, ref number));
                }
            }

            return made;
        }
    }
}
