// A generated plant of any size, for measuring how the plugin and uaaml cope with
// large plants (industry round P3): a NodeSet with stations of numbered variables,
// all of them also in one flat folder (as a PLC's global variable list shows them),
// and a document of one's own whose elements are bound to a part of them, some
// with limits. Served like any NodeSet (uaaml serve --large).

using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;

namespace OpcUaAml.Server;

public static class LargePlant
{
    /// <summary>The namespace of the generated plant.</summary>
    public const string NamespaceUri = "urn:amlopcua:large-plant";

    /// <summary>The NodeId of a station's folder, 1-based.</summary>
    public static UaNodeAddress Station(int station) => new(NamespaceUri, UaIdType.Numeric, (1000 + station).ToString(CultureInfo.InvariantCulture));

    /// <summary>The flat folder that organizes every variable of the plant.</summary>
    public static readonly UaNodeAddress Signals = new(NamespaceUri, UaIdType.Numeric, "10");

    /// <summary>The NodeId of a variable of a station, both 1-based.</summary>
    public static UaNodeAddress Variable(int station, int variable, int perStation) =>
        new(NamespaceUri, UaIdType.Numeric, (100000 + (station - 1) * perStation + variable).ToString(CultureInfo.InvariantCulture));

    /// <summary>The browse name of a variable: Station007_Value042.</summary>
    public static string VariableName(int station, int variable) =>
        string.Create(CultureInfo.InvariantCulture, $"Station{station:000}_Value{variable:000}");

    /// <summary>
    /// A NodeSet with <paramref name="stations"/> stations of <paramref name="perStation"/> Double
    /// variables each (values 10 to 90, which a simulation swings), below Objects/LargePlant;
    /// the folder Signals beside them organizes all variables at once.
    /// </summary>
    public static string NodeSet(int stations, int perStation)
    {
        if (stations < 1 || perStation < 1) throw new ArgumentOutOfRangeException(nameof(stations), "A plant has at least one station with one variable.");
        var text = new StringBuilder();
        text.Append("""
            <?xml version="1.0" encoding="utf-8"?>
            <UANodeSet xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:uax="http://opcfoundation.org/UA/2008/02/Types.xsd" xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
              <NamespaceUris><Uri>urn:amlopcua:large-plant</Uri></NamespaceUris>
              <Models><Model ModelUri="urn:amlopcua:large-plant" Version="1.0.0" PublicationDate="2026-12-03T00:00:00Z"><RequiredModel ModelUri="http://opcfoundation.org/UA/" /></Model></Models>
              <Aliases><Alias Alias="HasComponent">i=47</Alias><Alias Alias="HasTypeDefinition">i=40</Alias><Alias Alias="Organizes">i=35</Alias></Aliases>
              <UAObject NodeId="ns=1;i=1" BrowseName="1:LargePlant">
                <DisplayName>LargePlant</DisplayName>
                <References><Reference ReferenceType="Organizes" IsForward="false">i=85</Reference><Reference ReferenceType="HasTypeDefinition">i=61</Reference></References>
              </UAObject>
              <UAObject NodeId="ns=1;i=10" BrowseName="1:Signals" ParentNodeId="ns=1;i=1">
                <DisplayName>Signals</DisplayName>
                <References><Reference ReferenceType="Organizes" IsForward="false">ns=1;i=1</Reference><Reference ReferenceType="HasTypeDefinition">i=61</Reference>
            """);
        for (var s = 1; s <= stations; s++)
            for (var v = 1; v <= perStation; v++)
                text.Append(CultureInfo.InvariantCulture, $"<Reference ReferenceType=\"Organizes\">ns=1;i={Variable(s, v, perStation).Identifier}</Reference>");
        text.Append("</References>\n  </UAObject>\n");
        for (var s = 1; s <= stations; s++)
        {
            var station = Station(s).Identifier;
            text.Append(CultureInfo.InvariantCulture, $"""
                  <UAObject NodeId="ns=1;i={station}" BrowseName="1:Station{s:000}" ParentNodeId="ns=1;i=1">
                    <DisplayName>Station{s:000}</DisplayName>
                    <References><Reference ReferenceType="Organizes" IsForward="false">ns=1;i=1</Reference><Reference ReferenceType="HasTypeDefinition">i=58</Reference></References>
                  </UAObject>

                """);
            for (var v = 1; v <= perStation; v++)
            {
                var name = VariableName(s, v);
                var value = 10 + (s * 7 + v * 13) % 81;
                text.Append(CultureInfo.InvariantCulture, $"""
                      <UAVariable NodeId="ns=1;i={Variable(s, v, perStation).Identifier}" BrowseName="1:{name}" ParentNodeId="ns=1;i={station}" DataType="i=11" AccessLevel="3" UserAccessLevel="3">
                        <DisplayName>{name}</DisplayName>
                        <References><Reference ReferenceType="HasComponent" IsForward="false">ns=1;i={station}</Reference><Reference ReferenceType="HasTypeDefinition">i=63</Reference></References>
                        <Value><Double xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd">{value}</Double></Value>
                      </UAVariable>

                    """);
            }
        }
        text.Append("</UANodeSet>\n");
        return text.ToString();
    }

    /// <summary>Writes <see cref="NodeSet"/> to a file and returns its path.</summary>
    public static string WriteNodeSet(string folder, int stations, int perStation)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, string.Create(CultureInfo.InvariantCulture, $"LargePlant-{stations}x{perStation}.NodeSet2.xml"));
        File.WriteAllText(path, NodeSet(stations, perStation), new UTF8Encoding(false));
        return path;
    }

    /// <summary>
    /// A document of one's own, Plant/Line/StationNNN/ValueNNN, whose first <paramref name="bound"/> values
    /// (station by station) are bound to the plant's variables by NodeId with a Value of type double;
    /// every <paramref name="limitEvery"/>-th bound value gets a limit of 0 to 100 (0: none).
    /// </summary>
    public static CAEXDocument Document(int stations, int perStation, int bound, int limitEvery = 10)
    {
        var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        var plant = doc.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Line");
        var n = 0;
        for (var s = 1; s <= stations && n < bound; s++)
        {
            var station = plant.InternalElement.Append(string.Create(CultureInfo.InvariantCulture, $"Station{s:000}"));
            for (var v = 1; v <= perStation && n < bound; v++)
            {
                var element = station.InternalElement.Append(string.Create(CultureInfo.InvariantCulture, $"Value{v:000}"));
                AnnexANodeId.Write(element, Variable(s, v, perStation));
                var value = element.Attribute.Append("Value");
                value.AttributeDataType = "xs:double";
                n++;
                if (limitEvery > 0 && n % limitEvery == 0)
                {
                    var constraint = value.Constraint.Append();
                    constraint.Name = "Range";
                    var range = constraint.New_OrdinalType();
                    range.RequiredMinValue = "0";
                    range.RequiredMaxValue = "100";
                }
            }
        }
        return doc;
    }
}
