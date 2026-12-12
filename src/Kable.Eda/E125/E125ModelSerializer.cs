namespace Kable.Eda.E125;

using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;

/// <summary>
/// Serializes and deserializes <see cref="E125EquipmentModel"/> instances to and from XML and JSON.
/// </summary>
public static class E125ModelSerializer
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string ToXml(E125EquipmentModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        XDocument doc = E125XmlWriter.Serialize(model);
        using var writer = new Utf8StringWriter();
        doc.Save(writer, SaveOptions.None);
        return writer.ToString();
    }

    public static E125EquipmentModel FromXml(string xml) => E125XmlReader.Deserialize(xml);

    public static string ToJson(E125EquipmentModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return JsonSerializer.Serialize(model, JsonOptions);
    }

    public static E125EquipmentModel FromJson(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        try
        {
            return JsonSerializer.Deserialize<E125EquipmentModel>(json, JsonOptions)
                ?? throw new FormatException("Deserialized E125 JSON model was null.");
        }
        catch (JsonException ex)
        {
            throw new FormatException($"Invalid E125 JSON document: {ex.Message}", ex);
        }
    }

    private sealed class Utf8StringWriter : StringWriter
    {
        public override Encoding Encoding => Encoding.UTF8;
    }
}
