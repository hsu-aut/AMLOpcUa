# AMLOpcUa

OPC UA information models in AutomationML.

![A tour in the AutomationML Editor: a companion specification imported as AutomationML libraries, a UA type as a diagram and in the graphical modeler, an instance created and checked, the MPS 500 practice plant connected, its nodes taken into the instance hierarchy and their values kept live](docs/tour.gif)

- Plugin for the AutomationML Editor that imports OPC UA NodeSets as AML
  libraries according to OPC 10000-83 (UAFX Offline Engineering), Annex A
- Instances of UA types with their Mandatory children, chosen Optional
  children and named children for placeholders, and a check of instances
  against their types
- UAFX Descriptors (OPC 10000-83): the document saved as a signed AML
  container with the files you attach, and a Descriptor you receive checked:
  manifest, files, signature, and whom it was signed by
- Running servers: find them through a discovery server, browse, import the
  server's types (its published NodeSet, or rebuilt by browsing), take nodes
  into the document, bind a model of your own at once, read, watch, write
  values and call methods, receive events and acknowledge alarms, check the
  server against its types, and serve the document itself as an OPC UA server,
  with its types and the alarms it describes
- Diagrams of UA types and instances (OPC 10000-3 notation, SVG export), state
  charts of finite state machines,
  UA Cloud Library import, instance updates after a type change, and links
  from a VDI 3682 process description to OPC UA objects and methods
- Export of AML documents (CAEX 2.15 and 3.0) as OPC UA NodeSets by the rules
  of the AutomationML/OPC Foundation working group (AML-UA-XSLT), a successor
  of OPC 30040, and, as a second mode that is not a standard, the inverse of
  Annex A: an imported OPC UA model written back as the nodes it was
- ModelDesign in and out: a model written in the form the OPC Foundation's
  ModelCompiler reads, and a design compiled and imported ([docs/modeldesign.md](docs/modeldesign.md))
