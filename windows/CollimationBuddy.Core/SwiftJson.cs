// windows/CollimationBuddy.Core/SwiftJson.cs
// Purpose:
//   JSON options and converters that reproduce Swift's Codable encoding: raw-value enums, closed ranges, Date, UUID and flat-array dictionaries.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json;
using System.Text.Json.Serialization;

namespace CollimationBuddy.Core;

/// <summary>Writes an enum as its camelCase name, which is the Swift raw value; reads it case-insensitively.</summary>
/// <typeparam name="T">The enum type.</typeparam>
public sealed class RawValueEnumConverter<T> : JsonConverter<T> where T : struct, Enum
{
    /// <summary>Delegate to the framework converter configured with camelCase naming.</summary>
    private readonly JsonConverter<T> inner =
        (JsonConverter<T>)new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false)
            .CreateConverter(typeof(T), new JsonSerializerOptions());

    /// <summary>Reads an enum from its string raw value.</summary>
    /// <param name="reader">The reader, positioned at a string token.</param>
    /// <param name="typeToConvert">The enum type.</param>
    /// <param name="options">Serializer options.</param>
    /// <returns>The enum value.</returns>
    /// <exception cref="JsonException">When the token is not a string naming a member.</exception>
    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        inner.Read(ref reader, typeToConvert, options);

    /// <summary>Writes the enum as its camelCase name.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="value">The value.</param>
    /// <param name="options">Serializer options.</param>
    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
        inner.Write(writer, value, options);

    /// <summary>Reads a dictionary-key position the same way as a value.</summary>
    /// <param name="reader">The reader.</param>
    /// <param name="typeToConvert">The enum type.</param>
    /// <param name="options">Serializer options.</param>
    /// <returns>The enum value.</returns>
    public override T ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        inner.ReadAsPropertyName(ref reader, typeToConvert, options);

    /// <summary>Writes the enum as a property name.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="value">The value.</param>
    /// <param name="options">Serializer options.</param>
    public override void WriteAsPropertyName(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
        inner.WriteAsPropertyName(writer, value, options);
}

/// <summary>
/// Applies <see cref="RawValueEnumConverter{T}"/> to every non-flags enum that does not declare its own
/// <see cref="JsonConverterAttribute"/> (options converters outrank a type's attribute, so the factory must step aside).
/// </summary>
public sealed class RawValueEnumConverterFactory : JsonConverterFactory
{
    /// <summary>Whether the type is a non-flags enum without its own converter attribute.</summary>
    /// <param name="typeToConvert">The type.</param>
    /// <returns>True for enums without <see cref="FlagsAttribute"/> or <see cref="JsonConverterAttribute"/>.</returns>
    public override bool CanConvert(Type typeToConvert) =>
        typeToConvert.IsEnum && !typeToConvert.IsDefined(typeof(FlagsAttribute), false)
        && !typeToConvert.IsDefined(typeof(JsonConverterAttribute), false);

    /// <summary>Creates the converter for one enum type.</summary>
    /// <param name="typeToConvert">The enum type.</param>
    /// <param name="options">Serializer options.</param>
    /// <returns>The converter.</returns>
    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(typeof(RawValueEnumConverter<>).MakeGenericType(typeToConvert))!;
}

/// <summary>Closed numeric range, the C# counterpart of Swift's <c>ClosedRange&lt;Double&gt;</c>; JSON is <c>[lower, upper]</c>.</summary>
/// <param name="Lower">Lower bound.</param>
/// <param name="Upper">Upper bound; expected to be at least Lower.</param>
[JsonConverter(typeof(ClosedRangeJsonConverter))]
public readonly record struct ClosedRange(double Lower, double Upper)
{
    /// <summary>Whether a value lies in the range, bounds included.</summary>
    /// <param name="value">The value to test.</param>
    /// <returns>True when Lower &lt;= value &lt;= Upper; false for NaN.</returns>
    public bool Contains(double value) => value >= Lower && value <= Upper;

    /// <summary>Pulls a value into the range, like Swift's <c>clamped(to:)</c>.</summary>
    /// <param name="value">The value.</param>
    /// <returns><c>min(max(value, Lower), Upper)</c>; NaN stays NaN.</returns>
    public double Clamp(double value) => Math.Min(Math.Max(value, Lower), Upper);
}

