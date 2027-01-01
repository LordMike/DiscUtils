using System;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace CorpusTests;

/// <summary>
/// Names on a disk can hold half of a surrogate pair, which has no form in UTF-8. Here it stays the <c>\udc00</c> that the listings have.
/// </summary>
internal static class HalfSurrogates
{
    private static readonly JsonSerializerOptions Options = new() { Converters = { new Converter() } };

    public static string ToJson<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T FromJson<T>(ReadOnlySpan<char> json) => JsonSerializer.Deserialize<T>(json, Options)!;

    /// <summary>The text with half pairs written out, for a file or a message.</summary>
    public static string Escape(string text)
    {
        var escaped = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (i + 1 < text.Length && char.IsSurrogatePair(text[i], text[i + 1]))
            {
                escaped.Append(text[i]).Append(text[++i]);
            }
            else if (char.IsSurrogate(text[i]))
            {
                escaped.Append($"\\u{(int)text[i]:x4}");
            }
            else
            {
                escaped.Append(text[i]);
            }
        }

        return escaped.ToString();
    }

    private sealed class Converter : JsonConverter<string>
    {
        public override string Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            Guide.Str(JsonValue.Create(JsonElement.ParseValue(ref reader)));

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
            writer.WriteRawValue(Escape(value) == value ? JsonSerializer.Serialize(value) : Quoted(value), skipInputValidation: true);

        private static string Quoted(string value)
        {
            var text = new StringBuilder("\"");
            foreach (var c in value)
            {
                text.Append(char.IsAsciiLetterOrDigit(c) ? c.ToString() : $"\\u{(int)c:x4}");
            }

            return text.Append('"').ToString();
        }
    }
}
