using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;

namespace KSeFGateway.Api.Invoice;

/// <summary>Rejects characters that XML cannot carry, in every text field of the friendly format.</summary>
public sealed class XmlTextConverter : JsonConverter<string>
{
    public const string ValidationMessage = "Text contains a control character that an XML invoice cannot hold";

    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String) throw new JsonException();
        var text = reader.GetString()!;
        try { return XmlConvert.VerifyXmlChars(text); }
        catch (XmlException) { throw new JsonException(ValidationMessage); }
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}