- Command line tool `uaaml` with most of these functions, for scripts and CI
- Structural comparison of AML class libraries and of NodeSets, used as test oracles
- A graphical modeler ([NodeSet.js](https://github.com/HamiedNabizada/NodeSet.js))
  for OPC UA types of your own, applied to the document as AML libraries

![A UAFX Descriptor in the AutomationML Editor: an OPC UA FX AutomationComponent saved as a Descriptor with identifier, version, the manual attached and a new certificate to sign with; the check finds it signed, valid and trusted; after a line of the manual is changed, the check reports DX009, the file was changed after it was signed](docs/descriptor.gif)

![Modeling in the AutomationML Editor: a new model with a namespace URI of its own, an ObjectType ConveyorType with the children Speed, Running and Motor, each Mandatory, applied to the document as AutomationML libraries, and an instance Conveyor created with every Mandatory child](docs/modeler.gif)

The conversion itself is done by [Opc2Aml](https://github.com/OPCF-Members/Opc2Aml),
the OPC Foundation's reference implementation of Annex A, included as source
with eleven documented patches (see [third_party/Opc2Aml/UPSTREAM.md](third_party/Opc2Aml/UPSTREAM.md)).

The counterparts for the Formalised Process Description (VDI/VDE 3682) and for
Petri nets are [AMLFPB.js](https://github.com/hsu-aut/AMLFPB.js) and
AMLPetriNet.

## Start here

- Install: in the AutomationML Editor 6.4 or later, **PlugIns › PlugIn
  Manager**, source PublicSource, AMLOpcUa ([details](docs/manual.md#installing)).
  No build is needed.
- [User manual](docs/manual.md), step by step. The plugin's **Tutorial** has
  six short lessons; **Manual** in its status bar opens the manual.
- New to OPC UA: [OPC UA for AutomationML users](docs/opcua-for-aml-users.md).
  New to AutomationML: [AutomationML for OPC UA developers](docs/aml-for-opcua-developers.md).
- Auf Deutsch: [Kurzanleitung](docs/kurzanleitung.md).
- For administrators: [security and hardening](docs/security.md) (ports, connections,
  files, defaults) and [servers tested and known limits](docs/servers.md).
  Vulnerabilities: [SECURITY.md](SECURITY.md).
- Free and open source under the [MIT License](LICENSE); third-party parts in
  [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Repository

| Path | Content |
|---|---|
| `Aml.Editor.Plugin.OpcUa/` | AutomationML Editor plugin |
| `dotnet/OpcUaAml.Core/` | Library: NodeSet catalog, import, merge, export, comparison |
| `dotnet/OpcUaAml.Tool/` | Command line tool `uaaml`; the plugin also brings it as its converter (`converter/`), which runs in a process of its own |
| `Aml.Editor.Plugin.OpcUa.Tests/` | Tests of the plugin's code that needs no editor (the safety net for exceptions) |
| `dotnet/OpcUaAml.Tests/` | Tests, including the comparison with the libraries the OPC Foundation publishes and with the unit tests of AML-UA-XSLT |
| `third_party/Opc2Aml/` | Opc2Aml source, with the patches in `third_party/patches/` |
| `nodesets/` | UA base model, DI and the two AML NodeSets that loading an export needs, shipped with tool and plugin |
| `libraries/` | AutomationML object reference attribute types (embedded, for VDI 3682 links) |
| `docs/` | [user manual](docs/manual.md), [Kurzanleitung](docs/kurzanleitung.md), [OPC UA for AutomationML users](docs/opcua-for-aml-users.md), [AutomationML for OPC UA developers](docs/aml-for-opcua-developers.md), [import](docs/import.md), [instances and checks](docs/instances.md), [export](docs/export.md), [round trip](docs/roundtrip.md), [servers](docs/server.md), [security and hardening](docs/security.md), [servers tested and known limits](docs/servers.md), [diagram](docs/diagram.md), [modeler](docs/modeler.md), [ModelDesign](docs/modeldesign.md), [VDI 3682](docs/vdi3682.md), [demo](docs/demo.md) |

## Build

Requires the .NET 8 SDK. The plugin needs Windows and the AutomationML
Editor 6.4 or later, and bundles the graphical modeler: build
[NodeSet.js](https://github.com/HamiedNabizada/NodeSet.js) first (`npm install`,
`npm run build`), cloned next to this repository.

```bash
dotnet build AMLOpcUa.sln
dotnet test dotnet/OpcUaAml.Tests
dotnet test dotnet/OpcUaAml.Tests --filter "Speed!=Slow"   # without servers and fresh conversions
dotnet test Aml.Editor.Plugin.OpcUa.Tests                   # the plugin's own code that needs no editor
```

Conversions are cached (see [import](docs/import.md)), so a second run of the
whole suite takes a few minutes; the fast run under half a minute. Some tests
read cases shared with NodeSet.js when it lies next to this repository.

The plugin package ends up in
`build/Plugins/Aml.Editor.Plugin.OpcUa/<configuration>/`.

## Plugin

The plugin is on nuget.org as `Aml.Editor.Plugin.OpcUa`, where the PlugIn
Manager of the AutomationML Editor lists it under PublicSource. Install it
there, restart the editor and switch it on once with PlugIns › AMLOpcUa ›
Activate (details in the [user manual](docs/manual.md#installing)). A build of
your own is installed by adding the package folder as a source. The plugin
opens as the tab "AMLOpcUa"; its first tab, "Namespaces", shows the OPC UA
models of the document.

The plugin and its modeler speak English or German, as the display language of
Windows says; the environment variable `AMLOPCUA_LANGUAGE` (`en` or `de`)
overrides it. Texts are looked up by their English
(`Aml.Editor.Plugin.OpcUa/Localization/De.cs`); messages that come verbatim
from the OPC UA stack, the conversion or the core library stay English, as the
command line does.

- **Import NodeSet…** converts a `NodeSet2.xml` and adds its libraries to the
  open document: per UA namespace, for the NodeSet and every model it
  requires, up to four libraries (`ATL_`, `ICL_`, `RCL_`, `SUC_`), one for
  each kind of node the namespace defines, together with the
  `OpcAmlMetaModel` libraries.
- **Settings ▾ › NodeSet folders…** lists folders searched for required
  NodeSets; **Forget fetched NodeSets…** empties the folders of NodeSets taken
  from servers, the OPC Foundation and the Cloud Library, which grow with
  every fetch. The folder of the imported NodeSet is always searched first. The
  UA base model and DI are built in. The same menu holds "Replace existing
  libraries", "Save after import", "Additions to Annex A" (off by default:
  imports and exports carry what Annex A has no place for, docs/roundtrip.md)
  and the debug log. Saving goes through the
  editor's own save command, reached by reflection; when an editor version
  does not have it, the option is switched off with that reason.
- The list shows the UA namespaces the document holds, with model version and
  publication date. Beside it, the selected namespace in detail: its
  ObjectTypes, VariableTypes, DataTypes and ReferenceTypes, the namespaces it
  builds on and those built on it, the elements using its types, its types to
  draw, **Edit in the modeler**, **Documentation…** (one HTML page of the
  model: its types with their declarations and diagrams, its DataTypes and
  ReferenceTypes; `uaaml doc`), **Publish…** (the model's NodeSet to the UA
  Cloud Library, with title, description, copyright and license; the plugin
  asks once more before it sends; `uaaml cloud upload`), **ModelDesign…** (the
  model as a ModelDesign file with its identifier file, the form the OPC
  Foundation's ModelCompiler reads; [docs/modeldesign.md](docs/modeldesign.md)),
  and **Remove…** when nothing needs it any more.
- **Companion specs…** lists the NodeSets the OPC Foundation publishes on
  GitHub (OPCFoundation/UA-Nodeset), every released companion specification,
  and imports one with the models it requires, without an account. The list
  comes from GitHub at most once a day; the UA Cloud Library, which needs an
  account or an API key, is one click away. A search finds a specification by
  the name it is published under ("Device Integration") as well as by its
  folder ("DI"). On the command line: `uaaml opcf`.
- A ModelDesign file imported or dropped on the plugin is compiled into a
  NodeSet first, by the ModelCompiler where it is installed; without it, the
  status line says how to get it.
- NodeSet files dropped on the plugin are imported. When a NodeSet requires
  models no folder holds, a dialog names them and fetches them from the OPC
  Foundation's published NodeSets, or adds a folder, or searches the Cloud
  Library; the import then tries again, and asks again with the reason when
  a way brought nothing. Models the plugin keeps itself (from the modeler, the
  Cloud Library, the OPC Foundation, servers, and copies of NodeSets imported
  from elsewhere) are always searched. A document without OPC UA shows the
  first steps instead: import a NodeSet, get a companion specification,
  connect to a server, take the tutorial, model a new information model.
- **Practice plant** in the Server tab starts the MPS 500 learning factory,
  which the plugin brings, as a simulated OPC UA server on this computer, to
  connect to without a plant or a network.
- A second import of a namespace replaces its libraries in place; a newer model
  is never replaced by an older one.
- **Events** below the address space lists the events and alarms of the
  connected server as a history; **Acknowledge…** acknowledges an alarm after
  asking, **Save events…** saves the list as CSV or as an attachment of an
  element. **Create alarm…** describes an alarm of OPC UA Part 9 in the
  document, which the document server raises; the practice plant has four.
- **New instance…** creates an instance of a UA type: every Mandatory child,
  the Optional children ticked in the dialog, and for each placeholder the
  children named there, of its type or a concrete subtype.
- **Export NodeSet…** writes a NodeSet: the whole document by the AML-UA-XSLT rules,
  or one imported UA namespace back as the nodes it was (the inverse of
  Annex A, see [docs/export.md](docs/export.md)).
- **Check** lists findings on the "Check" tab: missing Mandatory children,
  unfilled MandatoryPlaceholders, abstract or unknown types, broken or
  mismatched reference links. A double click or Enter selects the element.
- **More ▾ › Save as UAFX Descriptor…** saves the document as a signed UAFX Descriptor
  (OPC 10000-83) with the files you attach, and checks a Descriptor you
  received: manifest, relationships, and every signature with its certificate
  against the UAFX Offline Security Policies; see
  [docs/descriptor.md](docs/descriptor.md).
- The **Server** tab connects to a running server (recent endpoints are
  kept), imports its types, and takes the parts of its address space you
  check into the document; see [docs/server.md](docs/server.md). Its bands
  follow the tasks: the connection; what to do with the server (types, take
  into document, bind, values); what to take (depth, limit, target hierarchy,
  filters); and this document as a server of its own.
- The **Modeler** tab draws and edits OPC UA types and instances (OPC 10000-3
  Annex C) and applies the result to the document as a NodeSet import; see
  [docs/modeler.md](docs/modeler.md).

**Tutorial** (in the status bar, and a card on an empty document) opens six
short lessons in a panel beside the tabs: models into the document, instances
and checks, the practice plant (connect, take its stations, follow their
values live), binding your own elements, your document as a server, a model
of your own. Each step frames the control it is about and
ticks itself off when the plugin's state shows it done; a button takes over
what needs a file or a place, such as opening the dialog in the folder of the
bundled DI. For those who know their way, a **?** beside each part says in a
few sentences what it does, explains its terms on a click (OPC UA terms for
AutomationML engineers, CAEX terms for OPC UA developers), leads to the
lesson that shows it and to its section of the manual. **Manual** in the
status bar opens the manual; in German, the Kurzanleitung. Tests check that
every lesson step and every **?** names a control, a topic and a section of
the manual that exist, and walk the lessons on the practice plant to their
end.

Every tab has a toolbar in the style of the other plugins of this family
(icons of the editor's font, colour by kind of command; commands used now and
then behind **More ▾**, and a row wraps in a narrow pane, so a screen reader
reaches every command); messages and
progress appear in one status bar below all tabs, with the whole message in
its tooltip and a link to the log that counts the warnings not seen yet. The
log shows each line's level in colour and opens its file. Dialogs share one frame: what the dialog
does in its header, the answer in its footer. Surfaces, lines and grey text are
mixed from the editor's theme (Aml.Skins on MahApps.Metro), so the plugin
reads in the light and the dark theme; the diagram stays a white sheet.

The plugin writes into the document directly: Ctrl+Z in the editor does not
take its changes back. Changes that touch many elements or remove some
(adding Mandatory children to every instance, removing a namespace or
elements a server no longer has, replacing a binding) show what they do and
ask first. An error in one of its commands is written to the log and shown
in the status bar; it does not reach the editor. Closed, the plugin ends its
session, stops serving and frees the port. It follows the editor's theme,
light or dark, also when it changes while the plugin is open.

The document must be CAEX 3.0 (AutomationML Edition 2.1). Do not copy
`Aml.Editor.Plugin.Contract.dll` into an installed plugin folder; the editor
ignores the plugin without an error message if it finds a second copy.

## Command line

`uaaml` is the program `converter\uaaml.exe` in the installed plugin's folder,
which is not on the PATH ([where it is](docs/manual.md#the-command-line-tool-uaaml)),
or in the repository `dotnet run --project dotnet/OpcUaAml.Tool --`.

```bash
uaaml info    Opc.Ua.Machinery.NodeSet2.xml --search ./nodesets
uaaml import  Opc.Ua.Machinery.NodeSet2.xml --search ./nodesets -o machinery.aml
uaaml import  Opc.Ua.Machinery.NodeSet2.xml --into plant.aml
uaaml compare machinery.aml Opc.Ua.Machinery.NodeSet2.xml.amlx --skeleton
uaaml types   plant.aml --filter Machine
uaaml instantiate plant.aml --type SoftwareVersionType --name Firmware --optional ReleaseDate
uaaml instantiate plant.aml --type ConfigurableObjectType --name Modules --fill "<ObjectIdentifier>=ModuleA,ModuleB"
uaaml check   plant.aml
uaaml export  plant.aml -o plant.NodeSet2.xml
uaaml export  machinery.aml -o Machinery.NodeSet2.xml --annex-a-inverse
uaaml compare plant.NodeSet2.xml other.NodeSet2.xml
uaaml roundtrip Opc.Ua.Di.NodeSet2.xml plant.aml -o report.md
uaaml roundtrip Opc.Ua.Di.NodeSet2.xml --inverse -o report.md
uaaml browse  opc.tcp://plc:4840                 # secured; --insecure allows an unsecured server
uaaml serve   plant.aml --port 48400             # to this computer only
uaaml serve   plant.aml --network                # to other computers, trusted clients only
uaaml clients --trust 3F2A                       # admit a client the server refused
uaaml opcf search Machinery                      # the OPC Foundation's NodeSets, no account
uaaml opcf download http://opcfoundation.org/UA/Machinery/ -o ./nodesets
uaaml cloud search Machinery --user me           # password from UACLOUD_PASSWORD or asked
uaaml diagram plant.aml --type PumpStateMachineType --state-chart -o chart.svg
uaaml design export Opc.Ua.Di.NodeSet2.xml -o DI.xml    # the model as a ModelDesign
uaaml design export plant.aml -o Plant.xml              # the same, from a document
uaaml design import DI.xml --into plant.aml             # a design, compiled and imported (needs the ModelCompiler)
```

Exit codes (also at the end of `uaaml help`): 0 done, `note:` lines on the
error output included; 1 on an error, and when `info` cannot find a required
model, `compare` finds a difference, `check` finds an error, `roundtrip` breaks
off ([round trip](docs/roundtrip.md)); 2 without a command. Given two
NodeSets, `compare` compares them as graphs. `roundtrip` of a NodeSet without
`--inverse` keeps no Methods, DataTypes or ReferenceTypes, by the nature of
the AML-UA-XSLT rules, and says so.