/// <summary>Reads and writes <see cref="ClosedRange"/> as a two-element array.</summary>
public sealed class ClosedRangeJsonConverter : JsonConverter<ClosedRange>
{
    /// <summary>Reads <c>[lower, upper]</c>; extra elements are ignored, as Swift ignores them.</summary>
    /// <param name="reader">The reader, positioned at the array start.</param>
    /// <param name="typeToConvert">Ignored.</param>
    /// <param name="options">Ignored.</param>
    /// <returns>The range.</returns>
    /// <exception cref="JsonException">When the token is not an array, has fewer than two numbers, or lower exceeds upper.</exception>
    public override ClosedRange Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("A range must be a JSON array.");
        var vals = new List<double>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType != JsonTokenType.Number) throw new JsonException("A range holds numbers.");
            vals.Add(reader.GetDouble());
        }
        if (vals.Count < 2) throw new JsonException("A range needs a lower and an upper bound.");
        if (vals[0] > vals[1]) throw new JsonException("A range's lower bound exceeds its upper bound.");
        return new ClosedRange(vals[0], vals[1]);
    }

    /// <summary>Writes <c>[lower, upper]</c>.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="value">The range.</param>
    /// <param name="options">Ignored.</param>
    public override void Write(Utf8JsonWriter writer, ClosedRange value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        writer.WriteNumberValue(value.Lower);
        writer.WriteNumberValue(value.Upper);
        writer.WriteEndArray();
    }
}

/// <summary>Reads and writes a date as Swift's default: seconds since 2001-01-01 00:00 UTC, as a number.</summary>
public sealed class SwiftDateJsonConverter : JsonConverter<DateTimeOffset>
{
    /// <summary>The Swift reference date, 2001-01-01 00:00 UTC.</summary>
    public static readonly DateTimeOffset ReferenceDate = new(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Reads seconds since the reference date.</summary>
    /// <param name="reader">The reader, positioned at a number.</param>
    /// <param name="typeToConvert">Ignored.</param>
    /// <param name="options">Ignored.</param>
    /// <returns>The instant, in UTC.</returns>
    /// <exception cref="JsonException">When the token is not a number or the value is out of the representable range.</exception>
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.Number) throw new JsonException("A date must be a number of seconds.");
        try { return ReferenceDate.AddSeconds(reader.GetDouble()); }
        catch (ArgumentOutOfRangeException e) { throw new JsonException("Date out of range.", e); }
    }

    /// <summary>Writes seconds since the reference date.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="value">The instant.</param>
    /// <param name="options">Ignored.</param>
    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
        writer.WriteNumberValue((value - ReferenceDate).TotalSeconds);
}

/// <summary>Reads any-case UUID strings and writes them uppercase, as Swift does.</summary>
public sealed class SwiftGuidJsonConverter : JsonConverter<Guid>
{
    /// <summary>Reads a UUID string.</summary>
    /// <param name="reader">The reader, positioned at a string.</param>
    /// <param name="typeToConvert">Ignored.</param>
    /// <param name="options">Ignored.</param>
    /// <returns>The UUID.</returns>
    /// <exception cref="JsonException">When the token is not a valid UUID string.</exception>
    public override Guid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String || !Guid.TryParse(reader.GetString(), out var g))
            throw new JsonException("Invalid UUID.");
        return g;
    }

    /// <summary>Writes the UUID as an uppercase hyphenated string.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="value">The UUID.</param>
    /// <param name="options">Ignored.</param>
    public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString("D").ToUpperInvariant());
}

