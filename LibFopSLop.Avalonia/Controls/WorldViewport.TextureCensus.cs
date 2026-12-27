using System.Reflection;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>Diagnostics: the memory of textures and render targets, by what they are for.</summary>
    public sealed partial class WorldViewport
    {
        /// <summary>The field that holds a buffer, or null.</summary>
        private string? NameBuffer(uint buffer)
        {
            return typeof(WorldViewport).GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
                .FirstOrDefault(field => field.FieldType == typeof(uint) && field.Name.Contains("Buffer", StringComparison.Ordinal)
                    && field.Name.Contains("Framebuffer", StringComparison.Ordinal) == false && (uint)field.GetValue(this)! == buffer)?.Name;
        }

        private object DescribeTextureCensus(OpenGlApi api)
        {
            var names = new Dictionary<uint, string>();
            foreach (var field in typeof(WorldViewport).GetFields(BindingFlags.Instance | BindingFlags.NonPublic))
            {
                if (field.Name.Contains("Texture", StringComparison.Ordinal) == false && field.Name.Contains("Cube", StringComparison.Ordinal) == false)
                {
                    continue;
                }

                if (field.FieldType == typeof(uint) && field.GetValue(this) is uint handle && handle != 0)
                {
                    names.TryAdd(handle, field.Name);
                }
                else if (field.FieldType == typeof(uint[]) && field.GetValue(this) is uint[] handles)
                {
                    foreach (var one in handles)
                    {
                        names.TryAdd(one, field.Name);
                    }
                }
            }

            foreach (var texture in _gpuTextures.Values)
            {
                if (texture.ArrayPage is null)
                {
                    names.TryAdd(texture.Handle, "scene texture");
                }
            }

            var rows = api.TextureStorages
                .Select(pair => (Name: names.GetValueOrDefault(pair.Key) ?? (pair.Value.Layers > 1 ? "scene array page" : "other"), pair.Value))
                .GroupBy(static row => row.Name)
                .Select(static group => new
                {
                    name = group.Key,
                    count = group.Count(),
                    bytes = group.Sum(static row => row.Value.Bytes),
                    largest = group.MaxBy(static row => row.Value.Bytes).Value is { } most ? $"{most.Width}x{most.Height}x{most.Layers} 0x{most.Format:x}" : null,
                })
                .OrderByDescending(static row => row.bytes)
                .ToArray();
            return new { textures = api.TextureStorages.Count, totalBytes = rows.Sum(static row => row.bytes), rows };
        }
    }
}
