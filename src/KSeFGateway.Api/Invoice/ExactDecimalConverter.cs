using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KSeFGateway.Api.Invoice;

/// <summary>Rejects digits that <see cref="decimal"/> would drop before the validator can see them.</summary>
public sealed class ExactDecimalConverter : JsonConverter<decimal>
{
    public const string ValidationMessage = "Too many decimal places: quantity takes up to 6, unitPrice up to 8, amounts up to 2";

    public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.Number || !reader.TryGetDecimal(out var value)) throw new JsonException();
        var parts = Encoding.ASCII.GetString(reader.HasValueSequence ? System.Buffers.BuffersExtensions.ToArray(reader.ValueSequence) : reader.ValueSpan).Split('e', 'E');
        var digits = parts[0].Replace(".", "");
        var point = parts[0].IndexOf('.');
        // A nonzero value that decimal accepted can only leave the long range downwards; the bound keeps the subtraction below from overflowing.
        const long lowest = long.MinValue / 2;
        var exponent = parts.Length == 1 ? 0 : long.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed) ? Math.Max(parsed, lowest) : lowest;
        var decimals = (point < 0 ? 0 : parts[0].Length - point - 1) - (digits.Length - digits.TrimEnd('0').Length) - exponent;
        // No FA(3) number in the friendly format has more than 8 decimal places.
        if (decimals > 8 && digits.Trim('-', '0') != "") throw new JsonException(ValidationMessage);
        return value;
    }

    public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
}
