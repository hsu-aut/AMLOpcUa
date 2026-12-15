# Round trip: both mappings and back

Two standardized mappings connect OPC UA and AutomationML, one per direction:

- UA to AML: OPC 10000-83 Annex A, implemented by Opc2Aml ([import](import.md)).
- AML to UA: the rules of the AutomationML and OPC Foundation working group,
  AML-UA-XSLT, which revise OPC 30040 ([export](export.md)).

Nobody designed the two as a pair. The round trip sends a model through one
mapping and back through the other, and it reports per concept what arrives.

```bash
uaaml roundtrip Opc.Ua.Di.NodeSet2.xml --search nodesets -o report.md
uaaml roundtrip plant.aml VDI3682_Lib_v0.1.aml -o report.md
uaaml roundtrip Opc.Ua.Di.NodeSet2.xml --inverse -o report.md
```

A `.xml` file runs chain A, any other file runs chain B; `--inverse` runs a
NodeSet through chain C:

| Chain | Steps | Matched by |
|---|---|---|
| A | NodeSet, Annex A import, export, NodeSet | BrowseName of types and their declarations in the file's own model |
| B | AML document, export, Annex A import, AML document | path of InternalElements; library and name of classes |
| C | NodeSet, Annex A import, export by the inverse of Annex A, NodeSet | NodeId: every fact of every node of the file's own model |

A step that fails does not stop the run: the report names the step and the
error, and the command returns 1. The code is in
`dotnet/OpcUaAml.Core/Roundtrip/`; `RoundtripTests` pins the numbers below, so
a change in either mapping shows up as a failing test.

## Corpus

Run on 2026-09-19 over the bundled NodeSets, the UAFX 1.00.04 fixtures, the 15
AML-UA-XSLT test documents, the ISO_PT domain library v0.3 of AMLPetriNet and
the VDI 3682 library v0.1.

### Chain A: NodeSet to AML to NodeSet

| Criterion | DI | Safety | FX Data | FX AC | FX CM |
|---|---:|---:|---:|---:|---:|
| Types present, by name | 44/44 | 6/6 | 1/1 | 28/28 | 24/24 |
| Type keeps its node class | 42/44 | 6/6 | 1/1 | 27/28 | 22/24 |
| Supertype kept | 44/44 | 6/6 | 1/1 | 28/28 | 24/24 |
| Original NodeId recoverable | 44/44 | 6/6 | 1/1 | 28/28 | 24/24 |
| Instance declarations present | 174/174 | 34/34 | 2/2 | 138/138 | 80/80 |
| Declaration keeps its node class | 59/174 | 4/34 | 0/2 | 47/138 | 19/80 |
| Declaration keeps its type definition | 151/151 | 32/32 | 2/2 | 126/126 | 77/77 |
| ModellingRule as HasModellingRule | 0/148 | 0/34 | 0/2 | 0/138 | 0/73 |
| ModellingRule recoverable (attribute) | 148/148 | 34/34 | 2/2 | 138/138 | 73/73 |
| Methods stay Methods | 0/23 | 0/2 | | 0/12 | 0/3 |
| DataTypes stay DataTypes | 0/9 | 0/5 | 0/29 | 0/12 | 0/33 |
| ReferenceTypes stay ReferenceTypes | 0/5 | | | 0/13 | 0/12 |

What survives is everything the AML side can hold as a name, a class or an
attribute: the type hierarchy, the declarations with their type definitions,
the original NodeIds and the ModellingRules as attribute values. What is lost
is the OPC UA meta model:

- Variables and VariableTypes become Objects and ObjectTypes. Annex A turns a
  Variable into an InternalElement with a Value attribute; the export turns
  every InternalElement into an Object.
- Methods become Objects, for the same reason.
- DataTypes become VariableTypes: Annex A makes them AttributeTypes, the export
  makes every AttributeType a VariableType.
- ReferenceTypes become ObjectTypes: Annex A makes them InterfaceClasses, the
  export makes every class an ObjectType.
- No ModellingRule arrives as a HasModellingRule reference. The export has no
  concept for it; the rule is still readable as the `ModellingRule` attribute.

A NodeSet that went through AML is therefore no substitute for the original.
The import keeps the NodeIds, so an AML model can always be related to the
original NodeSet, which is what [instances](instances.md) and
[servers](server.md) rely on.

### Chain C: NodeSet to AML and back by the inverse of Annex A

