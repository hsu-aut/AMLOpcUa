# Export: AML documents to OPC UA NodeSets

## Rules

The export follows the current rules of the joint working group of
AutomationML e.V. and the OPC Foundation. The working group publishes them as
XSLT 2.0 stylesheets in [AutomationML/AML-UA-XSLT](https://github.com/AutomationML/AML-UA-XSLT)
(MIT); this project ports commit `a144dcc` (2026-09-17) to C#, because .NET
has no XSLT 2.0 processor. The rules revise OPC 30040 "OPC UA for
AutomationML" v1.00 (2016); the differences are listed below.

`NodeSetExporter` (`dotnet/OpcUaAml.Core/Export/`) reads CAEX 2.15 and CAEX 3.0
documents, as a file, an `XDocument` or an Aml.Engine `CAEXDocument`, and
returns the NodeSet as an `XDocument`. `AmlUaXsltTranslator` holds the port:
one method per XSLT template, named after it.

```bash
uaaml export plant.aml -o plant.NodeSet2.xml
uaaml export plant.aml -o plant.NodeSet2.xml --date 2026-09-18 --xslt-compatible
```

```csharp
var nodeSet = NodeSetExporter.ExportFile("plant.aml", new NodeSetExportOptions
{
    PublicationDate = new DateTime(2026, 9, 18, 0, 0, 0, DateTimeKind.Utc),
});
```

Options:

- `PublicationDate`: written to the models of the file and its libraries.
  The XSLT uses the current time; set it for reproducible output.
- `XsltCompatibility`: reproduce the XSLT output exactly, including the bugs
  that the default fixes (see "Deviations").
- `Comments`: section comments in the output (on by default, not part of the graph).
- `Mode`: `AmlUaXslt` (the default, everything on this page) or
  `AnnexAInverse`, a second mode that is not a standard (see "Second mode").
- `NamespaceUri`: for `AnnexAInverse`, the model to write back.
- `AnnexAExtensions`: for `AnnexAInverse`, the additions to Annex A to read
  back ([round trip](roundtrip.md), "Additions to Annex A"). Only those the
  document records as written are read; one it does not record is read as
  switched off, and a note says so (`NodeSetExporter.NotesOf`).

## Namespaces and NodeIds

The namespace table is built as the XSLT builds it:

| Index | URI | Content |
|---|---|---|
| 1 | `http://opcfoundation.org/UA/AML/<FileName>` (without FileName: `<first library or hierarchy>.aml`, D23) | the CAEXFile node, its properties and the collection folders |
| 2 | `http://opcfoundation.org/UA/AML/` | AML base types (`Opc.Ua.AMLBaseTypes.NodeSet2.xml`, draft of the working group) |
| 3... | one per library named in an `ExternalReference` alias, e.g. `.../AML/AutomationMLBaseRoleClassLib` | classes used through the alias |
| | `.../AML/AutomationMLBaseRoleClassLib`, `.../AML/AutomationMLInterfaceClassLib` | fallbacks, when the document never mentions AutomationMLBaseRole or AutomationMLBaseInterface; by default also when it names classes of them without holding them (D28) |
| then | `http://opcfoundation.org/UA/AML/<Name>` | one per InstanceHierarchy and library of the document, in document order |

Aliases name the UA base types and reference types, the AML base types
(`CAEXObjectType` = `ns=2;i=1001`, `HasAMLRoleReference` = `ns=2;i=4001` and so
on) and every class used through an `ExternalReference` alias, e.g.
`AutomationMLBaseRoleClassLib/AutomationMLBaseRole/Resource` = `ns=3;s=Resource`.

`Models` holds one model per library and InstanceHierarchy (version from its
`Version` element) and one for the file (version 0.0.0) that requires them,
the UA base model 1.04.3 and the AML base types 1.0.1.

All NodeIds are strings, spaces removed:

| Node | NodeId |
|---|---|
| CAEXFile | `ns=1;s=CAEXFile` |
| its properties | `ns=1;s=CAEXFile_FileName`, `_SchemaVersion`, `_SuperiorStandardVersion`, `_AdditionalInformation`, `_SourceDocumentInformation` |
| collection folders | `ns=1;s=InstanceHierarchies`, `InterfaceClassLibs`, `RoleClassLibs`, `SystemUnitClassLibs`, `AttributeTypeLibs` |
| InstanceHierarchy | `ns=n;s=InstanceHierarchy_<Name>` |
| library | `ns=n;s=<kind>`, e.g. `ns=5;s=RoleClassLib` (one library per namespace) |
| class | `ns=n;s=<Name>` |
| InternalElement, ExternalInterface | `ns=n;s={<ID>}` (braces added to a bare GUID) |
| attribute | `ns=n;s=<owner>_<Name>`, owner being the class name, the element ID or the owning attribute's NodeId part |
| AML_ID, Version, AdditionalInformation, Copyright | `ns=n;s=<owner>_AML_ID`, `_Version`, `_AdditionalInformation_1`, `_Copyright` |
| constraint, required value | `ns=n;s=<attribute>_Constraint_1`, `..._Constraint_RequiredValue_2` |
| RefSemantic | `ns=n;s=<attribute>_RefSemantic` |

Class NodeIds consist of the name. Two classes of one name in a library
(nested below different parents, which CAEX allows) would share a NodeId, and
so would their attributes; such names get the path of their parent classes
instead (`A/X`, `B/X`, D17).

## Mapping

| AML | UA |
|---|---|
| CAEXFile | Object `CAEXFile` of `CAEXFileType`, Organizes inverse from `AutomationMLFiles` |
| FileName, SchemaVersion, SuperiorStandardVersion | String properties of CAEXFile |
| AdditionalInformation, SourceDocumentInformation (file level) | String properties holding the element as XML text |
| InstanceHierarchy | Object of FolderType; Organizes from `InstanceHierarchies` and inverse from `AutomationMLInstanceHierarchies` |
| InterfaceClassLib, RoleClassLib, SystemUnitClassLib, AttributeTypeLib | Object of FolderType in its own namespace; Organizes from the collection folder and inverse from the base types' `*Libs` folder; Organizes to its top classes |
| InterfaceClass, RoleClass, SystemUnitClass | ObjectType; HasSubtype inverse from the base class (RefBaseClassPath), otherwise from `AutomationMLBaseInterface`, `AutomationMLBaseRole` or `CAEXObjectType`; Organizes inverse from the parent class or library |
| AttributeType | VariableType; HasSubtype inverse from its RefAttributeType or `AMLBaseVariableType` |
| InternalElement | Object; HasComponent from its parent; HasTypeDefinition to the SystemUnitClass (RefBaseSystemUnitPath), `CAEXObjectType` without one |
| mirror object (RefBaseSystemUnitPath = ID of the master) | IsAMLMirroredAs to the master, no HasTypeDefinition |
| ExternalInterface | Object; HasComponent from its parent; HasTypeDefinition to the InterfaceClass |
| InternalLink | HasAMLInternalLink between the two interfaces, forward from side A, inverse from side B |
| SupportedRoleClass, RoleRequirements | HasAMLRoleReference to the RoleClass |
| Attribute | Variable; HasComponent from its owner; HasTypeDefinition to its AttributeType or `AMLBaseVariableType`; DataType from the table below; Value from Value, else DefaultValue |
| Attributes and ExternalInterfaces of RoleRequirements | not exported (the interfaces as broken Objects by the XSLT, D24); a note names them |
| Constraint | Variable of `CAEXNominalScaledConstraintType`, `CAEXOrdinalScaledConstraintType` or `CAEXUnknownConstraintType`; HasAMLConstraint from the attribute |
| RequiredValue, RequiredMinValue, RequiredMaxValue, Requirements | Variables of `CAEXRequiredValue` and so on; HasAMLRequirement from the constraint |
| RefSemantic | Variable with CorrespondingAttributePath as value; HasAMLReferenceType from the attribute |
| ID | String property `AML_ID` (value in braces) of classes, InternalElements and ExternalInterfaces |
| Version, Copyright, AdditionalInformation | String properties of their owner |
| Description | Description; Documentation for libraries and classes (classes only in CAEX 2.15 documents with the XSLT, D2) |
| ExternalReference | namespace and aliases for the classes used through its alias |

Data types (DatatypeTranslation.xslt, first match wins):

| AML | UA | AML | UA |
|---|---|---|---|
| xs:string | String | xs:long | Int64 |
| xs:boolean | Boolean | xs:int, xs:integer | Int32 |
| xs:decimal | Decimal | xs:short | Int16 |
| xs:float | Float | xs:byte | SByte |
| xs:double | Double | xs:positiveInteger, xs:unsignedLong | UInt64 |
| xs:duration | Duration | xs:unsignedInt | UInt32 |
| xs:base64Binary | ByteString | xs:unsignedShort | UInt16 |
| xs:anyURI | QualifiedName | xs:unsignedByte | Byte |
| xs:date | DateTime | xs:normalizedString | NormalizedString (D9) |
| xs:token | Guid | xs:language | LocaleId |

Other types get no DataType (D9). Values are written with their own type for
String, Boolean, the integer types, Float, Double, Byte and SByte (D10), as
String otherwise.

## Verification

`ExportConformanceTests` runs the unit tests of AML-UA-XSLT (T00 to T13,
fifteen AML files, copied to `dotnet/OpcUaAml.Tests/Fixtures/aml-ua-xslt/`)
and compares our NodeSets with the XSLT output as graphs, using
`NodeSetComparer` (`dotnet/OpcUaAml.Core/Compare/`): namespace table in order,
aliases, models without PublicationDate, and per NodeId the node class,
BrowseName, DisplayName, Description, Documentation, ParentNodeId, DataType,
ValueRank, IsAbstract, Symmetric, InverseName, the value (XML text compared
structurally), the DataType definition with its fields (compared since
2026-09-19; the fifteen graphs stay equal) and the set of references, with aliases resolved and namespace
indexes replaced by URIs.

- Compatibility mode: all fifteen graphs are equal.
- Default: nine are equal; `1_AMLBaseLibraries`, `3_IE_Attribute`, `5_SUC`,
  `8_AMLAttributeLibrary`, `10_RefSemantic` and `11_Constraints` differ only by
  the deviations listed for them (D1, D2, D3, D5, D12). The test fails on any
  other difference and on a listed deviation that no longer shows.
- All outputs of both modes are valid against `UANodeSet.xsd` and load into
  NodeStates with the OPC UA .NET stack (`UANodeSet.Read`, `Import`).
- In the default output every reference into the document's own namespaces
  points to an existing node.

`ExportRuleTests` covers the deviations on `Fixtures/export/Deviations.aml`,
whose XSLT output (SaxonC-HE 13.0) is stored next to it; compatibility mode
reproduces it.

What is shown for the compatibility mode is shown on these sixteen documents
(the fifteen unit tests and `Deviations.aml`); no comparison with the XSLT
output of further documents is kept.

## Deviations from AML-UA-XSLT

The default output fixes evident bugs of the XSLT. `XsltCompatibility`
switches all of them off.

| | XSLT | Default | Unit tests |
|---|---|---|---|
| D1 | RefSemantic nodes have the DisplayName "RefSematic" | "RefSemantic" | T03, T10 |
| D2 | Tests `Version` and `Description` with unprefixed XPath names, which match only in CAEX 2.15 documents (no namespace). In CAEX 3.0 documents classes, InternalElements and ExternalInterfaces never reference their Version property, and classes lose their Documentation. | Both CAEX versions treated alike | T08 |
| D3 | GetObjectName lists `AttributeTypeClass`, no CAEX element, so the AML_ID and Version of an AttributeType with an ID are named after the ID while the class is named after its name: their ParentNodeId and the inverse HasComponent of its attributes point nowhere. Likewise an Attribute with an ID names its children by ID, while its own NodeId is built from owner and name, and its AML_ID is referenced but never created. | Named after the class, and after owner and name; the AML_ID of an Attribute is created | T08 |
| D4 | The inverse Organizes and a relative HasSubtype of a nested class use the parent's name with spaces, the parent's NodeId has them removed | Spaces removed | none |
| D5 | Every collection folder gets the descriptions of all libraries and hierarchies of the file as its Description | Descriptions of its own children only | T01, T08, T11 |
| D6 | A second SourceDocumentInformation, SuperiorStandardVersion or RefSemantic repeats the NodeId of the first | Numbered like AdditionalInformation (`_1`, `_2`) | none |
| D7 | Two libraries of the same name give two equal namespace URIs; the index lookup then concatenates both indexes (`ns=67`) | One URI, first index | none |
| D8 | The InternalLink partner is searched among all descendants of the partner element; several matches are joined into one NodeId, none gives `ns=n;s=`, always in the namespace of the near end | One reference per match, in the partner's namespace, none without a match | none |
| D9 | `xs:normalizedString ` carries a trailing space in the table and never matches; types missing from the table become the lower-cased XML Schema name (`datetime`), which is no UA data type; Decimal, NormalizedString and LocaleId have no alias | Trailing space ignored; no DataType for unknown types; aliases added when used (`i=50`, `i=12877`, `i=295`) | none |
| D10 | Float, Double, Byte and SByte values are written as `uax:String` although the DataType says otherwise; their DefaultValue is ignored | Written with their type, DefaultValue used like for String and integers | none |
| D11 | Tests for a constraint child `UnknownConstraint`; CAEX calls it `UnknownType`, so `CAEXUnknownConstraintType` is never used | `UnknownType` | none |
| D12 | Creates Version, Copyright and AdditionalInformation properties that no reference reaches: the Version of an InstanceHierarchy, every Copyright, and Copyright and AdditionalInformation of libraries and hierarchies (these also get a ParentNodeId that is not their owner's NodeId) | Referenced with HasProperty (HasComponent for AdditionalInformation) from the owner, parent is the owner | T05, T10, T11 |
| D13 | Splits class paths at the first `/`, so CAEX 3.0 bracket paths such as `[SUC_http://opcfoundation.org/UA/]/[BaseObjectType]` resolve to library `[SUC_http:` and no class; the HasSubtype and HasTypeDefinition references come out as `ns=;s=`. Every library generated by OPC 10000-83 Annex A is named after a namespace URI and is written this way | Bracket paths are split at `]/` into library and class chain | `ExportBracketPathTests`; found in the round trip of DI |
| D14 | Requires only the UA base model and `http://opcfoundation.org/UA/AML/`, although classes of imported libraries (the AutomationML base role, interface and system unit classes, and fallback libraries) are referenced in their own namespaces. A NodeSet importer does not know it has to load them and stops at the first unknown node (`Can't find node AutomationMLBaseRole`) | A RequiredModel per imported or fallback library; `nodesets/Opc.Ua.AMLStandardLibraries.NodeSet2.xml` provides the AutomationML standard libraries | `BundledNodeSetTests`; found in the round trip of `5_SUC.aml` |
| D15 | Drops `Attribute/@Unit`, although DIN SPEC 16592 maps it to a Property `Unit` and the draft base types declare `Unit` on `AMLBaseVariableType` | A Property `Unit` (String, PropertyType) below the attribute variable, BrowseName in the base types namespace | `D15_writes_the_unit_of_an_attribute_as_Unit_property`; found in the round trip and the DIN SPEC comparison |
| D16 | Exports a BPR 007 DataVariable (an attribute bound to a server node through `NodeId` and `RefDataSource`) as a plain `AMLBaseVariableType`, although the draft base types define `AMLOpcUaConnectionType` for it | Typed `AMLOpcUaConnectionType` with `VariableNodeId` (as `nsu=<URI>;…`, resolved through the server's NameSpaceTable), `ServerAddress` (EndpointURL, else DiscoveryURL) and `ServerAlias` (the server element's name); only when both Mandatory components can be filled and the attribute has no AttributeType. The BPR sub-attributes stay | `ExportConnectionTests` |
| D17 | Classes of one name in one library, nested below different parents, share a NodeId, and so do their attributes | The name is prefixed with the path of parent classes within the library (`A/X`, `B/X`); every other class keeps its name | `ExportClassKeyTests` |

Kept as the XSLT does it, although questionable (open questions for the
working group):

- Library and class BrowseNames carry no namespace index, so they are in
  namespace 0.
- The InstanceHierarchies folder Organizes its hierarchies, while each
  hierarchy names the folder as source of an inverse HasComponent.
- Objects without HasTypeDefinition: mirror objects (IsAMLMirroredAs only).
  The XSLT also leaves untyped the InternalElements whose SystemUnitClass is
  not in the document and not used through an alias, and ExternalInterfaces
  without class, of `AutomationMLInterfaceClassLib/AutomationMLBaseInterface`
  itself or of an InterfaceClass missing from the document; the default types
  them (D27). OPC UA requires a type definition for Objects.
- The CAEXFile references the collection folders only for libraries other
  than the AutomationML base libraries, although the folders exist.
- `xs:anyURI` maps to QualifiedName and `xs:token` to Guid (first match in the
  table; the table also lists UriString for `xs:anyURI`).
- Models: a library without Version gets the model version "" and the
  required model version "", one with Version 0 the versions "0" and "0.0.0".
- The file requires AML base types 1.0.1 of 2019-09-09; the base types NodeSet
  of the working group declares 1.00 of 2016-02-22.
- Values of DateTime, Guid, Duration, QualifiedName, Decimal and the like are
  written as String.

## OPC 30040 v1.00

A second mode following OPC 30040 v1.00 (2016) is not implemented. The
exporter keeps the rules in separate methods (namespaces, NodeIds, the
References template, data types), so such a mode would replace those. What
v1.00 does differently, from its text and the example in Annex A:

| Topic | OPC 30040 v1.00 | AML-UA-XSLT |
|---|---|---|
| Namespaces | Index 1 AML base types, one namespace per document (server specific URI, e.g. `http://www.iosb.fraunhofer.de/Topology.aml`), optionally `http://opcfoundation.org/UA/AML/AMLLibs/` for the standard libraries | Index 1 the file, 2 the base types, one namespace per library and InstanceHierarchy, one per imported library |
| NodeIds | Numeric (`ns=2;i=8`) | Strings from names and IDs |
| CAEXFile | Object named after the file, `CAEXFileType`, collection folders as HasComponent (Mandatory in the type) | Object `CAEXFile`, collection folders by Organizes, plus AttributeTypeLibs |
| Collections to libraries and hierarchies | HasComponent | Organizes |
| Library to class | Organizes (text), the Annex A example writes HasAMLInternalLink (`ns=1;i=4002`) | Organizes |
| Class without base class | HasSubtype from `CAEXObjectType` | from the alias of AutomationMLBaseInterface or AutomationMLBaseRole, `CAEXObjectType` for SystemUnitClasses |
| ID and Version | Properties `ID` and `Version` of `PropertyType` (`i=68`) | `AML_ID` and `Version` of `AMLBaseVariableType` |
| SchemaVersion | Property `CAEXSchemaVersion` | `SchemaVersion` |
| Attribute | Variable of `BaseDataVariableType` (`i=63`) | `AMLBaseVariableType` or the AttributeType's VariableType |
| Children | Inverse HasComponent to the parent on InternalElements, attributes and interfaces | Forward HasComponent from the parent; inverse only on attributes |
| Data types | Table 20: decimal Double, anyURI String, token String, integer Int64, positiveInteger Int64, dateTime DateTime, time Duration, hexBinary ByteString, QName String, NOTATION and IDREFS ListOfString | see the table above |
| CAEX 3.0 | Not covered: no AttributeTypeLib, constraints, RefSemantic, mirror objects, SourceDocumentInformation | Covered, with the reference types HasAMLReferenceType, IsAMLMirroredAs, HasAMLConstraint, HasAMLRequirement and the constraint VariableTypes of the draft base types |
| AutomationMLBaseInterface | ObjectType `ns=1;i=1002` of the base types | Dropped from the draft base types; comes from the AutomationMLInterfaceClassLib namespace |

## DIN SPEC 16592

DIN SPEC 16592:2016-12 extends OPC 30040 v1.00 and is the published reference
the AML-UA-XSLT rules revise. Where it differs from what the XSLT (and this
port) writes:

| Topic | DIN SPEC 16592 | AML-UA-XSLT and this port |
|---|---|---|
| Role assignment | Two ReferenceTypes, `HasAMLSupportedRoleClass` (inverse `IsSupportedRole`) and `HasAMLRoleRequirement` (inverse `IsRequiredRole`) | One `HasAMLRoleReference`, as in OPC 30040 |
| Attribute unit | Property `Unit` (String) | The XSLT drops it, although the draft base types declare `Unit` as an Optional property of `AMLBaseVariableType`; this port writes it by default (D15) |
| Attribute DefaultValue, RefSemantic, constraints | Properties `DefaultValue`, `RefSemantic`, constraint properties | Covered, with the draft base types' constraint VariableTypes and `HasAMLConstraint` |
| Links to other information models | `HasAMLUAReference` (inverse `IsAMLReferenceOf`) from an element whose ExternalDataConnector points at a node of another model, e.g. IEC 61131-3 | Not written |
| Entry points | `AutomationMLFiles` (file view), `AutomationMLInstanceHierarchies`, `AutomationMLLibraries` | `CAEXFile` with collection folders |
| Several documents | One ObjectType per class, whichever document holds it | One namespace per library; classes of other documents only through aliases (see Known limits) |
| UA configuration in AML (clause 6) | Server element with DiscoveryURL, EndpointURL, TransportProfileURI, SecurityPolicy, MessageSecurityMode, UserToken, NamespaceTable; variables reference the server element's ID and carry a NodeId | Not an export topic; the addressing in [servers](server.md) follows BPR 007 DataVariable, which covers DiscoveryURL, EndpointURL, SecurityPolicy and NamespaceTable |

The unit is written (D15), and bound attributes become `AMLOpcUaConnectionType` variables (D16). `HasAMLUAReference` and the split role references
are not: the draft base types this export requires define neither, so they
would need ReferenceTypes of our own; they are questions for the working
group.

## Second mode: the inverse of Annex A

The rules above export an AML document. An OPC UA model that the import put
into a document by OPC 10000-83 Annex A is AML too, so they export it as AML:
its Variables, Methods, DataTypes and ReferenceTypes become Objects and
ObjectTypes (chain A of the [round trip](roundtrip.md)). That is what the rules
say, and it is of no use to someone who wants the OPC UA model back.

`ExportMode.AnnexAInverse` (`AnnexAInverse.cs`) reads the Annex A libraries and
instances of one namespace and writes the nodes they came from:

| Annex A in AML | Written as |
|---|---|
| InterfaceClass in `ICL_<uri>`, the inverse as nested class | UAReferenceType with InverseName, Symmetric, IsAbstract |
| AttributeType in `ATL_<uri>` (not `ListOf…`) | UADataType with its Definition, EnumStrings, EnumValues or OptionSetValues, and new encodings for structures |
| SystemUnitClass in `SUC_<uri>` | UAObjectType, or UAVariableType when it derives from BaseVariableType |
| InternalElement of `UaMethodNodeClass` | UAMethod, with MethodDeclarationId found in the types of its holder |
| InternalElement with a `Value` attribute | UAVariable with DataType, ValueRank, ArrayDimensions and Value |
| other InternalElement | UAObject |
| `ModellingRule` of the child's interface | HasModellingRule |
| SupportedRoleClass or RoleRequirements to `RCL_<uri>` | HasInterface |
| ExternalInterface with `ReferenceIds` | the listed non hierarchical references; an entry that is no NodeId (the IDs Opc2Aml gives the declarations it repeats below a typed declaration, the elements made in AML) names the element of that ID, written with the NodeId the export gives it |
| instances below the ns0 folders of the InstanceHierarchy | UAObject and UAVariable below Objects or Server |
| instances of the namespace with no node of it above them (the Apply puts them into `IH_<name>` or below an element of the user's) | UAObject and UAVariable organized by Objects |
| an element at the top of `IH_<name>` without a NodeId | a new node of the namespace, organized by Objects |
| an element without a NodeId whose type is in `SUC_<uri>`, in any InstanceHierarchy (what **New instance…** made in `OpcUaInstances`, `Plant` …), with no node of the namespace above it | a new node of the namespace, organized by Objects |
| an element without a NodeId whose type is of another namespace, outside the top of `IH_<name>` | not written; a note names it (`NodeSetExporter.NotesOf`, the log, `uaaml export` on stderr) |

NodeIds are the ones Annex A kept in the IDs and `NodeId` attributes, so the
result can replace the original. Values are written for built in types and
their subtypes, texts with their locale, NodeIds, enumerations (Annex A
writes the name, OPC UA the number), option sets (Annex A writes one boolean
per option), Arguments, and structures of the namespace itself or of a
bundled model (UA, DI), whose XML encodings are known. Annex A keeps no
EncodingMask: a structure with optional fields gets one from the optional
fields that hold a value in the AML (OPC 10000-6, 5.3.6), and a field that
allows subtypes is written as an ExtensionObject of the field's own DataType,
since Annex A keeps no subtype. Unions are left out. A DisplayName that
differs from the BrowseName comes back; a node that two parents hold is
written once with a reference from each (in an instance hierarchy the second
parent holds it by an InternalLink). The AML does not say which parent the
original named as ParentNodeId; the inverse names one as most models of the
OPC Foundation do: a parent through HasComponent, HasProperty … before one
through HasAddIn, before one that organizes; then a parent no other parent of
the node holds (a type before its MachineryBuildingBlocks); then the first one
met. A node of another model that a node of this one holds (DI's
`<ImageIdentifier>` below a Powertrain declaration) is referenced, not written
again. The RequiredModels are all models whose libraries Opc2Aml wrote before
the model's own, in that order, which puts each after the models it requires;
Annex A keeps no list of them. A BrowseName that starts with a digit gets the
SymbolicName the models write for it ("S" before it, "_" for any character an
identifier cannot hold: `1XPhase` → `S1XPhase`); it is derived, Annex A carries
no SymbolicName. Children that Opc2Aml repeats below typed declarations
are recognised by their NodeId and written once. A copy the Apply placed below
an element keeps the NodeId attributes of the instance it was copied from;
when that instance is in the document too, or an earlier copy took the
NodeIds, the copy is another instance and gets new NodeIds throughout.

```bash
uaaml export Opc.Ua.Di.NodeSet2.xml.amlx -o DI.NodeSet2.xml --annex-a-inverse
uaaml export plant.aml -o fx-ac.xml --annex-a-inverse --namespace http://opcfoundation.org/UA/FX/AC/
```

Without `--namespace` the document must hold the libraries of exactly one
namespace besides the UA base model; otherwise the export names the
candidates. In the plugin, the export dialog offers both modes and lists the
namespaces. With **Settings ▾** › **Additions to Annex A** on, the plugin
converts with all five additions and its exports of a model as it was (the
second mode of the dialog, **ModelDesign…**) read all five, as far as the
document records them; a note for each addition asked for and not recorded
goes into the log, and the status line counts it. Off, which is the default,
the plugin converts and exports as before.

What does not come back is what Annex A does not carry into AML. The round
trip measures it node by node (chain C in [roundtrip](roundtrip.md)):

- Documentation, type dictionaries and their variables, and nodes no type or
  folder holds.
- The original NodeIds of encodings; structures get new ones.
- Descriptions of DataTypes in some models, of option set bits, and the field
  definitions of some option sets.
- Matrices and values of white space alone (Opc2Aml writes an empty Value
  attribute for them and for no value alike; an empty value and an empty
  array it writes as an empty Value element since patch 0025, a LocalizedText
  without Text as an empty text since patch 0033, and they come back), and values of structures from models that are neither the exported
  one nor bundled, of unions, and of structures whose field that allows
  subtypes held a subtype.
- References a declaration has to declarations of another type, for example to
  the placeholders of its own type definition: in AML they look like the
  children Opc2Aml repeats below every typed declaration.
- The DataType of a VariableType without a `Value` attribute (DI 468).

### D18 A supertype that is in no library of the document

A class whose `RefBaseClassPath` names a library the document neither holds
nor reaches through an `ExternalReference` has no namespace to point into. The
XSLT writes `ns=;s=`, which no OPC UA tool reads: the file is lost, not just
incomplete. The class is written without a supertype instead, and the export
says so: `NodeSetExporter.NotesOf(nodeSet)` returns one sentence per such
class for the NodeSet the export returned, and `uaaml export` prints them as
`note:` lines. `ExportNotesTests`.

### D19 Libraries of one name and different kinds

A class is looked for in the library of the matching kind. The XSLT stops at
the first library that carries the name, whatever kind it is, so a class of
the next kind is never found and its `HasTypeDefinition` disappears without a
word.

### D20 InternalLinks of CAEX 3.0

CAEX 3.0 names each side of an InternalLink by the ID of its interface;
CAEX 2.15 wrote `element ID:interface name`. The XSLT splits every side at the
colon, so a side of the 3.0 form is nothing to it and every link of a CAEX 3.0
document is dropped without a word. A side that is the ID of an
ExternalInterface is taken as that interface, and `HasAMLInternalLink` leads
from one interface to exactly the other; a side of the 2.15 form is split as
before. `ExportInternalLinkTests`.

### D21 InternalLink sides in brackets

CAEX 2.15 allows each part of a side in brackets, `[element ID]:[interface name]`,
so that an ID or a name may hold a colon. The RobotCell example of
AutomationML e.V. writes all its 18 links so. The XSLT splits at the first
colon and keeps the brackets, finds no element of that ID and drops every such
link without a word. The default removes the brackets of either part.
`ExportInternalLinkTests`; found in measurement R2-9.

### D22 Every alias used is declared

The XSLT writes a class path as an alias: the supertype
`AutomationMLInterfaceClassLib/AutomationMLBaseInterface` of an InterfaceClass
without base class (`AutomationMLBaseRoleClassLib/AutomationMLBaseRole` of a
RoleClass), and the part after the `@` of `Alias@Lib/Class`. It declares such
aliases only for libraries reached through an `ExternalReference`, or as a
fallback when the document never mentions the base class. A document that
holds its own `AutomationMLInterfaceClassLib` (all four MTP manifests of R2-9),
or writes `Alias@` without an `ExternalReference` for it (the ZVEI manifest),
gets aliases that stand for nothing, and Opc2Aml stops with `IdentifierMissing`.
The default writes a declared alias as it is; otherwise the NodeId of the
class the document holds under that path; otherwise, for a library reached
through an `ExternalReference`, an alias declared for it. A path that leads to
no class the document knows gives no reference and a note, as D18.
`ExportThirdPartyTests`.

### D23 A document without FileName

`CAEXFile/@FileName` is required, but some documents leave it empty (the five
CAEX 2.15 libraries among the resources of Aml.Engine). The XSLT names the
file's model `http://opcfoundation.org/UA/AML/` + FileName, which is then the
URI of the AML base types: an importer takes the export for the base types
and misses `CAEXObjectType`. The default names the model after the first
InstanceHierarchy or library, `http://opcfoundation.org/UA/AML/<Name>.aml`, and
says so in a note.

### D24 Attributes and interfaces of RoleRequirements

CAEX lets a RoleRequirements hold attributes and ExternalInterfaces: what the
role requires of the element (AR Drive Configurations puts its axis and gear
data there, the AAS examples the variables of operations). The XSLT leaves the
attributes out on purpose (`Attribute` template, test on the parent) and has
no place for either in the draft base types. Its interfaces it writes as
Objects below a parent `RoleRequirements` that is no node, with no type and
no reference from the element; Opc2Aml fails on them with a
`NullReferenceException`. The default writes neither, keeps the
`HasAMLRoleReference`, drops InternalLinks to such an interface, and names
what is left out in a note per RoleRequirements. Writing the attributes as
variables of the element would mix what the role requires with what the
element has; the working group would have to decide that.
`ExportThirdPartyTests`.

### D25 Objects whose class is in no library of the document

An InternalElement, ExternalInterface, attribute or role reference whose class
path leads into a library the document neither holds nor reaches through an
`ExternalReference` is written as the XSLT writes it: without type definition
(an attribute as `AMLBaseVariableType`, a role reference not at all). The XSLT
says nothing about it; the default names the element and the path in a note,
as D18 does for classes. A path that names a class of another kind (the
MTPPy manifests give their OPC UA items `RefBaseSystemUnitPath="MTPCommunicationICLib/DataItem/OPCUAItem"`,
an InterfaceClass) is named as such. The 41 classes of R2-9 whose kind could
not be derived had a D18 note already. Such InternalElements and interfaces
are `CAEXObjectType` objects (D27). `ExportThirdPartyTests`.

### D26 Values that do not fit their data type

The XSLT passes every value through. One value that the UA decoder cannot read
as the data type it is written with stops a whole import, with a message about
a number format and no word of where it came from: `ToDo` in an `xs:double`
(AR Drive Configurations), 255 in an `xs:byte`, which is signed (ZVEI and
BucketMTP manifests), `0.0` as an `xs:boolean` (ZVEI). The default writes such an
attribute without a value and names the element, the attribute, the value and
its type in a note. The test is the one of the stack's XML decoder
(`XmlConvert`, white space around the value allowed, Booleans in any case).
Fix the value in the document to get it into the NodeSet. `ExportThirdPartyTests`.

### D27 Objects without a type definition

OPC UA requires a type definition for every Object, and Opc2Aml fails on one
without (`NullReferenceException` in
`NodeSetToAML.CreateClassInstanceWithIDReplacement`, R2-9). The XSLT writes
InternalElements and ExternalInterfaces without one where their class cannot
be resolved (D25), interfaces without `RefBaseClassPath`, and interfaces of
`AutomationMLBaseInterface` itself. The default gives such an interface the
base interface class where the document knows it, and every other such Object
`CAEXObjectType`, the type the base types have for every CAEX object and the
one an InternalElement without `RefBaseSystemUnitPath` gets anyway; the D25
note stays. The draft base types have no own type for interfaces
(`AutomationMLBaseInterface` is commented out there). Mirror objects keep
`IsAMLMirroredAs` alone, as in the XSLT. `ExportThirdPartyTests`.

### D28 Classes of the AutomationML standard libraries

The XSLT adds the AutomationML base role and interface libraries as fallbacks
only when the document never mentions `AutomationMLBaseRole` or
`AutomationMLBaseInterface`. Libraries built on them (the communication and
AAS libraries of AutomationML e.V., the BPR libraries of Aml.Engine) name their
base classes by path without holding them or an `ExternalReference`, so their
classes got no supertype (D18). By default such a library is added when the
document names one of its classes (a path, also after `Alias@`, or a RoleClass
or InterfaceClass without base class) and neither holds a library of that name
nor reaches one through an `ExternalReference`. It gets an alias for each class
used, in the namespace `http://opcfoundation.org/UA/AML/<library>`, and D14
makes the model required. Only the 22 classes of
`nodesets/Opc.Ua.AMLStandardLibraries.NodeSet2.xml` count, the export of
`1_AMLBaseLibraries.aml` (`D28_the_classes_known_are_those_of_the_bundled_NodeSet`
keeps the list in step); any other path in those libraries stays a note.
Measured on the five R2-9 documents with the 41 objects whose kind could not
be derived: classes without supertype went from 36 to 2 (both name a BPR
library, which is not bundled). `ExportThirdPartyTests`.

### Beyond the deviations: what a NodeSet must be

Three things the XSLT produces that are not a matter of taste, because the OPC
Foundation's own stack refuses the file: one alias name standing for two
different nodes (which happens as soon as one `ExternalReference` covers
several libraries), two libraries of one kind and name sharing a NodeId and a
`Model` entry, and one node carrying the same reference twice (a
`SupportedRoleClass` and a `RoleRequirements` naming one role). The default
mode writes each of them once. `ExportWellFormedTests` checks all of it on
every fixture, including `Deviations.aml`, and loads each result with the
stack.

## Known limits

- Classes referenced but not contained in the document are only known through
  `ExternalReference` aliases; there is no library catalog as for the import.
- Only the classes of `Opc.Ua.AMLStandardLibraries.NodeSet2.xml` are known
  without the document (D28). A path into another library the document does
  not hold, such as the BPR libraries (`AutomationMLBPRRoleClassLib/ExternalData`),
  still gives no supertype or type (D18, D25).
- Libraries are known by name, as AML paths name them; two libraries of one
  name in a document (which CAEX does not allow) are searched together.
- The export reads the CAEX XML. An `.amlx` container is read through
  Aml.Engine; only its root document is exported.
- Size: the AML libraries of UA and DI (`Opc.Ua.Di.NodeSet2.xml.amlx`) give
  285 000 nodes in 13 seconds; the whole NodeSet is built in memory.
- The command line reads and writes `.amlx` containers as it does `.aml`
  files (`AmlFiles`); saved into a container that exists, only its root
  document is replaced and the other parts stay.
- An ExternalDataConnector's `refURI` (a reference into another file) gives
  no reference. Wassilew et al. (2016, 2017) propose `HasAMLExternalLink` for
  it; the draft base types have no such ReferenceType.
- Variables are `AMLBaseVariableType` or the AttributeType's VariableType.
  The DataAccess types of Part 8 (AnalogItemType, TwoStateDiscreteType,
  MultiStateDiscreteType), chosen by data type as Wassilew et al. do, would
  depart from both the XSLT and DIN SPEC 16592; not done.
- Deliberately not done, because the draft base types define neither and the
  choice belongs to the working group: `HasAMLUAReference` (bound attributes
  get `AMLOpcUaConnectionType` instead, D16) and DIN SPEC 16592's split into
  `HasAMLSupportedRoleClass` and `HasAMLRoleRequirement`.
