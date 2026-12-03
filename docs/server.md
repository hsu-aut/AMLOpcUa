# Running servers

## Addressing a node from AML

Three conventions point from an AML document to a node of a running server.
`OpcUaAml.Addressing` reads and writes all three and converts between them
through one record, `UaNodeAddress` (namespace URI, identifier type,
identifier, optional server URI). Namespace indexes are never stored: they are
only valid for one session.

| Convention | Where | Form |
|---|---|---|
| OPC 10000-83 Annex A | attribute `NodeId` of an element | `RootNodeId` (`NamespaceUri` and one of `NumericId`, `StringId`, `GuidId`, `OpaqueId`), optionally `ServerInstanceUri` |
| MTP, VDI/VDE/NAMUR 2658 | ExternalInterface of class `OPCUAItem` | `Identifier` (its AttributeDataType gives the identifier type: `xs:string`, `xs:ID` for GUID, `xs:base64Binary`, `xs:int`), `Namespace` (URI), `Access` |
| AutomationML BPR 007 DataVariable | attribute with RefSemantic `aml-dataSourceType:OPCUA` | `NodeId` as `ns=<index>;…` and `RefDataSource` (ID of the element with role OPCUA-Server, whose `NameSpaceTable` resolves the index) |

The server element of a DataVariable may also carry the descriptions of DIN
SPEC 16592 clause 6: `SecurityPolicy`, `MessageSecurityMode`,
`TransportProfileURI` and `UserToken` are read into `DataSource`, and
`ToConnectOptions()` asks for a secured endpoint unless the mode or the policy
say None. Credentials are never taken from a document.

The older binding of Kühnert, Schleipen et al. (2016), a sub-attribute
`aml-opcua-variable` with `ServerAddress` and `VariableNodeId`, is read by
`LegacyOpcUaVariable` and filled by a snapshot; its namespace index belongs to
that server and is resolved through the connected server's table. It is never
written.

Annex A NodeIds that address a node indirectly are resolved by the connected
server when values are read or kept live: a `RootNodeId` with a `BrowsePath`
through TranslateBrowsePathsToNodeIds (a missing reference type means
HierarchicalReferences), an `Alias` through the `FindAlias` method of the
server's `Aliases` object (OPC 10000-17). A path or alias the server does not
know, or one that names several nodes, is reported for that element.

Checked against real files: all 268 OPCUAItems of the ZVEI stirred reactor MTP
(Siemens TIA), all 174 of the WAGO MTP from p2o-lab/MTPPy, and the DataVariable
example of the AutomationML e.V. (these files are not part of the repository).

The export turns a DataVariable into an `AMLOpcUaConnectionType` variable of
the AML base types, so the exported NodeSet still names the node and the
server it was bound to ([export](export.md), D16).

## Client

`UaClient` wraps the OPC Foundation .NET Standard stack:

- **Connect** to an endpoint, anonymous or with user name and password. The
  client creates its own certificate under `%LOCALAPPDATA%\AMLOpcUa\pki`.
  On the command line `--user <name>` logs in; the password comes from the
  environment variable `AMLOPCUA_PASSWORD` or is asked for without echo,
  never from the command line, where the process list and the shell history
  would show it.
  - With security on (the default of the plugin and of `uaaml`), only a
    secured endpoint (Sign or SignAndEncrypt) is taken; a server that offers
    none is refused rather than used unsecured. `uaaml --insecure` and the
    unticked "Secure" box allow the unsecured endpoint.
  - A user name is never sent over an unsecured connection: its password
    would travel in clear text.
  - An unknown server certificate is refused; the exception carries the
    certificate (subject, issuer, validity, SHA-256 fingerprint). The plugin
    shows it and asks; trusted, exactly that certificate goes to
    `pki\trusted\certs` (`UaClient.TrustServer`), so every later connection
    checks it again and a server that shows another one is asked about anew.
    `uaaml --accept` trusts an unknown certificate for one run, and not
    for the servers a document names (`snapshot` without an endpoint).
- Not connected, the address space shows how to begin: an endpoint, or this
  document served and connected to.
- **Keep-alive**: every 5 s the session asks the server; `Reachable` and
  `ReachableChanged` say within seconds when it no longer answers. The plugin
  then shows "Connection lost" and says to connect again.
