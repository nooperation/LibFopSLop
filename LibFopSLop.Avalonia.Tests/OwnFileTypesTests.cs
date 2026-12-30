using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

/// <summary>What the compiler works out has to read and write the files exactly as the usual way does.</summary>
public sealed class OwnFileTypesTests
{
    private static readonly JsonSerializerOptions s_usual = new(ViewerSettings.SerializerOptions) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };

    [Fact]
    public void TheCompilersWayIsUsed()
    {
        Assert.Same(OwnFileTypes.Default, ((IJsonTypeInfoResolver)OwnFileTypes.Default).GetTypeInfo(typeof(ViewerSettings), OwnFileTypes.Default.Options)!.OriginatingResolver);
        Assert.IsType<OwnFileTypes>(ViewerSettings.SerializerOptions.GetTypeInfo(typeof(ViewerSettings)).OriginatingResolver);
    }

    [Fact]
    public void SettingsAreWrittenAsBefore()
    {
        var settings = new ViewerSettings();
        Assert.Equal(JsonSerializer.Serialize(settings, s_usual), JsonSerializer.Serialize(settings, ViewerSettings.SerializerOptions));
    }

    /// <summary>It has two constructors, and one view that could not be read made the whole file unreadable.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASavedCameraViewIsReadAgain(bool isUsual)
    {
        var settings = new ViewerSettings { CameraViews = [new SavedCameraView("Front", 1, 2, 3, 4, 5, 6)] };
        var options = isUsual ? s_usual : ViewerSettings.SerializerOptions;
        var read = JsonSerializer.Deserialize<ViewerSettings>(JsonSerializer.Serialize(settings, options), options)!;
        Assert.Equal(settings.CameraViews, read.CameraViews);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void EverySettingSurvivesBothWays(int seed)
    {
        var settings = (ViewerSettings)Fill(typeof(ViewerSettings), new Random(seed), depth: 0)!;
        var usual = JsonSerializer.Serialize(settings, s_usual);
        Assert.NotEqual(JsonSerializer.Serialize(new ViewerSettings(), s_usual), usual);
        Assert.Equal(usual, JsonSerializer.Serialize(settings, ViewerSettings.SerializerOptions));
        var read = JsonSerializer.Deserialize<ViewerSettings>(usual, ViewerSettings.SerializerOptions);
        Assert.Equal(JsonSerializer.Serialize(JsonSerializer.Deserialize<ViewerSettings>(usual, s_usual), s_usual), JsonSerializer.Serialize(read, s_usual));
    }

    [Theory]
    [InlineData(typeof(InventoryCacheService.InventoryCacheDocument))]
    [InlineData(typeof(NotificationHistoryStore.StoredFile))]
    public void OtherFilesSurviveBothWays(Type type)
    {
        var compiled = new JsonSerializerOptions { TypeInfoResolver = OwnFileTypes.Resolver };
        var usual = new JsonSerializerOptions { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
        var value = Fill(type, new Random(4), depth: 0);
        var text = JsonSerializer.Serialize(value, type, usual);
        Assert.Equal(text, JsonSerializer.Serialize(value, type, compiled));
        Assert.Equal(text, JsonSerializer.Serialize(JsonSerializer.Deserialize(text, type, compiled), type, usual));
    }

    /// <summary>An object with something in every property that can be written.</summary>
    private static object? Fill(Type type, Random random, int depth)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string))
        {
            return $"text {random.Next(1000)}";
        }

        if (type == typeof(bool))
        {
            return random.Next(2) == 1;
        }

        if (type == typeof(Guid))
        {
            var bytes = new byte[16];
            random.NextBytes(bytes);
            return new Guid(bytes);
        }

        if (type == typeof(JsonElement))
        {
            return JsonSerializer.SerializeToElement(random.Next(1000));
        }

        if (type == typeof(DateTimeOffset))
        {
            return DateTimeOffset.UnixEpoch.AddSeconds(random.Next());
        }

        if (type == typeof(DateTime))
        {
            return DateTime.UnixEpoch.AddSeconds(random.Next());
        }

        if (type.IsEnum)
        {
            var values = Enum.GetValues(type);
            return values.GetValue(random.Next(values.Length));
        }

        if (type.IsPrimitive)
        {
            return Convert.ChangeType(random.Next(1, 100), type, System.Globalization.CultureInfo.InvariantCulture);
        }

        if (depth > 5)
        {
            return null;
        }

        if (type.IsArray)
        {
            var array = Array.CreateInstance(type.GetElementType()!, 2);
            for (var index = 0; index < array.Length; index++)
            {
                array.SetValue(Fill(type.GetElementType()!, random, depth + 1), index);
            }

            return array;
        }

        if (type.IsInterface || type.IsAbstract)
        {
            return null;
        }

        if (type.GetConstructor(Type.EmptyTypes) is null && type.IsValueType == false)
        {
            var constructor = type.GetConstructors().OrderByDescending(static constructor => constructor.GetParameters().Length).First();
            return constructor.Invoke([.. constructor.GetParameters().Select(parameter => Fill(parameter.ParameterType, random, depth + 1))]);
        }

        var made = Activator.CreateInstance(type)!;
        if (made is IDictionary dictionary && type.IsGenericType)
        {
            var arguments = type.GetGenericArguments();
            dictionary[Fill(arguments[0], random, depth + 1)!] = Fill(arguments[1], random, depth + 1);
            return made;
        }

        if (made is IList list && type.IsGenericType)
        {
            list.Add(Fill(type.GetGenericArguments()[0], random, depth + 1));
            return made;
        }

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.SetMethod is { IsPublic: true } && property.GetIndexParameters().Length == 0 && Fill(property.PropertyType, random, depth + 1) is { } value)
            {
                property.SetValue(made, value);
            }
        }

        return made;
    }
}