Chain A shows that the two standards do not form a pair. Chain C replaces the
way back with the inverse of Annex A, a second export mode that is not a
standard ([export](export.md#second-mode-the-inverse-of-annex-a)). It compares
the result with the original node by node (`NodeSetComparer.Flatten`): a fact
is kept when the same NodeId has the same value.

A lost fact counts as lost on the way in (Annex A) when the AML shows that it
never arrived there: the node is not in the AML, a reference type appears on
neither end, the Value attribute is empty (Opc2Aml writes it so for no value,
an empty one and a matrix alike), a VariableType has no Value attribute (its
DataType is the attribute's type), the element has no Description or the
DataType no field definitions, or only the description of a field is missing.
Documentation is never carried (unless the addition `documentation` is on, below). The rest are losses of the inverse itself,
given in brackets.

| Criterion | DI | Safety | FX Data | FX AC | FX CM |
|---|---:|---:|---:|---:|---:|
| Nodes present, with their node class | 413/447 (0) | 85/91 (0) | 65/186 (0) | 432/511 (0) | 414/545 (0) |
| BrowseName and DisplayName kept | 411/447 (0) | 85/91 (0) | 65/186 (0) | 432/511 (0) | 414/545 (0) |
| Description kept | 16/16 | 37/40 (0) | 1/7 (0) | 5/11 (0) | 0/4 (0) |
| ParentNodeId kept | 345/360 (0) | 73/74 (1) | 32/82 (0) | 378/437 (0) | 343/397 (0) |
| DataType kept | 231/246 (0) | 66/66 | 25/77 (0) | 272/311 (0) | 222/278 (0) |
| ValueRank and ArrayDimensions kept | 145/145 | 14/14 | 36/36 | 221/242 (0) | 272/272 |
| IsAbstract, Symmetric, InverseName kept | 28/28 | 2/2 | 7/7 | 20/20 | 23/23 |
| MethodDeclarationId kept | 28/28 | | 6/6 | 27/35 (0) | 14/14 |
| Values kept | 96/111 (0) | 12/13 (0) | 18/71 (0) | 73/108 (1) | 56/115 (2) |
| DataType definitions kept, per field | 29/36 (0) | 16/22 (1) | 113/125 (3) | 37/48 (0) | 230/244 (4) |
| References kept | 1448/1539 (1) | 220/236 (4) | 128/581 (0) | 1528/1826 (0) | 1433/1940 (2) |
| Documentation kept | 0/79 | 0/15 | 0/33 | 0/64 | 0/45 |

What Annex A does not carry, found in the AML Opc2Aml writes:

- Documentation; type dictionaries and their variables; encodings; nodes no
  type or folder holds (most of FX Data).
- Descriptions of some DataTypes and of option set bits; the field definitions
  of some option sets.
- Values that are empty, and matrices: the Value attribute stays empty either way.
- The DataType of a VariableType without a Value attribute (DI 468).
- Some references between declarations, for example to the placeholders of a
  declaration's own type definition (Safety 5000 to 6029), and references
  between declarations that Annex A does not write at all (FX CM 4001,
  HasCause 53, HasDictionaryEntry).

What the inverse loses itself is small: a ParentNodeId that Safety writes for
an organized node and DI does not (the AML cannot tell them apart), and a few
references and definition fields. Methods, DataTypes and ReferenceTypes, 0 %
in chain A, come back completely.

#### What the percentage does not count

The figures above count the facts `NodeSetComparer` compares: node class,
BrowseName, DisplayName, Description, ParentNodeId, DataType, ValueRank and
ArrayDimensions, IsAbstract, Symmetric, InverseName, MethodDeclarationId,
values, definition fields, references and Documentation. Attributes neither
Annex A nor the comparison carries are not in the denominator:
`Category`, `SymbolicName`, `ReleaseStatus`, `AccessLevel`,
`UserAccessLevel`, `Historizing`, `WriteMask`, `UserWriteMask`,
`AccessRestrictions`, `RolePermissions`, `Executable`, `DataTypeVersion`,
the root `Extensions`, the locale of a node's texts, and the version a
`RequiredModel` asks for. A reader who wants a number for "everything in the
file" has to add those. The ones Annex A maps are counted apart with
`--extended` (below).

A reference counts once: its source, type, target and direction make it, and a
NodeSet that lists it several times (MachineVision.AMCM lists one eight times)
holds one reference. An empty ParentNodeId, DataType or MethodDeclarationId
counts as none. The facts of a model are those of its own namespace; for the
base model, whose NodeIds carry no namespace URI, those without one (until
2026-12-03 the base model itself counted no facts).

The text of a String or ByteString counts as written, white space and all, as a
scalar and as an item of a list alike: a String of white space only is a value,
lost on the way into AML where the AML holds it empty (Opc2Aml reads it as
empty, Aml.Engine drops it). Until 2026-12-15 the items of a list were compared
trimmed and counted as kept (IMM2MES 7, Pumps 2 in the run of record). White
space between elements is formatting and does not count; the fields of a
structure are still compared trimmed, since the comparison does not know their
DataType (MachineVision writes empty `Id` fields as a line break and spaces).
A LocalizedText without Text (`<LocalizedText/>`) is the same value as one with
an empty Text: OPC 10000-6 (5.2.2.14) omits the Text when it is null or empty.
Until 2026-12-15 the two counted as different values, and Opc2Aml wrote the
first like no value (146 values lost on the way into AML in the run of record);
patch 0033 writes it as an empty text, which comes back.

A field of a DataType definition compares with the defaults UANodeSet.xsd gives
it: DataType `i=24` and Value -1 where not written, as ValueRank -1. A TypeId
of the base model names its DataType and encoding also where the file lacks
the encoding node (a NodeSet of the base model written without encodings);
the bundled UA NodeSet gives the name. The split "lost on the way into AML /
by the inverse" takes the base model's NodeIds in the AML as the comparison
writes them, bare (before `fix/inverse-mc`, every loss of the base model counted
as lost on the way into AML), and puts down to the way into AML what the
element in AML does not have: ArrayDimensions, ValueRank or IsAbstract it was
written without (Opc2Aml writes no ArrayDimensions for a VariableType; the
OPC Foundation's libraries no ValueRank for a VariableType and no IsAbstract
for a DataType), and the fields of a structure of which Opc2Aml left one out (a
field called NodeId meets the class's NodeId attribute: UA i=382, i=598).

Two losses the import now names rather than leaves to be discovered: a child
that hangs off its type only through `Organizes` or a reference type the model
defines itself (DI has two, AutoID two, 122 in the corpus, each taking its
subtree with it), and the instances of the model, which stay in the converted
document's instance hierarchy and are not merged into the target.

#### Measurement checks

Five options check the measurement itself and add what the thirteen criteria
do not count. They write `<report>.checks.md` and `<report>.checks.csv`
(subject, check, criterion, original, kept, lost on the way into AML); the
report of the criteria stays as it is, byte for byte apart from the duration
(`RoundtripMeasurementTests`, and `test/roundtrip/same-criteria.sh` over a
list of NodeSets). A check that fails is reported as `stopped: <error>`; the
criteria and the other checks of that NodeSet stay.

- `--null`, the null round trip: each NodeSet is written again by the writer
  of the inverse, without AML in between (`AnnexAInverse.Rewrite`): the same
  code for nodes, references, NodeIds, the namespace table, aliases and the
  document, with the content taken from the NodeSet instead of the AML. It is
  read back from text by the reader the originals are read with (it keeps
  text of white space, which is data) and compared as chain C compares, with no loss put down
  to Annex A. What it loses, the writer or the comparison lose; for DI it
  loses nothing.
- `--twice`, the fixed point: chain C again on the result of chain C, the
  second result compared with the first. A NodeSet in the image of Annex A
  and its inverse should come back unchanged; a loss here is a loss of the
  inverse on its own output or of Annex A on a NodeSet the inverse wrote.
- `--extended`, criteria apart from the thirteen:
  - "Node present" and "NodeClass equal (of the nodes present)", which the
    first criterion counts as one;
  - the attributes Annex A Tables A.5 to A.7 mark as mapped ("X") and the
    thirteen do not count: WriteMask, RolePermissions, AccessRestrictions
    (A.5), EventNotifier (A.6), AccessLevel, AccessLevelEx,
    MinimumSamplingInterval (A.7). An attribute counts where the original
    writes it and is kept when the result has the same value, a missing one
    counting as the default of UANodeSet.xsd. A NodeSet carries AccessLevelEx
    in the upper bits of AccessLevel: the lower eight bits count for
    AccessLevel, set upper bits for AccessLevelEx. The attributes the tables
    mark as never present (UserWriteMask, UserRolePermissions, Executable,
    UserExecutable, UserAccessLevel, Historizing) are not counted;
  - every fact of the thirteen criteria in two groups: serialization
    artefacts (DataType encodings, type dictionaries and their descriptions,
    what such a node holds, references to or from them, Documentation) and
    model content (everything else). The two add up to the thirteen.
- `--load-check`: the written NodeSet is validated against UANodeSet.xsd
  (`--xsd`, else the copy of UA-Nodeset 4b79bcf, 1.05.04, that ships in
  `schema/`), imported by the OPC UA .NET stack (`UANodeSet.Import`) into a
  system context after the models it requires, and every NodeId it refers to
  (reference targets, type definitions, supertypes, DataTypes, ModellingRules)
  is looked up among its own nodes, those of the required models and the UA
  base model. The result is `loadable`, or the first thing that failed:
  `schema`, `import`, `unresolved`. With `--model-compiler <exe>` the OPC
  Foundation's ModelCompiler (dotnet tool `OPCFoundation.Opc.Ua.ModelCompiler.Tool`,
  2.8.15 tried) is a second loader: it compiles the written NodeSet with the
  models it requires (`compile -d2 ... -version v105`) and is reported as
  `compiled` or with the exception it stops at, the first such line of its
  whole output; with `-o` the whole output of each compile is kept in
  `<report>.modelcompiler/`, one file per NodeSet and side. The compiler opens
  every file it reads without sharing, so it reads copies of the required
  NodeSets of its own; round trips side by side no longer make it fail.
  It stops at a type definition
  or supertype it cannot find; a plain reference to a missing node it passes
  over, which the first loader counts. open62541's nodeset compiler was not
  taken: it turns a NodeSet into C code, and whether that loads needs a C
  build of open62541.
- `--load-check-original` (with `--load-check`): the same checks, both loaders,
  on the original NodeSet, reported as "Load check of the original"; what does
  not load as published is no finding of the round trip.
- `--no-bundled-encodings`: the inverse takes no XML encodings from the
  bundled UA and DI NodeSets (it does so to write values of their structures).
  For measuring UA and DI themselves, where the bundled file is the original.
  The encodings OPC 10000-6 fixes for Argument (i=297) and EnumValueType
  (i=7616) are written either way; they come from no file.

#### Additions to Annex A

Some of what a NodeSet holds has no place in Annex A. An addition carries one
such kind into AML so that a reader that does not know it reads the document as
before. None is a standard. Each is switched on by name, for the converter and
for the inverse alone:

```
uaaml convert <NodeSet.xml> --annex-a-extension documentation -o <out.aml>
uaaml export <out.aml> --annex-a-inverse --annex-a-extension documentation -o <back.xml>
uaaml roundtrip <NodeSet.xml> --inverse --annex-a-extension documentation
```

Off, which is the default, Opc2Aml writes what it wrote before and the inverse
reads what it read before. The switch is repeatable and takes names separated
by commas. Built: `documentation` (E1), `type-dictionaries` (E7),
`encodings` (E4), `value-states` (E3), `descriptions` (E5). The plugin has one
switch for all five, **Settings ▾** › **Additions to Annex A**, off by default:
on, every conversion it starts writes them and every export of a model as it
was reads them (docs/export.md).

The texts the additions carry (Documentation, Description, a Value) are taken
from the NodeSet file, read again: the converter's model reads text of white
space only as empty. Aml.Engine drops such text when it reads the AML, so the
carrier that holds it gets `xml:space="preserve"`, which the elements below it
inherit; the copied elements keep the attributes the file states on them,
`xml:space` too, and no other, and the inverse writes them back so (patch
0032). The AML is written indented, and inside such a carrier the indentation
is read back as text; a value holds text or elements, never both, so the
inverse drops white space beside the elements of a carried Value.

The carrier is CAEX `AdditionalInformation`, the one element of CAEX 3.0 whose
content the schema leaves open (it has no type, so any content is valid). Every
element Annex A derives from a node gets one, found as the inverse finds a node:
by its ID, which Annex A derives from the NodeId, else by its NodeId attribute.
It holds one element `OpcUaNodeInfo` in the namespace
`https://github.com/hsu-aut/AMLOpcUa/AnnexAExtensions/1.0`, with one child per
addition:

```xml
<SystemUnitClass Name="PumpType" ID="nsu%3Durn%3Atest%3Adocumented%3Bi%3D1000" ...>
  <AdditionalInformation>
    <OpcUaNodeInfo xmlns="https://github.com/hsu-aut/AMLOpcUa/AnnexAExtensions/1.0">
      <Documentation>https://example.org/docs/PumpType</Documentation>
    </OpcUaNodeInfo>
  </AdditionalInformation>
  <Attribute Name="NodeId" ...>
```

Why not an attribute typed from a library of its own: an attribute is model
content in AML. A subclass inherits it, the AML-UA-XSLT rules turn it into a
Variable, and the inverse would have to know to leave it out. An
`AdditionalInformation` is not inherited: Aml.Engine lists it as untyped content
of the element and leaves it out when it makes an instance of a class; the
declarations it copies into the instance keep theirs, as they keep the NodeId
attribute of the declaration. Opc2Aml already carries the model of a library
this way (`OpcUaLibInfo`). The AML-UA-XSLT rules carry every
`AdditionalInformation` as a String Variable of its element, so their export of
an extended document has these Variables in addition and is otherwise the same.

`type-dictionaries` carries what no element stands for: the type dictionaries
of a model (OPC 10000-5, DataTypeSystem), that is the Variables of
DataTypeDictionaryType and DataTypeDescriptionType and what they hold through
HasComponent and HasProperty (NamespaceUri, Deprecated). They lie below the
Types folder, which Annex A leaves out (A.9), so Opc2Aml writes nothing for
them and no element could carry an `OpcUaNodeInfo`. The library of the model
does instead: its AttributeTypeLib, which holds the DataTypes they describe
(another library of the model when it has none), gets one more
`AdditionalInformation` after those it has, with an element `OpcUaModelInfo`
in the same namespace and one child per addition. The child
`TypeDictionaries` holds a fragment of a UANodeSet: the nodes as the NodeSet
file states them, its namespace table and the aliases they use.

```xml
<AttributeTypeLib Name="ATL_http://opcfoundation.org/UA/AdditiveManufacturing/">
  ...
  <AdditionalInformation>
    <OpcUaModelInfo xmlns="https://github.com/hsu-aut/AMLOpcUa/AnnexAExtensions/1.0">
      <TypeDictionaries>
        <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
          <NamespaceUris><Uri>http://opcfoundation.org/UA/AdditiveManufacturing/</Uri>...</NamespaceUris>
          <Aliases>...</Aliases>
          <UAVariable NodeId="ns=1;i=6071" BrowseName="1:RunInfoDataType" ParentNodeId="ns=1;i=6002" DataType="String">...</UAVariable>
          <UAVariable NodeId="ns=1;i=6002" BrowseName="1:TypeDictionary" SymbolicName="TypeDictionary_BinarySchema" DataType="ByteString">...</UAVariable>
          ...
```

`encodings` carries the encodings of a DataType: the Objects Default Binary,
Default XML and Default JSON (DataTypeEncodingType) that a HasEncoding of the
DataType points to, and what they hold through HasComponent and HasProperty.
Annex A keeps no encodings, so the inverse has so far invented two for every
structure, with new NodeIds. Unlike the dictionaries, an encoding belongs to
one node that has an element: its DataType, which Annex A maps to an
AttributeType. So the encodings go into the `OpcUaNodeInfo` of that
AttributeType, as the child `Encodings`, in the same form as the
dictionaries: a fragment of a UANodeSet with the nodes as the file states
them. They travel with the AttributeType when it is copied into another
document, and the inverse finds them where it writes the DataType. An
encoding that no DataType of its model points to has no element to go to and
is left out (five in the corpus, in two PlasticsRubber models).

```xml
<AttributeType Name="Range" ID="..." RefAttributeType="[ATL_http://opcfoundation.org/UA/]/[Structure]">
  <AdditionalInformation>
    <OpcUaNodeInfo xmlns="https://github.com/hsu-aut/AMLOpcUa/AnnexAExtensions/1.0">
      <Documentation>...</Documentation>
      <Encodings>
        <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
          <Aliases>...</Aliases>
          <UAObject NodeId="i=886" BrowseName="Default Binary" SymbolicName="DefaultBinary">...</UAObject>
          ...
```

The inverse writes these nodes after the nodes it reads from AML, with its
own namespace table, and keeps a node it already has as it is. A DataType
with carried encodings points to them by HasEncoding and gets no invented
ones; a structure invents only the Default Binary or Default XML it lacks,
and the values of a structure name its carried Default XML. Invented NodeIds
start above every NodeId an addition switched on carries, so they never take
one of an encoding or a dictionary node (the corpus has encodings at i=105061).
The inverse leaves out a reference to a node of the model that the result
does not have. With `type-dictionaries` alone, that is the HasDescription from
a description to its encoding; with `encodings` alone, the HasDescription
from an encoding to its description; with both, they stay. In the base model
it also leaves out the HasComponent from the folders OPC Binary and XML
Schema. With them the result would not load. Since OPC UA 1.04 the
DataTypeDefinition carries what a dictionary describes, and an encoding is a
node of the serialization, so the measurement counts these nodes as
serialization artefacts (`--extended`).

A value written as a CDATA section between white space (MTConnect writes its
dictionaries so) is copied as one text node with the same value: Aml.Engine
drops text nodes of white space only when it reads the AML, so the white
space, which is part of the value, would be lost.

`value-states` carries the Value of a Variable or VariableType where the AML
cannot tell it from no value. Annex A maps the Value to the AML attribute
Value. Opc2Aml writes that attribute without a value for a node that has none,
and the same for a matrix (Annex A names arrays, `ListOf`, but no matrices)
and a value it cannot write. An empty value (an empty String, ByteString or
LocalizedText, an empty list) it writes as an empty Value element (patch
0025), a LocalizedText without Text as an empty text (patch 0033), which the AML holds; a String or text of white space only it writes the
same way, since it reads it as empty (Aml.Engine, too, drops text of white
space only when it reads the AML). So where the Value attribute of an element
of a node holds none of the node's Value (no text other than white space, no
text below its fields, items or locale, and an empty Value element only where
the file's value has text of white space only), the `OpcUaNodeInfo` of the
element gets the child `Value`: the Value element as the NodeSet file states
it, with `xml:space="preserve"` on the child `Value` when it holds text of white space only, and
the file's namespace table before it when the value names a namespace by index
(a NodeId of a matrix, a QualifiedName). A node without a Value, and an
element whose attribute holds the value, carry nothing.

```xml
<InternalElement Name="EnumDictionaryEntries" ID="nsu%3Dhttp%3A%2F%2Fopcfoundation.org%2FUA%2FPADIM%2F%3Bi%3D1161" ...>
  <AdditionalInformation>
    <OpcUaNodeInfo xmlns="https://github.com/hsu-aut/AMLOpcUa/AnnexAExtensions/1.0">
      <Value>
        <NamespaceUris xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">...</NamespaceUris>
        <Value xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
          <Matrix xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd"><Dimensions>...</Dimensions><Elements>...</Elements></Matrix>
        </Value>
      </Value>
```

The inverse writes the carried Value instead of what it read from the
attribute, with its NodeIds and namespace indexes in its own namespace table.
An empty Value element is an empty value, which the inverse writes back as
without the switch. With the switch on, an attribute without a Value element
and no carried Value mean that the node has no value; the inverse then writes
none, also where it would read the bits of an option set without values as 0. A value of a structure
names the encoding of the original file as its TypeId; the result has that
encoding with `encodings` on, else the value names a node the result does not
have.

`descriptions` carries the Descriptions of a node where the AML does not
hold them. Annex A maps the Description to the LocalizedText attribute
Description, a locale as a sub-attribute of it. Opc2Aml writes none for a
DataType (a child attribute of its AttributeType is a field, and a structure
may have a field named Description) or a ReferenceType, and leaves on the
element of an instance the Description it copied from the class when the node
has none of its own. An empty Description, which it wrote as `(null)`, it
writes empty since patch 0018, so the element holds it. Annex A has no
place for the descriptions of option set bits (A.3.6). So where the
Description an element holds, read with its locales, is not the node's, the
`OpcUaNodeInfo` of the element gets the child `Descriptions`: the node's
Description elements as the NodeSet file states them, with their locales,
none for a node without one; a text of white space only, which the AML never
holds, is always carried. On the AttributeType of a DataType it also holds
a `Field` with the Description elements of each field whose description the
AML does not hold. It is written on the element whose attributes stand for
the node, not on the RoleClass of an interface or the inverse InterfaceClass
of a ReferenceType. An element that holds the node's Descriptions carries
nothing; a locale the AML holds is not carried, and the inverse writes it
back from the AML.

```xml
<AttributeType Name="PumpOptions" ID="nsu%3Durn%3Atest%3Adescriptions%3Bi%3D3002" ...>
  <AdditionalInformation>
    <OpcUaNodeInfo xmlns="https://github.com/hsu-aut/AMLOpcUa/AnnexAExtensions/1.0">
      <Descriptions>
        <Description Locale="en" xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">Options of a pump.</Description>
        <Description Locale="de" xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">Optionen einer Pumpe.</Description>
        <Field Name="Heated"><Description Locale="en" xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">The pump is heated.</Description></Field>
      </Descriptions>
```

The inverse writes the carried Descriptions instead of what it read from the
attribute, and the carried descriptions of fields instead of those it read for
them. With the switch on, a DataType's Description comes from the carrier
only, and an element without one holds the node's: a carrier without
Description elements means the node has none.

The document records which additions it was written with, since the
carriers alone do not tell: with an addition on, an element without a carrier
holds what the addition would carry; off, or in AML another tool wrote, nothing
was carried. The library of each model (where the type dictionaries go) and
each instance hierarchy the converter writes get an element `Extensions` in
`OpcUaModelInfo` with the names of the additions (Opc2Aml patch 0031), written
only when one is on:

```xml
<AttributeTypeLib Name="ATL_urn:test:descriptions">
  ...
  <AdditionalInformation>
    <OpcUaModelInfo xmlns="https://github.com/hsu-aut/AMLOpcUa/AnnexAExtensions/1.0">
      <Extensions>ValueStates Descriptions</Extensions>
    </OpcUaModelInfo>
  </AdditionalInformation>
```

The inverse reads an addition only where the document records it: on a
library of the namespace, or, for a model of instances only, which has no
library (IRDI), on every instance hierarchy of the document. An addition asked
for that the document does not record is read as with the switch off, and the
export adds a note (`uaaml export` prints it on stderr). So
`--annex-a-extension descriptions,value-states` on a plain conversion, or on
AML from another tool, gives the plain result instead of dropping the
Descriptions of AttributeTypes and the Values the AML holds.

The writer is Opc2Aml patches 0026 to 0032 (third_party/Opc2Aml/UPSTREAM.md);
the reader is `AnnexAInverse` (`Recorded` for which additions to read, `Extend` for an element of a node,
`ExtendValue` for the Value of a Variable, `ExtendDescriptions` and
`ExtendFields` for the Descriptions, `ExtendModel` for a model); the names are `AnnexAExtensionNames`. The
conversion cache keeps a conversion with additions apart from the plain one.
Tests: `AnnexAExtensionTests`; `DefaultConversionIdentityTests` holds a default
conversion byte for byte to the one before the additions (commit `59413ee`).

#### Corpus of NodeSets

The same chain over 34 NodeSet files of
[OPCFoundation/UA-Nodeset](https://github.com/OPCFoundation/UA-Nodeset)
(commit `4b79bcf`, 2026-08-18): the models of a checkout of its machinery and
manufacturing folders, the newest version where a model has several, among
them also the GDS, the IRDI dictionary and the Machinery examples. A selection
of convenience, not a systematic one. Every fact of every node of the model
counted; run on AMLOpcUa `980e6b8` (2026-12-01, `78f95f5` with the correction
of patch 0004; the files with their SHA-256,
the command and the report in the dataset of the run). A loss counts for
Annex A where the report says so (the share "lost on the way into AML"), and
the whole loss of Documentation, which Annex A does not carry; the rest for
the inverse. This is the count of the run of 2026-09-19: the models whose
facts did not change keep their figures in both columns. Against `78f95f5`, the
correction of patch 0004 brought back 26 references from instances to types,
19 in Eumabois and 7 in GDS (`HasCondition` and `GeneratesEvent` to alarm and
event types); the report had counted the 7 of GDS for the inverse, although the
patch had dropped them on the way into AML.

| Model | Nodes kept | Facts kept | Lost by Annex A | Lost by the inverse |
|---|---:|---:|---:|---:|
| AMB | 80/92 | 664/804 (83 %) | 139 | 1 |
| AutoID | 185/305 | 1764/2895 (61 %) | 1130 | 1 |
| CommercialKitchenEquipment | 793/797 | 7288/7406 (98 %) | 118 | 0 |
| CranesHoists | 88/89 | 690/748 (92 %) | 48 | 10 |
| Gds | 355/405 | 3243/3766 (86 %) | 522 | 1 |
| Glass.v2 | 110/149 | 1052/1380 (76 %) | 327 | 1 |
| gms | 246/273 | 2152/2410 (89 %) | 255 | 3 |
| IA | 111/122 | 960/1099 (87 %) | 139 | 0 |
| Ijt.Base | 617/782 | 6015/7760 (78 %) | 1708 | 37 |
| Ijt.Tightening | 30/36 | 305/372 (82 %) | 67 | 0 |
| isa95-jobcontrol | 199/258 | 2104/2625 (80 %) | 510 | 11 |
| LADS | 624/650 | 5097/5451 (94 %) | 318 | 36 |
| LaserSystems | 275/287 | 2593/2721 (95 %) | 121 | 7 |
| Machinery | 180/180 | 1747/1772 (99 %) | 25 | 0 |
| Machinery.Examples | 293/514 | 2744/4900 (56 %) | 2143 | 13 |
| Machinery.Energy | 93/112 | 864/956 (90 %) | 92 | 0 |
| Machinery.Jobs | 40/60 | 383/566 (68 %) | 183 | 0 |
| Machinery.ProcessValues | 138/138 | 1266/1280 (99 %) | 9 | 5 |
| Machinery_Result | 77/124 | 732/1212 (60 %) | 453 | 27 |
| MachineTool | 560/589 | 5029/5430 (93 %) | 398 | 3 |
| MachineVision | 718/790 | 7194/7958 (90 %) | 746 | 18 |
| MetalForming | 151/155 | 1298/1368 (95 %) | 57 | 13 |
| PackML | 220/248 | 1988/2265 (88 %) | 277 | 0 |
| IRDI | 271/271 | 1387/1389 (100 %) | 2 | 0 |
| PADIM | 786/788 | 6586/7338 (90 %) | 750 | 2 |
| PlasticsRubber.GeneralTypes | 907/961 | 8652/9255 (93 %) | 589 | 14 |
| PlasticsRubber.IMM2MES | 317/321 | 3214/3300 (97 %) | 77 | 9 |
| Pumps | 9585/9624 | 92021/92552 (99 %) | 524 | 7 |
| Robotics | 461/531 | 3787/4457 (85 %) | 667 | 3 |
| Scales | 1244/1348 | 11434/12533 (91 %) | 1062 | 37 |
| TMC | 9272/9376 | 87783/89068 (99 %) | 1088 | 197 |
| Weihenstephan | 59/59 | 423/440 (96 %) | 17 | 0 |
| Woodworking | 1802/1816 | 16759/16954 (99 %) | 195 | 0 |
| Eumabois | 212/212 | 2044/2044 (100 %) | 0 | 0 |
| **All 34** | 31099/32462 | 291262/306474 (95.0 %) | 14756 | 456 (0.15 %) |

Four of them first stopped inside Opc2Aml, which patches 0005 to 0008 fix
(see [UPSTREAM.md](../third_party/Opc2Aml/UPSTREAM.md)): a structure that
contains itself (Glass v2, a stack overflow that would end the editor), a
reference to a dictionary entry no model defines (MetalForming, MachineVision),
and a symmetric reference type (MachineVision). The inverse needed DisplayNames
that differ from the BrowseName, locales of texts, NodeId values, nodes held by
two parents, the "ThreeD" XML names of the base model's 3D types, models with
instances only (IRDI), and an index of interfaces for models with tens of
thousands of links (TMC, Pumps).

Still open, losses of the inverse above ten in one criterion of a model:
MethodDeclarationId in TMC (96), ParentNodeId in TMC (58), Scales (36),
Machinery Result (20), Ijt.Base (15) and Machinery.Examples (12), references
in LADS (30), values in TMC (23), MachineVision (17) and
PlasticsRubber.GeneralTypes (11), DisplayName in MetalForming (13). Against the run of 2026-09-19 (`f5d3f61`, 290 851 facts,
94.9 %), LaserSystems, Machinery, both PlasticsRubber models and Pumps keep
more since the fixes of the import and export audits.

The run takes about half an hour the first time and under a minute from the
conversion cache:

```bash
uaaml roundtrip <NodeSets> --search <their folders> --inverse -o corpus.md
```

### Chain B: AML to NodeSet to AML

| Document | Complete | Findings |
|---|---|---|
| 0 to 11 and 13 of AML-UA-XSLT | yes | InternalElements, their classes and attributes, class names, IDs and base classes arrive |
| 12_MirrorObject | no, stops at the Annex A import | the rules give a mirror object no HasTypeDefinition; Opc2Aml requires one |
| VDI3682_Lib_v0.1 | yes | 39/39 elements, 22/22 classes with IDs; 9/22 keep their kind |
| ISO_PT_DomainLibrary_v0.3 | no, stops at the Annex A import | requires the models of the object reference and OMG DD attribute type libraries, which have no NodeSet yet |

Across all documents:

- Every RoleClass, InterfaceClass and AttributeType comes back as a
  SystemUnitClass (0/5 in `6_RCL`, 0/5 in `7_ICL`, 0/22 in
  `1_AMLBaseLibraries`, 13 of 22 in the VDI 3682 library). Annex A knows OPC UA
  types only, and every type becomes a SystemUnitClass; the kind survives only
  in the library name (`SUC_http://opcfoundation.org/UA/AML/RoleClassLib1`).
- Units were lost (0/1 in `5_SUC`, `6_RCL`, `7_ICL`; 0/5 in `13_Facet`),
  because the XSLT drops `Attribute/@Unit`. Since D15 the export writes a
  `Unit` property, and all units are recoverable (1/1 and 5/5). They come
  back as a child element `Unit` whose value is the unit, not as the CAEX
  `Unit` of the attribute: Annex A turns every property into an element.
- InstanceHierarchies come back as an element below `OPC UA Instance
  Hierarchy`, not as hierarchies of their own.

Not measured yet: ExternalInterfaces and InternalLinks of instances, role
requirements, and SupportedRoleClasses.

## Defects found by the round trip

| Where | Defect | Fix |
|---|---|---|
| Opc2Aml | Endless recursion when ordering the model information of the exported NodeSet | Patch 0003 |
| Opc2Aml | ObjectTypes below Objects counted as instances | Patch 0004 |
| Export | D13: CAEX 3.0 bracket paths not resolved | [export](export.md) |
| Export | D14: models of imported AML libraries not required | [export](export.md), `Opc.Ua.AMLStandardLibraries.NodeSet2.xml` |
| Export and AML-UA-XSLT | D15: units dropped | [export](export.md) |
| NodeSetComparer | MethodDeclarationId and NodeIds inside values compared as text, with namespace indexes | resolved by namespace URI; an encoding in a TypeId compares as the DataType it encodes |
| AML-UA-XSLT | Mirror objects without HasTypeDefinition | open, question for the working group |

Chain B needs two NodeSets that the working group does not publish as files:
the AML base types (taken from the AML-UA-XSLT unit tests) and the AutomationML
standard libraries (generated by our export). Both are bundled, see
[nodesets/README.md](../nodesets/README.md).