- **Browse** along hierarchical references (Objects folder by default).
- **Read** values, several in one request; a node that does not exist is a bad
  result, not an exception. On the command line, `uaaml read <endpoint>
  <node>...` prints them: a good value with its type, an uncertain one as a
  value too, marked `uncertain (<status>, source <time>)`, a bad one as its
  status. A node is a NodeId, or a path of BrowseNames from
  the Objects folder when it starts with a slash
  (`/MPS500/ST30_Processing/ParameterSet/Ready`), because nobody knows a
  server's NodeIds by heart. A step matches the name of a child's BrowseName,
  without its namespace, or its DisplayName; where several children match,
  the first one the server lists is taken (`UaClient.ResolveAsync`). A step
  written with the namespace index of its BrowseName (`/2:Plant/2:Pump1`)
  matches that BrowseName only, for children that share a name. A NodeId is
  never split on its slashes.
- **Watch (view only)** values through a subscription (`WatchAsync`); the plugin shows
  them in a live list under the address space. That list is for looking; to
  keep the document itself current, see "Keep document values live" below.
  A node the server refuses to watch (it does not have it, BadNodeIdUnknown)
  is reported once as a bad result with the server's status, instead of
  staying silent. On the command line `uaaml watch <endpoint> <node>...`
  prints each change with its time until Ctrl+C (or `--for <seconds>`); a
  connection lost, each attempt, the restore (or a refusal: another server,
  another certificate) are said on the error stream, so the values stay on
  their own. A connection not restored ends the watch at once with exit code 1.

## The server's types

A mirrored element gets its UA type as class only when the document holds the
library of that type. **Types of the server** (`ServerNodeSets`, on the command
line `uaaml nodeset`) takes the NodeSet of a namespace from the server itself,
so the libraries come from the same Annex A import as a NodeSet file:

1. If the server publishes the NodeSet as the `NamespaceFile` of the
   namespace's metadata (`Server/Namespaces`, OPC 10000-5 6.3.13), that file
   is read (FileType Open, Read, Close) and taken unchanged, if it is a
   NodeSet of that model alone and at most 64 MB. A file that declares further
   models is not taken: in the plugin's catalog it could stand in for them,
   for example a forged newer DI, in later imports.
2. Otherwise the NodeSet is rebuilt by browsing: the namespace's types, found
   along HasSubtype from the roots of the four type hierarchies in every
   namespace, what they hold along hierarchical references (instance
   declarations of any depth) and their DataTypeEncodings. With "Include the
   namespace's objects" (`--instances`) also what the Objects folder leads to,
   for the modeler or a file: an import takes the types only.
   The stack's NodeSet2 export writes attributes and references; values,
   DataType definitions (structures, unions, enumerations, OptionSets),
   ParentNodeId and MethodDeclarationId are read or derived here, because the
   export leaves them out. Each reference appears once where NodeSets usually
   put it (HasSubtype at the subtype, HasEncoding at the encoding).
3. A model the NodeSet requires that neither the NodeSet folders nor the
   bundled NodeSets provide is fetched from the server the same way.

The files go to `%LOCALAPPDATA%\AMLOpcUa\server-nodesets\<server>`. The
dialog offers to import the types into the document, to open the NodeSet in
the modeler, or to save it.

A rebuilt NodeSet lacks what a server does not expose: Documentation links,
Category, SymbolicName, the deprecated type dictionaries (OPC 10000-5 D) and
nodes that no reference leads to. DI, for instance, defines nine objects that
only name well-known FunctionalGroups and hang below nothing. Checked with DI
served from its NodeSet: apart from these, the rebuilt NodeSet equals the
original, and its import gives the same AML libraries as the import of the
file (`ServerNodeSetTests`).

## Into the document

