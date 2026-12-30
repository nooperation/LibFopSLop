using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// How the files read at every start are read and written, worked out by the compiler. Otherwise two methods for each property
    /// are made and compiled while the program starts: 1,200 of them, for the settings above all.
    /// The options that use this still name the properties and convert the values.
    /// </summary>
    [JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
    [JsonSerializable(typeof(ViewerSettings))]
    [JsonSerializable(typeof(InventoryCacheService.InventoryCacheDocument))]
    [JsonSerializable(typeof(NotificationHistoryStore.StoredFile))]
    internal sealed partial class OwnFileTypes : JsonSerializerContext
    {
        /// <summary>
        /// With the usual way behind it, for whatever else is written with the same options. Not kept in a field: that would be
        /// filled before Default is, and without a word everything would go the usual way.
        /// </summary>
        internal static IJsonTypeInfoResolver Resolver => JsonTypeInfoResolver.Combine(Default, new DefaultJsonTypeInfoResolver());
    }
}
