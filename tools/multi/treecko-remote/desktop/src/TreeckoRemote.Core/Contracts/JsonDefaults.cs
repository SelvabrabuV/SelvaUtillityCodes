using System.Text.Json;
using System.Text.Json.Serialization;

namespace TreeckoRemote.Core.Contracts;

/// <summary>Shared JSON settings. Wire format is camelCase; enums are strings.</summary>
public static class JsonDefaults
{
    public static readonly JsonSerializerOptions Options = Create();

    private static JsonSerializerOptions Create()
    {
        var o = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false,
            MaxDepth = 32,
        };
        o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return o;
    }
}

/// <summary>Serializes an enum as UPPER_SNAKE_CASE (used for execution states).</summary>
public sealed class UpperSnakeEnumConverter<T> : JsonStringEnumConverter<T> where T : struct, Enum
{
    public UpperSnakeEnumConverter() : base(JsonNamingPolicy.SnakeCaseUpper, allowIntegerValues: false) { }
}