- **Take into document** (`AddressSpaceMirror`): the checked parts (see
  above), or with nothing checked the selected node and the nodes below it (up
  to a depth, at most 2000 nodes by default, the "at most" field or `--max-nodes`), become InternalElements.
  Each carries its Annex A NodeId including the server's ApplicationUri, and
  its UA type as RefBaseSystemUnitPath when the document holds the type's
  library (matched by the NodeId every generated class carries). Variables get
  a `Value` attribute with the current value (`ValueFormatting.ToAml`) and,
  when it has no data type yet, the XML Schema type of the value's built-in
  type (`ValueSnapshot.XsdType`): LocalizedText and QualifiedName become
  `xs:string` with their text or name only, an enumeration arrives as Int32
  and becomes `xs:int`, an array is written space separated without a data
  type (its text is no value of its elements' type), a NodeId with its
  namespace URI (`nsu=…;i=…`, since a namespace index holds for one session
  only), and a structure (ExtensionObject) or Guid as the stack's text of it,
  without a data type.
  When the document already models a node, that is an element with the same
  NodeId (the planned object), the mirrored element becomes an aspect of it,
  an element that describes the same object from another view and names it as
  its base: a `refBaseObj` of the AutomationML object reference attribute
  types (Drath, Nabizada, 1.1.1-beta) holds the planned element's ID. The
  planned model is not changed, the library is added to the document if
  missing. A planned element has a NodeId from **Bind to element**, from an
  instance the modeler's Apply took from its NodeSet, or from a script
  (`examples/mps500/plan.py`); **New instance** gives none. Planned
  elements are searched in a chosen InstanceHierarchy (`--plan` on the
  command line), or in the whole document outside the target, leaving out
  elements that are aspects themselves. A node claimed by several planned
  elements is not linked, and a type that differs between server and plan is
  reported; both appear as notes. `--no-link` turns linking off.
- **Bind to element**: writes the selected node's NodeId attribute onto an
  element of your choice; the editor then selects that element.
- **Bind model** (`OpcUaAml.Binding`): `ServerVariables.CollectAsync` reads the
  variables below a start node (the Objects folder unless given; the server's
  own nodes, methods and the properties that describe a variable left out),
  `ModelBinder.Signals` takes the values of a model (elements without
  elements below them, and elements with a `Value`), `ModelBinder.Propose`
  matches them by the words of both paths, and `ModelBinder.Apply` writes the
  NodeIds of the proposals kept.
- **Write value** and **Call method** (`UaClient.WriteValueAsync`,
  `CallAsync`): the variable's DataType, ValueRank and AccessLevel, or the
  method's InputArguments and OutputArguments, are read first;
  `ValueEntry.Parse` makes the typed text a value of the built-in type (the
  supertype chain of the DataType through the session's type tree), and a
  text that is none throws `ValueEntryException` with the problem, for a
  message in the user's language. A variable without CurrentWrite in its
  AccessLevel and UserAccessLevel is not written (`BadNotWritable`).
- **Read values into document** (`ValueSnapshot`): every element with a NodeId and a
  `Value` attribute, and every BPR DataVariable, gets the current value.
  The parent attribute of an `aml-opcua-variable` binding gets its value too.
  Bindings to another server (a different ServerInstanceUri or data source
  endpoint) are skipped; a NodeId without ServerInstanceUri, as in a copy
  without server addresses, is read from the connected server. Bindings made
  against one server therefore move to another only through such a copy, and
  only where the other server has the same namespace URI and identifier;
  otherwise each element is bound again. On the command line,
  `uaaml snapshot <doc.aml>` without an endpoint connects to every server the document names as a data
  source, with the security its description asks for; one it describes as
  unsecured only with `--insecure`, as an endpoint given on the command line. Nothing is subscribed; the document records one
  point in time.
- **Write model values to the plant** (`ModelValues`): the same bindings in
  the other direction. `CompareAsync` reads each variable's value, DataType,
  ValueRank, AccessLevel and path, and gives a row per bound value: `Differs`,
  `Same` (both texts through `ValueEntry` as the variable's type, so `1200`
  and `1200.0` match), `ReadOnly`, `NoModelValue`, `NotAValue` (with the
  `ValueEntryException`), `Unreadable` (with the server's status) or
  `Conflict` (elements bound to one variable with different values).
  `WriteAsync` writes the rows' model texts with `WriteValueAsync`, a variable
  that rows share with the same text once. A NodeSet server of this build
  stops moving a simulated variable once a client wrote it: it is a parameter
  then and stays as written, until the server starts again.
- **History** (`UaClient.KeepsHistoryAsync`, `ReadHistoryAsync`): HistoryRead
  in AccessLevel and UserAccessLevel says whether a history can be read;
  raw values (ReadRawModifiedDetails) are read between two times, the newest
  first when the start is the later, page by page by continuation point, at
  most 10 000; a continuation point left at the limit is released. A server
  that refuses gives its status (`BadHistoryOperationUnsupported`). The
  NodeSet server of this build keeps a history of its simulated values
  (`HistoryEvery`, `HistoryKeep`) and of every value written.
- **Keep document values live** (`LiveValues`): the same bindings, subscribed. Every
  change the server reports is written into the document (on the editor's UI
  thread, one monitored item per node however many elements are bound to it)
  until the button is pressed again, the client disconnects or the document
  is closed. The document is not saved; Ctrl+S keeps the last values.
  Bindings whose node the server refuses are not counted as followed
  (`Count`); they are counted in `NotOnServer` and named in `Problems`.

## Selecting what to mirror

A mirror follows Annex A, so every variable and property is an element of its
own; a DI device alone gives 50 to 100 elements. What goes into the document
is therefore chosen (`MirrorSelection`, `MirrorPlan`):

- **Check boxes** in the address tree mark parts; right click says how much:
  the node only, with its children, or with everything below it (down to the
  depth given, 0 for no limit but the node limit, 2000 unless set otherwise).
- **Filters** apply to the tree and to what is taken: leave out properties,
  objects only, show or hide the Server object (hidden by default),
  namespaces to take (nodes of other namespaces are left out with what they
  hold).
- **Instances of a type** below a node: the server's ObjectTypes and
  VariableTypes are listed, the instances found (with subtypes, not searched
  below a match) are shown with check boxes; unchecked ones are left out.
- **Views** of the server appear as a further root of the tree; a View is
  browsed with its own references.
- **Leave out** takes a node out of checked parts.
- **Count nodes** gives the number of elements before anything is written.
  While a selection is read (counting or taking), the status line shows how
  many nodes were found so far, of at most how many (`MirrorOptions.Progress`).
  Depth, node limit and port outside their range are marked red in their
  field and named when a command needs them, not replaced silently.

Each part keeps the way to it: below an element for the server (with
`ServerUri` and `EndpointUrl`), the nodes from the Objects or Views folder
down to the part become elements with their NodeId, the part itself gets its
content. The selection is kept as attribute `MirrorSelection` of that server
element; **Load kept selection** takes it back into the tree.

When the hierarchy already holds a mirror of the server, the plugin asks:
update it (found by NodeId: types and values read again, new nodes added)
or mirror into a new hierarchy. Elements whose node the server no longer
holds are reported, and as chosen in that dialog kept, marked with the
attribute `NotOnServer` (the mark goes when the node is back) or removed.
The result names them (`Vanished`) and holds them (`VanishedElements`): what
this run found gone, not elements an earlier run of another selection marked,
so removing them afterwards removes exactly these. On the command line `uaaml mirror` updates (`--vanished
report|mark|remove`), `--copy` mirrors anew, `--preview` counts, and without nodes the kept selection is
mirrored again. Elements of a mirrored selection never count as planned
elements for the refBaseObj link, so a second copy does not link to the first.

## The document as a server

**Serve** in the band "This document as a server" (`AmlServerHost`) starts an OPC UA server whose
address space is the document's instance hierarchies, so clients can be tested
against the engineering model before the plant exists. Each instance
hierarchy becomes a folder under Objects. An element whose class is a UA
VariableType becomes a Variable, one whose class is a UA ObjectType an
Object; an element without a UA class becomes a Variable when it carries a
`Value`, with children or without, an Object otherwise. Every Variable is a
`BaseDataVariableType` and every Object a `BaseObjectType`, held by
HasComponent, properties included, unless `AmlServerOptions.WithTypes` is set:
then an element whose class is a UA type gets that type (the class's Annex A
NodeId) as its TypeDefinition. `AmlAddressSpace.TypeModels` collects the
models of those types; `NodeSetServerHost.ResolveModels` finds their NodeSets,
required models first, from the bundled ones and `AmlServerOptions.Folders`,
and a second node manager (`PlantNodeManager` with `typesOnly`) loads only
what belongs to types: each node of the flat import whose topmost parent (by
ParentNodeId, or else an inverse HasComponent, HasProperty, HasOrderedComponent
or HasAddIn) is a type, an encoding, a dictionary or namespace metadata. The
instances a model declares (DI's DeviceSet) stay out. A model none of the
folders holds is in `AmlServerHost.MissingTypes`; instances of its types are
served with the base types. Elements with an Annex A NodeId keep it
(the namespace is registered), the others get a string NodeId from their path
in `urn:amlopcua:document`. Two elements with the same NodeId (a planned
element and its mirrored aspect, copied instances): the first in document
order keeps it, each further one gets the string NodeId `<identifier>#2`,
`#3` in the same namespace (`AmlAddressSpace.Unique`). Values come from the
`Value` attributes, typed by their AttributeDataType. A `Value` with a CAEX
`Unit` gives its variable the property `EngineeringUnits` (EUInformation, OPC
10000-8): the unit is looked up in the OPC Foundation's UNECE table
(`EngineeringUnit.From`) by its symbol (`°C`, `mm`; case matters), a plain-text
spelling (`1/min`, `rpm`, `m2`, `Nm`), its common code (`CEL`) or its name
(`degree Celsius`); any other text is served as it is, with UnitId -1 and no
namespace. `UaClient.ReadEngineeringUnitsAsync` reads it back from any server,
for a list of variables in two requests (TranslateBrowsePaths to
`HasProperty EngineeringUnits`, then Read). `ValueSnapshot`, `LiveValues` (once,
at the start) and the mirror write it as the CAEX Unit of a `Value` that has
none (`ValueSnapshot.FillUnitsAsync`); a server that cannot say leaves the
values read and the units as they were.
The nodes are those of the document at start; their
values follow it: a change in the document reaches the served nodes after a
short quiet time, and subscribed clients see it (`FollowDocument`,
`RefreshValues`). Added or removed elements need a restart; the plugin says
so once. `AmlServerTests` serves a document and
mirrors it back: structure and values survive.

With **simulate values** (`AmlServerOptions.Simulate`, `uaaml serve
--simulate`) the served values move as a running plant's would: every half
second each number swings on a slow sine (30 s) around the document's value,
by a fifth of it (by 10 around zero), each variable in its own phase; counters
(whole numbers whose name ends in Count or Produced) count up from it by one
about every five seconds; booleans toggle every five seconds; texts and dates
stay. The document keeps its
values; a number edited there becomes the new middle, an edited text or date
(a Manufacturer, say) is served at once. Clients, and the plugin's own live values,
then have something to follow.

Values are written as AML holds them: invariant culture, XML Schema lexical
forms, arrays separated by spaces. A value its type cannot hold (3000000000
as `xs:int`, or "3,5" with a decimal comma as `xs:double`, which is not 35)
is served as text.

By default the server is for this computer only: it listens on 127.0.0.1,
under a certificate made for the address it is served at (one made for
another address, such as the computer's name, is replaced at start, and
clients that trusted it ask again),
offers the unsecured endpoint besides the secured ones and admits every
client, which is what testing a client on the same computer needs. Only
programs on this computer reach it; they could read the document file
anyway.

"to the network" (`AmlServerOptions.Network`, `uaaml serve --network`)
offers it to other computers: it listens on every address under the
computer's name, offers secured endpoints only (Basic256Sha256 and newer, Sign
and SignAndEncrypt) and admits only clients whose certificate is trusted. A
client it refuses lands among `RejectedClients`; **Clients…** in the plugin
(`uaaml clients --trust <thumbprint>`) trusts it from its next connection on,
and takes the trust back. The choice is not kept: every editor session starts
with the server for this computer only. The server stops when its document is
closed or another is opened. Nothing is writable and no method is offered;
anonymous sessions stay allowed, so on the network the client certificate is
the whole access control.

The ApplicationUris of this build's servers name no computer
(`urn:AMLOpcUa:DocumentServer`, `urn:AMLOpcUa:NodeSetServer`,
`OwnApplicationUris`), so a document mirrored from one of them on one
computer names the same server on the next: prepared in the office, shown on
the booth laptop. Up to 0.2.0 the computer's name was part of them
(`urn:OFFICE-PC:AMLOpcUa:DocumentServer`); such a URI in a document still
names the same server (`OwnApplicationUris.Same`), when a mirror is updated
and for snapshots and live values. A server certificate made for the old
URI is made anew at start, and clients that trusted it are asked again. The
client keeps the certificate it has, with the ApplicationUri it names, so
servers that trust exactly that certificate go on doing so; a certificate
it has to make anew names `urn:AMLOpcUa:Client`. Under 0.2.0 a client
certificate made on another computer (the folder copied, the computer
renamed) failed every connection, because its ApplicationUri named the other
computer; now it is used as it is, and one the stack refuses is made anew.

The stack makes these certificates for twelve months and never renews them.
A server's or the client's own certificate that expires within 30 days is
made anew when the server starts or the client connects; peers that trusted
the old one are asked again.

### Alarms of the document

An element that is an instance of ExclusiveLevelAlarmType (with HighLimit or
LowLimit) or OffNormalAlarmType from the UA base library is served as an
alarm, with the stack's condition state (`ExclusiveLevelAlarmState`,
`OffNormalAlarmState`) instead of its children: the state machine, Acknowledge
and ConditionRefresh are the stack's. Its InputNode names the value it watches
(by `refNode`, else by NodeId), its NormalState the property NormalValue.
The object above the value is the event source and has HasCondition to the
alarm; the alarm hangs below it (HasComponent), which is where Create alarm…
puts its element (an element moved elsewhere is served there all the same), and the
events go up the hierarchy to its topmost folder, the root notifier below the
Server object (HasNotifier along the way). One root notifier per path: two
on one path would send each event twice.

Every change of the value is evaluated: the simulation and edits of the
document that reach the server. A limit alarm is active while the value is
above (HighLimit) or below (LowLimit) its limit, a state alarm while the value
is not its normal value. A value that is no number, or no boolean, leaves the
alarm as it is. Becoming active makes it unacknowledged; Retain holds while it
is active or not acknowledged. Acknowledge needs the EventId of the newest
event of the alarm; an older one is refused with BadEventIdUnknown. Clients
cannot write; only the server's own values move its alarms. Like new or
removed elements, changes of an alarm's limit, severity or text, and a value
removed from the document, take effect at the next start; until then a
removed value keeps its last value, or its simulation.

With simulation, the values an alarm watches move slower (`SimulationPace.Watched`,
a wave of 120 s, a change every 60 s instead of 30 s and 5 s), so an alarm
stays long enough to be read and acknowledged. An alarm element of another
class (DiscreteAlarmType and others), or one without a usable value or limit,
is served as before, as an object with its children; `SkippedAlarms` and the
plugin's log say why.

## A NodeSet as a server

Where the document server serves the structure of a document, **`uaaml serve
--nodeset <file>`** (`NodeSetServerHost`) serves a NodeSet with its types, so
a client sees what a real server of that model would show: typed objects,
state machines, DataTypes, the namespace metadata. It is the plant that does
not exist yet, or a companion specification to try a client against.

- The models the NodeSet requires are loaded first, from the folders given
  (`--search`) and from the NodeSets that ship with this build. The base model
  is the server's own address space and is never loaded again.
- Each model is offered as the **NamespaceFile** of its namespace metadata
  (OPC 10000-5 6.3.13), so "Types of the server" takes the file itself instead
  of rebuilding it by browsing. A NodeSet that brings the metadata of its own
  namespace (DI does) gets the file there; for the others the server creates
  the metadata, with the version and publication date the model declares.
  `--no-publish` leaves the file out, and the client rebuilds the NodeSet by
  browsing, which is the other way of that dialog.
- It listens on 4840, the port OPC UA is registered for, because it stands in
  for a real server of that model; the document server keeps 48400, so both
  can run at once. `--port` says otherwise. A port another program holds
  (another OPC UA server, a second `uaaml serve`, the editor serving a
  document) is refused in a sentence that names it (`PortInUseException`),
  for both servers.
- `--simulate` moves the values as the document server does, and `--network`
  and the security work the same way. The NodeSet server keeps its
  certificates and trust lists apart (`pki-nodeset-server`); `uaaml clients
  --nodeset` lists, trusts and distrusts its clients.

`examples/mps500` holds such a plant: the MPS 500 learning factory on DI, with
stations, modules, devices and a state machine per station. Its README walks
through serving it, taking its model into a document and mirroring the running
instances.

### Alarms of the practice plant

`NodeSetServerOptions.Alarms` raises alarms on variables of the served
NodeSets; the plugin gives the practice plant the four of
`PracticePlantAlarms` (MPS500 `ns=1;i=1167`, `i=1066`, `i=1190`, `i=1219`). They
hang off the object above their variable by HasCondition only, with NodeIds
`Alarms/<name>` in the model's namespace, so the model's hierarchy stays as its
NodeSet has it, and each such object is a root notifier. The NodeSet file is
not changed.

### Behave like a PLC

A client that works against the plain practice plant may still fail on a real
controller: it opens too many sessions or monitored items, does not follow
continuation points, cannot decode a structure, or takes a Bad value for a
good one. **`uaaml serve --nodeset <file> --like s7`**
(`NodeSetServerOptions.Like = PlcProfile.S7`) makes the practice plant behave
as a small Siemens S7-1500 does, so that shows on a desk. Without `--like`
nothing changes; the plugin's practice plant never uses it.

The limits are those of a small S7-1500 (CPU 1511, 1513), the lower figure
where Siemens' depend on CPU and firmware; a client that keeps within them
keeps within every S7-1500. `--limit <name>=<n>` changes one
(`PlcLimits.With`), as `--limit MaxSessions=3`.

| Limit | `--like s7` | Kept by | Beyond it |
|---|---|---|---|
| `MaxSessions` | 10 | stack | CreateSession: BadTooManySessions |
| `MaxSubscriptionsPerSession` | 10 | this build | CreateSubscription: BadTooManySubscriptions |
| `MaxMonitoredItems` (whole server) | 1000 | this build | each item beyond: BadTooManyMonitoredItems, the others are created |
| `MaxBrowseContinuationPoints` (per session) | 5 | stack | a sixth drops the oldest, which is then BadContinuationPointInvalid |
| `MaxReferencesPerNode` | 1000 | this build | Browse returns that many and a continuation point, whatever the client asks |
| `MaxNodesPerRead` / `Write` | 1000 / 1000 | stack | the request: BadTooManyOperations |
| `MaxNodesPerBrowse` / `TranslateBrowsePathsToNodeIds` | 500 / 500 | stack | the request: BadTooManyOperations |
| `MaxNodesPerRegisterNodes` | 1000 | stack | the request: BadTooManyOperations |
| `MaxMonitoredItemsPerCall` | 500 | stack | the request: BadTooManyOperations |
| `MaxNodesPerMethodCall` | 100 | stack | the request: BadTooManyOperations |
| `MaxMessageSize` | 1 MiB | stack | a larger response: BadResponseTooLarge |

The OperationLimits, `MaxBrowseContinuationPoints`, `MaxSessions`,
`MaxSubscriptionsPerSession` and `MaxMonitoredItems` are advertised under
Server/ServerCapabilities. The stack's client reads the OperationLimits when it
connects and splits its requests by them; a request that ignores them is
refused whole.

The profile adds the PLC's data blocks in the namespace
`http://hsu-hh.de/UA/AMLOpcUa/PlcLike/`: below Objects/PLC_1/DataBlocksGlobal
one block per station of the model (objects named ST10…, else one
`DB_Station1`) with `Status`, of the UDT `StationStatus` (Running, Mode,
CycleCount, CycleTime, Message, LastCycleEnd), and `LastCycleEnd`, of the S7
date and time `DTL` (YEAR to NANOSECOND). NodeIds as an S7 writes them:
`"DB_ST10"."Status"`, the types `DT_"DTL"`, their encodings `TE_"DTL"`. Both
types are subtypes of Structure with a DataTypeDefinition and a binary
encoding, so a client with a complex type system (the stack's
`Opc.Ua.Client.ComplexTypes`, which AMLOpcUa loads when the first structure
arrives) decodes them; AMLOpcUa shows them field by field,
`{"Running":true,"Mode":1,…}`. With `--simulate` each station
ends a cycle every five seconds. `--sensor-faults` (with `--simulate`) breaks
one moving value after another every two minutes for 15 seconds
(BadSensorFailure).

`--application-uri <uri>` takes a PLC's own ApplicationUri instead of
`urn:AMLOpcUa:…`; two plants on two ports may then have the same one, as two
PLCs of one project do that nobody renamed. AMLOpcUa connects both and gives
the bindings naming that ApplicationUri to the one connected first, saying so.
A plant started again on the same port with the same `pki` folder keeps its
certificate.

**Control file.** `--control <file>` follows a file while the plant serves;
each line appended is done, its result printed:

| Line | Does |
|---|---|
| `status <node> <status>` | the variable reports this status until another is set: `bad-sensor` (BadSensorFailure), `bad-device`, `bad-comm`, `bad-config`, `bad-out-of-service`, `uncertain-last` (UncertainLastUsableValue), `uncertain-eu` (UncertainEngineeringUnitsExceeded), `uncertain-sensor`, a name as `BadSensorFailure`, a number as `0x808D0000`, or `good`. A Bad value and the last usable one stay where they were, others move on. |
| `namespace <uri> [<variable>]` | adds the namespace while the plant runs, with a Double variable in it below Objects (an online change): the server's NamespaceArray has it at once, a client's table when it reads it again (AMLOpcUa does when a binding names a namespace it lacks) |
| `quit` | stops serving |

Lines starting with `#` are skipped, so are the lines already in the file when
the plant starts (a `quit` left from the last run would stop it at once).

```powershell
uaaml serve --nodeset examples\mps500\MPS500.NodeSet2.xml --simulate --like s7 --control plant.ctl
# in a second window: the drill spindle's sensor breaks, then works again
Add-Content plant.ctl 'status nsu=http://hsu-hh.de/UA/MPS500/;i=1167 bad-sensor'
Add-Content plant.ctl 'status nsu=http://hsu-hh.de/UA/MPS500/;i=1167 good'
```

Tests call the same through `NodeSetServerHost.SetStatus`, `AddNamespace` and
`Control`. A test may give the plant a certificate of its own
(`NodeSetServerOptions.Certificate`, internal): expired, made for another host,
or signed by a CA, to see what a client says about it.

**Cutting the line.** The tests take `TcpRelay` (in `dotnet/TestSupport`,
linked into both test projects, never shipped) between client and plant:
`Cut()` stops forwarding silently, as a dead Wi-Fi does (the sockets stay
open, a read times out, what was sent comes through after `Restore()`;
`Cut(TimeSpan)` restores itself), `Drop()` closes every connection with a
reset and refuses new ones until `Restore()`.

## Passing a document on

A mirrored document says where its servers are: the server element carries
`EndpointUrl` and `ServerUri`, every NodeId below it a `ServerInstanceUri`
(which usually holds the host name; not for this build's own servers since
0.3.0), and a server element after BPR 007 or
DIN SPEC 16592 `EndpointURL` and `DiscoveryURL`. **Copy without server addresses…**
(Server tab, band "This document as a server") and `uaaml strip-addresses <doc> [-o <out>]` write a copy without
them; the open document stays as it is. What a node is known by (NamespaceUri
and identifier), links to planned elements and how a server is secured stay,
and so do the libraries, whose NodeId type declares `ServerInstanceUri`
without a value. No credentials are ever written into a document.

A host name can also sit in a mirrored value or a description. The command
lists the hosts it found and every place in the instance hierarchies where one
still appears; the plugin writes them to its log. Measured on the MPS 500
demo: a mirror of 178 nodes carried the host name 179 times, the copy none.

## Robustness

A server is not trusted to behave. Browsing stops after 100000 references of
one node, the type browse (`TypesAsync`) keeps a set of visited types and a
limit of 50000 against HasSubtype running in a circle, a published NodeSet
file is read up to 64 MB and parsed without DTDs (`SafeXml`), and references
into namespaces the server's own table lacks are left out. Mirroring and
reading values write the document between awaits; those awaits resume on the
caller's context, so in the plugin every write happens on the UI thread, as
Aml.Engine and the editor's tree need (`MirrorSelectionTests` checks it with
a thread of its own).

## Tests

`ServerNodeSetTests` serve DI from its NodeSet, once without and once with a
NamespaceFile, and compare what comes back with the file.
`NodeSetServerTests` start the NodeSet server itself: DI comes back from the
published file unchanged, without publishing the client rebuilds it, the
example plant is served with the model it requires, and its stations are there
to browse.
`ServerTests` and `MirrorTests` start an OPC UA server inside the test process
(`TestServer`, a small plant namespace on a free port, with a counter that
changes every 100 ms) and cover secured and unsecured sessions, the refused
unknown certificate and trusting exactly it, no password over an unsecured
connection, browsing, reading, subscriptions, mirroring with types and
values, limits, and snapshots including DataVariables of another server and
bindings to missing nodes. `AmlServerTests` check that the document server
listens on the loopback address only by default, that offered to the network
it refuses unsecured and untrusted clients and admits a trusted one, and that
a server that goes away is noticed. `ServerForgedFileTests` serve a
NamespaceFile that also declares the base model.
