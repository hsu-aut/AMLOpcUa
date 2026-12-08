// Who wrote a converted document: the CAEX SourceDocumentInformation.
//
// CAEX 3.0 names there the origin of a document, "e.g. the source engineering
// tool or an exporter software" (OriginName, OriginID, OriginVersion,
// OriginVendor, OriginVendorURL), and the AutomationML library guideline
// (V1.4.6, A_NM_01) asks a published library file to fill these fields. Opc2Aml
// patch 0021 names Opc2Aml there and the converted model as OriginProjectTitle;
// a document AMLOpcUa converts names AMLOpcUa, the program the user ran, the way
// LibraryNotices replaces Opc2Aml's Copyright. Applied to every copy read, also
// from the conversion cache, so a cached conversion names the version that
// reads it. LastWritingDateTime stays as Opc2Aml wrote it.

using System.Xml.Linq;
using Aml.Engine.CAEX;

namespace OpcUaAml.Import;

public static class SourceDocument
{
    public const string Name = "AMLOpcUa";

    /// <summary>Stays when the program is renamed, as CAEX asks of OriginID.</summary>
    public const string Id = "https://github.com/hsu-aut/AMLOpcUa";

    /// <summary>The version of the package; a test holds it equal to the plugin's.</summary>
    public const string Version = "0.6.0";

    public const string Vendor = "Hamied Nabizada and contributors";
    public const string VendorUrl = "https://github.com/hsu-aut/AMLOpcUa";

    /// <summary>Names AMLOpcUa in the first SourceDocumentInformation of <paramref name="document"/>.</summary>
    internal static void Stamp(CAEXDocument document)
    {
        var root = document.CAEXFile.Node;
        var sdi = root.Element(root.Name.Namespace + "SourceDocumentInformation");
        if (sdi == null) return;
        sdi.SetAttributeValue("OriginName", Name);
        sdi.SetAttributeValue("OriginID", Id);
        sdi.SetAttributeValue("OriginVersion", Version);
        sdi.SetAttributeValue("OriginVendor", Vendor);
        sdi.SetAttributeValue("OriginVendorURL", VendorUrl);
    }
}
