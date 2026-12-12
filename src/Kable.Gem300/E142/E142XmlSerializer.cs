namespace Kable.Gem300.E142;

using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Linq;

/// <summary>
/// Secure XML serializer/deserializer for SEMI E142 (<c>urn:semi-org:xsd.E142-1.V0805.SubstrateMap</c>).
/// Prohibits DTD/XXE processing via <see cref="DtdProcessing.Prohibit"/>.
/// </summary>
public static class E142XmlSerializer
{
    public const string NamespaceUri = "urn:semi-org:xsd.E142-1.V0805.SubstrateMap";

    public static E142MapData Deserialize(string xml)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(xml);
        using var stringReader = new StringReader(xml);
        return Deserialize(stringReader);
    }

    public static E142MapData Deserialize(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var reader = XmlReader.Create(stream, CreateSafeReaderSettings());
        return E142XmlDocumentReader.Read(XDocument.Load(reader, LoadOptions.None));
    }

    public static E142MapData Deserialize(TextReader textReader)
    {
        ArgumentNullException.ThrowIfNull(textReader);
        using var reader = XmlReader.Create(textReader, CreateSafeReaderSettings());
        return E142XmlDocumentReader.Read(XDocument.Load(reader, LoadOptions.None));
    }

    public static string Serialize(E142MapData mapData)
    {
        ArgumentNullException.ThrowIfNull(mapData);
        XDocument doc = E142XmlDocumentBuilder.Build(mapData);
        var sb = new StringBuilder();
        var settings = new XmlWriterSettings
        {
            OmitXmlDeclaration = false,
            Indent = true,
            Encoding = Encoding.UTF8
        };

        using (var stringWriter = new StringWriter(sb, CultureInfo.InvariantCulture))
        using (var xmlWriter = XmlWriter.Create(stringWriter, settings))
        {
            doc.Save(xmlWriter);
        }

        return sb.ToString();
    }

    public static void Serialize(E142MapData mapData, Stream stream)
    {
        ArgumentNullException.ThrowIfNull(mapData);
        ArgumentNullException.ThrowIfNull(stream);
        XDocument doc = E142XmlDocumentBuilder.Build(mapData);
        var settings = new XmlWriterSettings
        {
            OmitXmlDeclaration = false,
            Indent = true,
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
        };

        using var xmlWriter = XmlWriter.Create(stream, settings);
        doc.Save(xmlWriter);
    }

    private static XmlReaderSettings CreateSafeReaderSettings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        IgnoreWhitespace = true
    };
}