/// <summary>Reads and writes a dictionary as Swift does for non-String, non-Int keys: <c>[k1, v1, k2, v2]</c>.</summary>
/// <typeparam name="TKey">Key type.</typeparam>
/// <typeparam name="TValue">Value type.</typeparam>
public sealed class SwiftDictionaryConverter<TKey, TValue> : JsonConverter<Dictionary<TKey, TValue>> where TKey : notnull
{
    /// <summary>Reads the flat array; a repeated key keeps the last value, as Swift does.</summary>
    /// <param name="reader">The reader, positioned at the array start.</param>
    /// <param name="typeToConvert">Ignored.</param>
    /// <param name="options">Options used for keys and values.</param>
    /// <returns>The dictionary (empty for <c>[]</c>).</returns>
    /// <exception cref="JsonException">When the token is not an array, the array has an odd length, or an element is invalid.</exception>
    public override Dictionary<TKey, TValue> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("A dictionary must be a flat JSON array.");
        var d = new Dictionary<TKey, TValue>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            TKey key = JsonSerializer.Deserialize<TKey>(ref reader, options) ?? throw new JsonException("Null dictionary key.");
            if (!reader.Read() || reader.TokenType == JsonTokenType.EndArray)
                throw new JsonException("Dictionary array has an odd number of elements.");
            d[key] = JsonSerializer.Deserialize<TValue>(ref reader, options)!;
        }
        if (reader.TokenType != JsonTokenType.EndArray) throw new JsonException("Unterminated dictionary array.");
        return d;
    }

    /// <summary>Writes keys and values alternately.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="value">The dictionary.</param>
    /// <param name="options">Options used for keys and values.</param>
    public override void Write(Utf8JsonWriter writer, Dictionary<TKey, TValue> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var (k, v) in value)
        {
            JsonSerializer.Serialize(writer, k, options);
            JsonSerializer.Serialize(writer, v, options);
        }
        writer.WriteEndArray();
    }
}

/// <summary>Chooses <see cref="SwiftDictionaryConverter{TKey, TValue}"/> for <c>Dictionary</c> types whose key is not a string or integer.</summary>
public sealed class SwiftDictionaryConverterFactory : JsonConverterFactory
{
    /// <summary>Whether the type is a Dictionary with a key that Swift encodes as a flat array.</summary>
    /// <param name="typeToConvert">The type.</param>
    /// <returns>True for <c>Dictionary&lt;K,V&gt;</c> with K other than string, int and long.</returns>
    public override bool CanConvert(Type typeToConvert) =>
        typeToConvert.IsGenericType && typeToConvert.GetGenericTypeDefinition() == typeof(Dictionary<,>)
        && typeToConvert.GetGenericArguments()[0] is var k && k != typeof(string) && k != typeof(int) && k != typeof(long);

    /// <summary>Creates the converter for one dictionary type.</summary>
    /// <param name="typeToConvert">The dictionary type.</param>
    /// <param name="options">Serializer options.</param>
    /// <returns>The converter.</returns>
    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(typeof(SwiftDictionaryConverter<,>).MakeGenericType(typeToConvert.GetGenericArguments()))!;
}

/// <summary>Shared JSON options that read and write the same JSON as Swift's JSONEncoder/JSONDecoder defaults.</summary>
public static class SwiftJson
{
    /// <summary>
    /// camelCase names, null optionals omitted, raw-value enums, Swift dates and UUIDs, flat-array
    /// dictionaries. Shared and read-only in use; do not modify.
    /// </summary>
    public static JsonSerializerOptions Options { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters =
        {
            new Point2JsonConverter(),
            new ClosedRangeJsonConverter(),
            new SwiftDateJsonConverter(),
            new SwiftGuidJsonConverter(),
            new SwiftDictionaryConverterFactory(),
            new RawValueEnumConverterFactory(),
        },
    };
}
