# AMLOpcUa user manual

AMLOpcUa is a plugin for the AutomationML Editor that brings OPC UA
information models into AML documents. With it you import NodeSets as AML
libraries, create and check instances of their types, connect to running
servers and take their nodes and values into the document, serve a document
as an OPC UA server, draw and edit models, and write a document or a model
back out as a NodeSet.

This manual says what to do in the plugin, step by step; it does not explain
how the plugin is built. It is written for engineers who know AutomationML or
OPC UA. Two short pages explain the other side:

- [OPC UA for AutomationML users](opcua-for-aml-users.md): nodes, NodeIds,
  types and servers, and what each becomes in the document.
- [AutomationML for OPC UA developers](aml-for-opcua-developers.md): CAEX
  terms with their nearest OPC UA concept, and what an export and the
  document server give you in OPC UA terms.

Eine Kurzanleitung auf Deutsch steht in [kurzanleitung.md](kurzanleitung.md).

The reference documents beside it explain the mappings and rules behind each
step, and every chapter names the one that belongs to it. The manual
describes version 0.6.0; the [changelog](../CHANGELOG.md) lists what changed
between versions.

## Contents

1. [Installing](#installing):
   [Requirements](#requirements) ·
   [Installing a release](#installing-a-release) ·
   [Installing a build of your own](#installing-a-build-of-your-own) ·
   [Updating and removing](#updating-and-removing)
2. [The plugin at a glance](#the-plugin-at-a-glance):
   [The tabs](#the-tabs) ·
   [Status bar and log](#status-bar-and-log) ·
   [Tutorial and help](#tutorial-and-help) ·
   [Choose the features](#choose-the-features) ·
   [Undo and saving](#undo-and-saving)
3. [Bringing OPC UA models into a document](#bringing-opc-ua-models-into-a-document):
   [Import a NodeSet file](#import-a-nodeset-file) ·
   [Drop files on the plugin](#drop-files-on-the-plugin) ·
   [Required models and NodeSet folders](#required-models-and-nodeset-folders) ·
   [Companion specifications](#companion-specifications) ·
   [UA Cloud Library](#ua-cloud-library) ·
   [ModelDesign files](#modeldesign-files) ·
   [Documents that reference the AutomationML base libraries](#documents-that-reference-the-automationml-base-libraries) ·
   [Importing a newer version of a model](#importing-a-newer-version-of-a-model) ·
   [The details of a namespace](#the-details-of-a-namespace) ·
   [Removing a namespace](#removing-a-namespace) ·
   [The Settings menu](#the-settings-menu)
4. [Instances of UA types](#instances-of-ua-types):
   [Create an instance](#create-an-instance) ·
   [What an instance contains](#what-an-instance-contains) ·
   [After a newer version of the types](#after-a-newer-version-of-the-types) ·
   [Create an alarm](#create-an-alarm)
5. [Checking instances](#checking-instances)
6. [Working with a running server](#working-with-a-running-server):
   [Connect](#connect) ·
   [Browse the address space](#browse-the-address-space) ·
   [Import the server's types](#import-the-servers-types) ·
   [Take nodes into the document](#take-nodes-into-the-document) ·
   [Take the same part again](#take-the-same-part-again) ·
   [Bind a node to an element](#bind-a-node-to-an-element) ·
   [Read, keep and watch values](#read-keep-and-watch-values) ·
   [The write log](#the-write-log) ·
   [For administrators: lock and write log](#for-administrators-lock-and-write-log) ·
   [Events and alarms](#events-and-alarms) ·
   [A plant to practise on](#a-plant-to-practise-on)
7. [Serving the document as an OPC UA server](#serving-the-document-as-an-opc-ua-server)
8. [Passing a document on](#passing-a-document-on)
9. [UAFX Descriptors](#uafx-descriptors)
10. [Diagrams](#diagrams)
11. [The Modeler tab](#the-modeler-tab):
    [Edit a model of the document](#edit-a-model-of-the-document) ·
    [Start a new model](#start-a-new-model) ·
    [Apply the model to the document](#apply-the-model-to-the-document) ·
    [Save and unapplied changes](#save-and-unapplied-changes)
12. [Exporting as a NodeSet](#exporting-as-a-nodeset)
13. [AutomationML editions](#automationml-editions)
14. [CAEX 2.15 documents](#caex-215-documents)
15. [Linking VDI 3682 process descriptions](#linking-vdi-3682-process-descriptions)
16. [The command line tool uaaml](#the-command-line-tool-uaaml)
17. [Language](#language)
18. [Where the plugin keeps its files](#where-the-plugin-keeps-its-files)
19. [Troubleshooting](#troubleshooting)

For administrators: [security and hardening](security.md) (the ports the plugin
opens, where it connects to, proxy, keys and defaults) and
[servers tested and known limits](servers.md).

## Installing

### Requirements

- Windows and the AutomationML Editor 6.4 or later. The package declares
  6.4.0.0 as the lowest editor version it runs in.
- Documents of AutomationML Edition 2.1: CAEX 3.0. The OPC
  UA libraries of OPC 10000-83 Annex A use CAEX 3.0 features; a CAEX 2.15
  document can be copied into CAEX 3.0 by the plugin (see
  [CAEX 2.15 documents](#caex-215-documents)). A document of another edition,
  such as Edition 3, is left alone (see [AutomationML editions](#automationml-editions)).
- For the **Modeler** tab: the Microsoft Edge WebView2 Runtime. Most Windows
  installations have it; when it is missing, the tab says so (see
  [Troubleshooting](#the-modeler-tab-stays-empty)).
- A connection to the internet only for **Companion specs…**, **Cloud
  Library…**, **Publish…** and for fetching models an import cannot find. The
  UA Cloud Library needs an account of uacloudlibrary.opcfoundation.org or an
  API key; the OPC Foundation's published NodeSets need none.
- Optional: the OPC Foundation's ModelCompiler, only for importing ModelDesign
  files (see [ModelDesign files](#modeldesign-files)).

The package brings everything else along: the conversion (Opc2Aml), the OPC UA
stack, the graphical modeler, the NodeSets of the UA base model (1.05.07)
and of Device Integration, DI (1.05.0), and the two AML NodeSets a tool needs
to load an export (see [Exporting as a NodeSet](#exporting-as-a-nodeset)).

### Installing a release

The plugin is on nuget.org as `Aml.Editor.Plugin.OpcUa`; the PlugIn Manager
lists it under its source PublicSource.

1. Close every other window of the AutomationML Editor. An installation or
   update while a second editor runs can remain incomplete.
2. In the editor, open the PlugIn Manager (**PlugIns** › **PlugIn Manager**),
   choose the source **PublicSource**, select **AMLOpcUa** among the available
   plugins and install it. The editor's About dialog shows its version.
3. Restart the editor and switch the plugin on once with **PlugIns** ›
   **AMLOpcUa** › **Activate**. It opens as the tab AMLOpcUa. Its first tab,
   **Namespaces**, shows the OPC UA models of the open document.

Without a network (a booth or a plant network), install the same package
from a folder:

1. Download `Aml.Editor.Plugin.OpcUa.<version>.nupkg` from the releases of the
   repository, <https://github.com/hsu-aut/AMLOpcUa/releases>. Leave the file
   packed. Take 0.1.1 or later: the package of 0.1.0 lacks the modeler.
2. Put the file into a folder of its own, for example `C:\AMLPlugins`.
3. In the PlugIn Manager, add the folder as a package source, select
   AMLOpcUa among the available plugins and install it, then go on as above.
   No network is needed: the package asks for nothing the editor does not
   bring.

When the editor shows no plugin at all after an installation, the PlugIn
Manager lists a plugin whose folder is gone (an update left half done):
uninstall that one in the PlugIn Manager and restart the editor.

### Installing a build of your own

A build of the repository (see [README](../README.md#build); it needs the
.NET 8 SDK and the modeler NodeSet.js built beside the repository) leaves its
package in `build/Plugins/Aml.Editor.Plugin.OpcUa/<configuration>/`. Add that
folder as a package source in the PlugIn Manager and install from there.

Do not copy files into an installed plugin folder by hand, and above all not
`Aml.Editor.Plugin.Contract.dll`: when the editor finds a second copy of it,
it ignores the plugin without a message.

### Updating and removing

A newer version is installed the same way, through the PlugIn Manager.
Settings, caches, certificates and applied models live outside the plugin
folder (see [Where the plugin keeps its files](#where-the-plugin-keeps-its-files))
and stay across updates. Uninstalling in the PlugIn Manager leaves these
folders in place; delete them by hand if you no longer need them.

## The plugin at a glance

![The Namespaces tab of the plugin with UA, DI, IA and Machinery imported, Machinery selected and its details on the right (15 ObjectTypes, the namespaces it builds on), the log below and the import summary in the status line](manual/namespaces.png)

### The tabs

| Tab | What it is for |
|---|---|
| **Namespaces** | The OPC UA models in the document: import NodeSets, get companion specifications, the UA Cloud Library, new instances, check, export, links to VDI 3682, settings. The log sits in its lower part. |
| **Check** | The findings of the check of instances against their UA types, and adding Mandatory children after a type change. |
| **Server** | A running OPC UA server: connect, browse, take its types and nodes into the document, bind nodes to elements, read and follow values; and serving this document as a server of its own. |
| **Diagram** | A UA type or an instance drawn in the notation of OPC 10000-3, saved as SVG. |
| **Modeler** | The graphical modeler NodeSet.js: edit a model of the document or a new one and apply it to the document. |

The colour of a toolbar icon tells the kind of command: blue exchanges models
(import, export, values), green creates, orange checks, purple links, grey is
housekeeping.

Commands used now and then sit behind **More ▾** at the end of a row: on
the **Namespaces** tab **Cloud Library…**, **Companion specs…**, the UAFX
Descriptor commands and **Link VDI 3682…**; on the **Server** tab **Count
nodes**, **Check server**, **Check security**, **Bind model…**, **Bind from signal list…**,
**Save bindings as table…**, **Check bindings**, **Read values into document**,
**Write model values to the plant…**, **Save values…**, **Write value…** and
**Call method…**. In a narrow pane a
row wraps into a second line; no command is hidden.

A CAEX 3.0 document without OPC UA shows first steps instead of the namespace
list, under "Bring OPC UA into this document": **Import a NodeSet**, **Get a
companion specification**, **Connect to a server**, **Take the tutorial** and
**Model a new information model**. Each card leads to the command or tab of
the same purpose.

![An empty CAEX 3.0 document: the cards under "Bring OPC UA into this document"](manual/start.png)

The plugin follows the editor's theme, light or dark, also when it changes
while the plugin is open. Diagrams and the modeler's canvas stay white.

Closing the plugin's tab ends its session with a server, stops serving the
document and frees the port.

### Status bar and log

Below all tabs runs one status bar:

- a progress bar while the plugin works;
- the last message; when it is cut off, its tooltip holds the whole text;
- **Log**, which shows the log. When warnings or errors arrived that you have
  not seen, it reads "Log (n new problem(s))" with a warning sign; an error
  counts once, with its stack trace;
- **Tutorial**, which opens the lessons;
- **Features**, which chooses the commands the plugin shows (see
  [Choose the features](#choose-the-features));
- **Manual**, which opens this manual in the browser, as it stands for the
  version installed (a prerelease: as it stands on the main branch; in German:
  the Kurzanleitung, which leads here). Where GitHub does not answer within
  1.5 seconds (no network, or a plant network without the internet; asked once
  while the editor runs) it shows the copy the plugin brings in Explorer,
  `manual.md` selected, to open with any text editor; **Settings ▾ › Manual on this
  computer** does that at any time. The copy has the pictures of the manual,
  not its animations.

The log fills the lower part of the **Namespaces** tab. Every line has its
time, its level (INFO, WARN, ERROR, and DEBUG when the debug log is on) in
colour, and the message. A right click offers **Copy selected lines**, **Copy
all** and **Clear the view**. The path of the log file stands beside the
caption; **Log file** opens it. The view keeps the last 1000 lines, the file
keeps everything (see [Reading the log](#reading-the-log)).

### Choose the features

The plugin does a lot, and most people need a part of it. **Features** in the
status bar shows or hides groups of commands, each for one task:

| Group | Features |
|---|---|
| Reading and watching | Keep document values live and Read values into document; Watch (the Watched tab, Save values…); Receive events and alarms (the Events tab) |
| Binding | Bind model…; Bind from signal list… and Save bindings as table… |
| Writing to the plant | Write model values to the plant…; Write value… and Call method… |
| Modelling with OPC UA in the document | Namespaces (Import and Export NodeSet, New instance…, Cloud Library, companion specs, the namespace list); Take nodes into the document and Types of the server (with What to take and the selection); Create alarm…; Link VDI 3682… |
| Checking | Check (the Check tab) and Check server; the UAFX Descriptor |
| Showing | the Diagram tab; the Modeler tab |
| Services | Serve this document, Copy without server addresses… |

Connecting, the address space, the practice plant and **Bind to element…**
(with dragging, the chain and unbinding by right click) are always there.

**Simple** shows reading and watching only, for someone who connects,
binds and looks at values. **All** shows everything, as the plugin came. A
tick of your own makes it **Custom**. A tick takes effect at once, and the
plugin keeps the choice for the next time. It keeps what you hid, so a
feature a later version brings is shown until you hide it.

Hidden is not stopped: values kept live and a document served go on. With
the events hidden, the plugin does not receive them after connecting. With
the namespaces hidden, the first tab is called **Log** and holds the
**Settings ▾** and the log. The UAFX Descriptor shows the Check tab too, as
its findings go there. A command that leads to a hidden tab, such as drawing
a type from the details of a namespace, says which feature to turn on. A
lesson of the tutorial that needs a hidden feature asks to turn it on; it
does not start without it.

### Tutorial and help

**Tutorial** in the status bar, or the card **Take the tutorial**, opens a
panel at the right edge with six short lessons:

1. Models into the document: import DI, look at what it brings, draw a type.
2. Instances and checks: create an instance of a DI type and check it.
3. The practice plant: start it, connect, import its types, take its
   stations into the document, keep their values live, watch one value.
4. Binding your own elements: add an element of your own, bind it to a
   variable of the practice plant and read its value.
5. Your document as a server: serve the document, connect to it, take a part
   of it back, keep its values live. No plant is needed.
6. A model of your own: a small model in the modeler, applied to the document.

The lessons work in the open document, which should be a new, empty one,
saved before the first import (see
[Documents that reference the AutomationML base libraries](#documents-that-reference-the-automationml-base-libraries));
the first step offers **Save a practice document…** for that. Each step says what
to do and frames the control it is about in orange. It ticks itself off when
the plugin's state shows it done, for example when DI is among the
namespaces. **Show me** frames the control again, **Skip step** (or **Next**
where nothing can be observed) moves on, **All lessons** goes back to the
list. A lesson done gets a tick and can be started **Again**.

![The tutorial panel beside the Namespaces tab, lesson 1 at step 3 of 5, with the list of namespaces framed in orange](manual/tutorial.png)

Below the lessons, **Exercises** are tasks without steps, for teaching: the task says what to
reach, you work on it freely in the document and the practice plant, and **Check** says per
point ✓ or ✗, with a hint for what is not met yet. The plugin brings two for the practice
plant (take a station into the document; set the drill spindle to 1200). **Open exercise…**
opens one a lecturer wrote; how to write one is in [Exercises](exercises.md). **Save result…**
writes a Markdown file to hand in: the exercise, the document, when it was checked, each
point with what was found. The check of a value in the plant reads it from the server
connected.

**Settings ▾ › Present (booth mode)…** lets the plugin present itself in a loop, for a booth or a
lecture hall: the tutorial panel says in large letters what each scene shows, the control it is
about is framed, and the plugin does it with its own commands on the practice plant. It starts the
plant, connects, takes the station ST30 into an instance hierarchy of its own (*AMLOpcUa
presentation*), keeps the values live, watches the drill spindle's speed and shows the alarms;
then it tidies up (live values off, disconnected, its hierarchy removed) and starts again, about
once a minute. A click, a key, the mouse wheel or a touch anywhere in the editor stops it at once
and leaves the plugin as it is, connected, for the visitor to go on with; **Stop the
presentation** in the panel and closing the panel do so too. That first click or key only takes
over; it does not also press the button under it. A lesson or an exercise open in the panel is set
aside and comes back afterwards. The presentation starts only in an open CAEX 3.0 document
without bindings of its own (keeping values live, it would write the plant's values into them),
best a new, empty one, and only with no server connected; it connects to the practice plant and
nothing else, and tidies up only what it made.

A **?** sits beside each part of the plugin: the namespace commands, the
namespace list, the **Check** tab, the connection, the server commands, "What
to take", "This document as a server", the **Diagram** tab and the **Modeler**
tab. It opens a short note on what the part does, with its terms to click for
an explanation, a link "Show me in the tutorial" to the lesson that walks
through it, and a link "More in the user manual" to its section here. The
terms cover both sides: OPC UA terms such as NodeId and Endpoint, and CAEX
terms such as InstanceHierarchy and InternalElement.

### Undo and saving

The plugin writes into the document directly. **Ctrl+Z in the editor does not
take its changes back.** Save before larger steps. Commands that touch many
elements or remove some show what they do and ask first: adding Mandatory
children to every instance, removing a namespace, removing elements a server
no longer has, replacing a binding.

Save with Ctrl+S, as always. With **Settings ▾** › **Save after import** the
plugin triggers the editor's save command after each import and after **New
instance…** and **Create alarm…**.

## Bringing OPC UA models into a document

An import converts a NodeSet by OPC 10000-83 Annex A, with Opc2Aml, the OPC
Foundation's reference implementation. For each UA namespace, of the NodeSet
and of every model it requires, the document gets up to four libraries, one
for each kind of node the namespace defines (Machinery, without DataTypes and
ReferenceTypes of its own, gets two):

| Library | Holds |
|---|---|
| `ATL_<namespace URI>` | DataTypes as AttributeTypes |
| `ICL_<namespace URI>` | ReferenceTypes as InterfaceClasses |
| `RCL_<namespace URI>` | InterfaceTypes as RoleClasses |
| `SUC_<namespace URI>` | ObjectTypes (InterfaceTypes included) and VariableTypes as SystemUnitClasses |

together with the `OpcAmlMetaModel` libraries. A method gets no class of its
own: Annex A writes every Method as an InternalElement of its metamodel class
`UaMethodNodeClass`, inside the class of the type that holds it, with its
arguments as children. Every class keeps the NodeId of its UA node. An import takes the types only: objects and variables that a
NodeSet holds as instances are not merged into the document. To bring a
model's instances in, open it in the **Modeler** tab and apply it (see
[Apply the model to the document](#apply-the-model-to-the-document)). The
mapping in detail: [import](import.md).

### Import a NodeSet file

1. Open a CAEX 3.0 document.
2. On the **Namespaces** tab, click **Import NodeSet…**.
3. Choose the `NodeSet2.xml` file. The dialog starts in the folder you used
   last.
4. The conversion runs in the background; the progress bar shows it. The
   first conversion of a NodeSet takes about 10 to 25 seconds, because the
   whole UA base model is converted with it. The result is cached, so the
   same files take under a second the next time.
5. The status line sums up, for instance "Imported
   http://opcfoundation.org/UA/Machinery/: 8 library(ies) added, 0 replaced,
   4 kept (14.2 s)." The log repeats the summary, lists every warning, and
   says how long conversion, merge and the editor's update took; with the
   debug log on, it also lists each library added, replaced or kept.
6. Save the document with Ctrl+S.

![The Namespaces tab after importing Machinery: the namespaces in the list, the log with the warnings and the "Import took" line, and in the status line the summary: 20 libraries added, 9 instances of the model not taken, 3 warnings](manual/import-report.png)

One import runs at a time; a second one started meanwhile is told to wait. If
the document is closed or another is opened while a NodeSet is converted,
nothing is merged.

The plugin brings the UA base model and DI along, in the folder `nodesets`
of the installed plugin; the tutorial's first lesson imports DI from there.

### Drop files on the plugin

Drag one or more NodeSet files (`.xml`) from the Explorer onto the plugin. A
frame "Drop NodeSet files to import" appears; on dropping, each file is
imported in turn, with the models it requires. A file that is not a NodeSet
is named in the status line and skipped. The plugin takes a drop only when the
document is CAEX 3.0 and no other command runs.

### Required models and NodeSet folders

Every model a NodeSet requires, directly or through other models, must be
available as a file. The plugin looks, in this order:

1. in the folder of the imported NodeSet;
2. in the NodeSet folders (**Settings ▾** › **NodeSet folders…**);
3. in its own folders: models applied from the modeler, and NodeSets fetched
   from the OPC Foundation, the UA Cloud Library and servers;
4. in the NodeSets it brings along (UA base model and DI).

When two files declare the same model, the newer publication wins; a newer
copy of UA or DI in a NodeSet folder is used instead of the bundled one.

The dialog **NodeSet folders** lists the folders; **Add…** and **Remove**
change the list, **OK** keeps it.

Before converting, the plugin checks that every required model is there. If
one is not, the dialog **Models missing** names the missing models with their
versions and offers:

- **From the OPC Foundation**: fetches them from the NodeSets the OPC
  Foundation publishes, without an account;
- **Add NodeSet folder…**: adds a folder that holds them;
- **Search the Cloud Library…**: one search in the UA Cloud Library per
  missing model;
- **Cancel**: no import.

After the first three, the import checks again and goes on.

![The dialog "Models missing" for Conveyor.NodeSet2.xml, which requires http://example.org/Plant/ 1.0.0 of 2026-01-01; below it the buttons From the OPC Foundation, Add NodeSet folder…, Search the Cloud Library… and Cancel](manual/missing-models.png)

### Companion specifications

The OPC Foundation publishes the NodeSets of every released companion
specification at github.com/OPCFoundation/UA-Nodeset. The plugin imports them
without an account:

1. Click **More ▾ › Companion specs…** (or the card **Get a companion
   specification**).
2. The dialog **Companion specifications** reads the list. It asks GitHub at
   most once a day and keeps the list on disk; **Refresh list** asks now.
3. Type a name or a namespace, for example Machinery or Robotics. The name a
   specification is published under works as well as the short name of its
   folder: "Device Integration" finds DI, "PROFINET Remote IO" finds PNRIO.
   The list shows the published name beside the folder.
4. Select a model and click **Download and import** (or double click it). The
   plugin downloads it with every model it requires that is not yet
   available, and imports it.

![The dialog "Companion specifications" with Machinery typed in the search box: six of 144 models, Machinery 1.04.2 of 2026-11-02 selected; below them the buttons UA Cloud Library…, Refresh list, Download and import and Cancel](manual/companion-specs.png)

When GitHub cannot be reached, or its hourly limit for requests without a
login is spent, the list kept on disk still serves. **UA Cloud Library…**
switches to the Cloud Library for models of other publishers.

### UA Cloud Library

The OPC Foundation's UA Cloud Library also holds models of other publishers.
It needs an account or an API key.

1. Click **More ▾ › Cloud Library…**.
2. Enter **User** and **Password**, or an API key in **or API key**.
3. Enter keywords, or `*` for all, and click **Search**.
4. Select a model and click **Download and import**.

The model and every required model the plugin lacks are downloaded and
imported. The user name is remembered; the password and the API key are kept
for the editor session only and are never written anywhere.

### ModelDesign files

A ModelDesign file is the form in which the OPC Foundation writes its models
before they become NodeSets. Choose one in **Import NodeSet…** or drop it on
the plugin: the plugin recognises it, has the OPC Foundation's ModelCompiler
turn it into a NodeSet, and imports that NodeSet like any other.

The ModelCompiler ([OPCFoundation/UA-ModelCompiler](https://github.com/OPCFoundation/UA-ModelCompiler))
is not part of the plugin. Install it as a .NET tool, which needs the .NET
SDK:

```bash
dotnet tool install --global OPCFoundation.Opc.Ua.ModelCompiler.Tool
```

The plugin looks for its program `Opc.Ua.ModelCompiler.exe` in
`%USERPROFILE%\.dotnet\tools`, where that command puts it, on the PATH, or
where the environment variable `AMLOPCUA_MODELCOMPILER` names it. Without it, the
status line says how to get it. The other direction, a model written as a
ModelDesign, is **ModelDesign…** in the details of a namespace. Background:
[ModelDesign](modeldesign.md).

### Documents that reference the AutomationML base libraries

The AutomationML base libraries are the standard libraries every AutomationML
document builds on: the base roles, interfaces and attribute types of
AutomationML e.V. (`AutomationMLBaseRoleClassLib`,
`AutomationMLInterfaceClassLib` and others). A document the AutomationML
Editor creates gets them through an ExternalReference, a reference to another
file whose libraries the document uses (for instance
`AutomationML_Base_Libraries_AMLEd2_2.11.0.aml`). The import keeps that
reference: the imported classes point at the referenced library, and no second
copy of the base libraries is added. This works when the referenced file can
be found: a relative path is resolved against the folder of the document, so
save a new document before the first import. If the file is not found or lacks
a class the import needs, the import adds its own copy, and the report names
the missing classes.

### Importing a newer version of a model

Importing a namespace again replaces its libraries in place. The IDs stay the
same, so references into the libraries remain valid. A newer model is never
replaced by an older one: the document's newer copy is kept, and the log warns
about it. With **Settings ▾** › **Replace existing libraries** switched off,
libraries the document already has are kept in any case.

Instances made from the older version may now lack Mandatory children; see
[After a newer version of the types](#after-a-newer-version-of-the-types).

### The details of a namespace

The list "OPC UA namespaces in this document" shows each namespace with
**Namespace URI**, **Model version**, **Published** and the number of
**Libraries**. A right click offers **Edit in the modeler** and **Copy
namespace URI**.

Select a namespace to see its details on the right:

- its short name, its URI (with a button to copy it), version, publication
  date and number of libraries;
- how many ObjectTypes, VariableTypes, DataTypes and ReferenceTypes it brings;
- **Builds on** and **Used by**: the namespaces it needs and those that need
  it; a click on one selects it;
- **In this document**: how many elements of the instance hierarchies use its
  types;
- **Types**: its types with a search box; a double click or Enter draws a
  type on the **Diagram** tab;
- the actions below.

| Action | What it does |
|---|---|
| **Edit in the modeler** | Opens the NodeSet of the namespace in the **Modeler** tab (see [The Modeler tab](#the-modeler-tab)). |
| **Documentation…** | Writes one HTML page of the model and opens it: its types with their declarations and diagrams, its DataTypes and ReferenceTypes, and for each state machine type its states and transitions as tables and as a state chart. The page needs no other files. |
| **ModelDesign…** | Writes the model as a ModelDesign file, with its identifier file (`.csv`) beside it, the form the OPC Foundation's ModelCompiler reads. The model is taken from the document itself, so the design holds what the document holds now. |
| **Publish…** | Publishes the model's NodeSet to the UA Cloud Library (see below). |
| **Remove…** | Removes the namespace's libraries (see [Removing a namespace](#removing-a-namespace)). |

**Publish…** sends the NodeSet file the namespace was imported from. The
plugin keeps a copy of every NodeSet imported from a folder it does not
search, so the file is found wherever it came from. The dialog
"Publish to the UA Cloud Library" asks for **Title**, **Description**,
**Copyright**, **License** (MIT, ApacheLicense20 or Custom), optional
**Keywords** and **Documentation URL**, and the account. **Replace my earlier
upload of this model** replaces an earlier upload. For a namespace of the OPC
Foundation the dialog warns to publish only models you own. **Publish…** asks
once more before anything is sent. The OPC Foundation reviews an upload
before it is listed.

### Removing a namespace

**Remove…** in the details of a namespace removes its libraries. It is
available only when no other namespace builds on it and no element uses its
types; otherwise its tooltip names what still needs it. The plugin asks
before it removes. Ctrl+Z does not bring the libraries back; importing the
NodeSet again does.

### The Settings menu

**Settings ▾** on the **Namespaces** toolbar holds:

| Entry | What it does |
|---|---|
| **NodeSet folders…** | The folders searched for required models. |
| **ModelCompiler…** | The OPC UA ModelCompiler a ModelDesign is compiled with, chosen when it is not where its installer puts it; the status line says which one is used. |
| **Replace existing libraries** | Replace OPC UA libraries the document already has on a new import (on by default). An older model never replaces a newer one, and a library that did not change stays as it is. |
| **Save after import** | Trigger the editor's save command after an import and after **New instance…** (off by default). |
| **Additions to Annex A** | Convert every NodeSet with the five [additions to Annex A](roundtrip.md#additions-to-annex-a) (Documentation, type dictionaries, encodings, values the AML holds none of, descriptions), and read them back where the plugin writes a model as it was (**Export NodeSet…** in the second mode, **ModelDesign…** in the namespace list). Off by default, also after an update from 0.5.3; off, imports and exports are those of before. The additions keep information Annex A has no place for; other tools that read the AML do not know them. See [Exporting as a NodeSet](#exporting-as-a-nodeset). |
| **Debug log** | Write detailed lines (DEBUG) to the log. |
| **Language** | The plugin's language: as Windows, English or Deutsch; from the next start of the editor. |
| **Forget earlier conversions** | Empty the cache of conversions; the next import converts again. |
| **Forget fetched NodeSets…** | Delete the NodeSets fetched from servers, the OPC Foundation and the Cloud Library. They are fetched again when needed. Models applied from the modeler stay, and the document does not change. The plugin asks first and says how many files and megabytes it deletes. |
| **Manual on this computer** | The manual, the Kurzanleitung and the pages on security and servers of the version installed, as the plugin brings them, shown in Explorer. For reading without a network. |
| **Open write log** | The folder of the [write log](#the-write-log): a CSV file per month with each value written, method called and alarm acknowledged from this computer. |
| **Save diagnostics…** | One zip for support: the log files, the settings with every user name replaced by `(set)` (a password is never stored), the versions of plugin, editor, Windows, .NET and the OPC UA stack, and the servers connected with their security (no user, no password). The logs and the folders in the settings keep local paths, which name your Windows user (`C:\Users\<name>\…`), and the names of documents and servers. Nothing is sent; you decide whom to give it. The [write log](#the-write-log) is not in it: it may hold values of the plant. |
| **AMLOpcUa version …** | The version of the plugin installed (greyed; not a command). The log names it at the start too, with the editor, Windows, .NET and the OPC UA stack. |

## Instances of UA types

An instance is created the way an OPC UA server creates one: every Mandatory
child of the type, the Optional children you choose, and for each placeholder
the children you name. Background: [instances and checks](instances.md).

### Create an instance

1. Import the model that holds the type.
2. On the **Namespaces** tab, click **New instance…**. The dialog "New OPC UA
   instance" opens.
3. On the left under **Type**, search for the type by name and select it. The
   list shows each type with its namespace. Abstract types are hidden unless
   **Show abstract types** is ticked. Enter in the search box takes the first
   type found and moves on to the name.
4. Under **Name**, enter the name of the instance. The plugin proposes the
   type's name without "Type".
5. Under **Instance hierarchy (created if new)**, choose an InstanceHierarchy
   or type the name of a new one. Without any, the plugin proposes
   `OpcUaInstances`. Any hierarchy will do: **Export NodeSet…** writes the
   instance back with its model (see [Exporting as a NodeSet](#exporting-as-a-nodeset)).
6. Under **Optional children to create**, tick the Optional children you want.
   An Optional child below another Optional child can be ticked only once its
   parent is.
7. Under **Children for placeholders**, enter for each placeholder (a name in
   angle brackets, such as `<DeviceName>`) the names of the children to
   create, separated by commas, and choose their type: the declared type or
   one of its concrete subtypes. When the declared type is abstract, its first
   concrete subtype is preselected. A placeholder marked "(at least one)" is a
   MandatoryPlaceholder.
8. Click **Create**.

The line at the bottom of the dialog says how many Mandatory children are
always created. Before creating, the dialog says once when a
MandatoryPlaceholder is left empty or when the hierarchy already holds an
element of the same name; **Create** again goes ahead.

The instance is added at the end of the InstanceHierarchy and selected in the
editor. The status line says how many children it got; the log lists the
children created for placeholders and the placeholders left empty.

![The dialog "New OPC UA instance" with DI's ConfigurableObjectType selected, the name Station1 and the instance hierarchy Plant, and the placeholder <ObjectIdentifier> filled with Gripper and Camera](manual/instance-dialog.png)

**Dragging a class instead.** The editor also makes an element when a class
of a `SUC_` library is dragged into an InstanceHierarchy. That element is a
copy of what the class holds: every Optional child, the placeholders themselves
(named in angle brackets), the `ModellingRule` attributes and the `NodeId`
attributes of the type's instance declarations. **New instance…** leaves out
the Optional children you do not tick, creates named children for the
placeholders, adds what a child inherits from the declaration it overrides,
and removes what belongs to the type only (see the next section). **Check**
reports on a dragged copy each element named like a placeholder (UA007), each
MandatoryPlaceholder that only the placeholder itself fills (UA004), and an
abstract class (UA002). The NodeIds it keeps name nodes of the type, and the
plugin takes them for addresses: **Read values into document** reads the
type's declarations from the connected server, and the document server
serves the elements under the type's NodeIds.

### What an instance contains

| ModellingRule of a child declaration | In the instance |
|---|---|
| Mandatory | always |
| Optional | only if ticked |
| MandatoryPlaceholder, OptionalPlaceholder | the children named for it, of the chosen type; none if no name is given |
| ExposesItsArray | none: the rule asks for one child per element of an array value, and a new instance has no values yet |

A child declared again in a subtype keeps what the supertype's declaration
holds below it, as OPC UA asks. What only makes sense on a type is left out of
the instance: `IsAbstract`, the root's `BrowseName`, every `NodeId` copied
from the type, and the `ModellingRule` on the interfaces.

An instance of an abstract type is created when you ask for one, with a note
in the dialog and the log; OPC UA itself instantiates only concrete subtypes,
and **Check** reports such an instance (UA002).

**Which type to take for a device.** DI's DeviceType and ComponentType are
abstract, and DI itself brings no concrete device type: its only concrete type
of that kind is SoftwareType. DI is meant to be built on. Take the concrete
type of a companion specification for your kind of device instead, for
example MotionDeviceType or ControllerType from Robotics, or derive a type of
your own from DeviceType in the **Modeler** (see
[Start a new model](#start-a-new-model)) and instantiate that. An instance of
DeviceType itself is what `check.png` below shows: an error UA002.

### After a newer version of the types

When a newer version of a companion specification is imported, its types may
declare Mandatory children that older instances lack.

1. Open the **Check** tab and click **Add missing Mandatory children**.
2. The plugin lists what it would add (the first 15 entries, and how many
   more) and asks.
3. Click **Add**. The children are added as a new instance would get them;
   nothing that exists changes. The check then runs again.

![A newer version of a type: Temperature added to ConveyorType in the modeler and applied, Check reports that the instance Conveyor lacks the Mandatory child Temperature (UA003), Add missing Mandatory children asks and adds it, and the instance hierarchy shows Temperature below Conveyor](manual/upgrade.gif)

The same command puts back a Mandatory child that was deleted by hand, which
**Check** reports as UA003; tutorial lesson 2 shows it.

Ctrl+Z does not take the added children back.

### Create an alarm

An alarm the document server raises, as OPC UA Part 9 (OPC 10000-9) describes
it, is an element of the document like any other: an instance of an alarm
class of the UA base library, beside the value it watches. Select the value in
the editor's tree (an element with a `Value` that holds a number or a
boolean), or its `Value` attribute, and click **Create alarm…** beside
**New instance…**. Without a value selected the button is grey, and its
tooltip says why.

| Field | What it means |
|---|---|
| **Kind** | **Above a limit** or **Below a limit** for a number (class ExclusiveLevelAlarmType, with HighLimit or LowLimit); **State (true/false)** for a boolean (class OffNormalAlarmType) |
| **Limit** | the limit, a number of the value's type, with a point or a comma: a whole number within its range for a whole-number value |
| **Normal is** | for a state alarm: the value that is no alarm (`false` for "Magazine empty", `true` for "Online") |
| **Severity** | Info (200), Warning (500), Fault (800), or one of your own from 1 to 1000 |
| **Text** | the alarm's message, proposed from the value's name |
| **Name** | the element's name, proposed as `<value>High`, `<value>Low` or `<value>Alarm` and free under the value's parent |

The alarm comes beside the value, below the same parent, with every Mandatory
child of its class:

```
Drill
 ├ SpindleSpeed               Value 1080
 └ SpindleSpeedHigh           ExclusiveLevelAlarmType
      HighLimit  = 1200
      Severity   = 800
      Message    = Spindle overloaded
      InputNode  → SpindleSpeed
```

InputNode, and a state alarm's NormalState, are properties of DataType NodeId.
An element of your own model has no NodeId yet, so they name their element by
its ID as well: an attribute `refNode` of the AutomationML object reference
types (in the library `AMLOpcUa_ReferenceAttributeTypeLib`). Renaming or moving
the value keeps the alarm working; the document server and **Export NodeSet…**
put in the NodeId the value has there. A value with a NodeId of its own has it
in InputNode's `Value` too. A state alarm's normal value is a property
`NormalValue` below the alarm, which NormalState names.

A document without the OPC UA base library is offered to import it first: the
libraries of the base model come in, nothing else changes. Ctrl+Z does not
take the alarm back; delete the element instead. A document being served gets
the alarm after **Stop serving** and **Serve**; so do changes of its limit,
severity or text, and a value removed from the document.

The document server hangs the alarm below the object above its value, which is
where **Create alarm…** puts its element; an alarm element moved elsewhere is
still served there.

## Checking instances

**Check** on the **Namespaces** toolbar, or **Check again** on the **Check**
tab, compares every element of the instance hierarchies with its UA type. The
generated libraries are not checked. Check looks at structure only: which
children an instance has and how they are linked. Values are not checked; an
empty Value is no finding.

The **Check** tab opens with the result. Its header shows the number of
findings, for instance "Check (3)". The line above the list counts errors and
warnings and names the rules found. The list shows **Severity**, **Rule**,
**Element** and **Finding**. A double click on a finding, or Enter, selects
its element in the editor.

| Rule | Severity | Finding |
|---|---|---|
| UA001 | Error | The element refers to a UA type the document does not contain. |
| UA002 | Error | The element instantiates an abstract type. |
| UA003 | Error | A Mandatory child of the type, inherited ones included, is missing. |
| UA004 | Error | A MandatoryPlaceholder has no child of its type or a subtype. |
| UA005 | Error | An InternalLink points to an interface that does not exist. |
| UA006 | Error | An InternalLink connects reference interfaces that do not belong together (RefClassConnectsToPath, Annex A). |
| UA007 | Warning | An element named like a placeholder (`<Name>`) sits in an instance hierarchy. |
| UA008 | Warning | A VDI 3682 element links to an OPC UA element that does not exist. |
| UA009 | Error | An alarm watches no value: its InputNode names no element with a `Value`. |
| UA010 | Error | The limit of a limit alarm is no number. |
| UA011 | Error | A state alarm watches a value that is no boolean. |
| UA012 | Warning | The value a limit alarm watches is no number (`3,5`); the alarm does not come. An empty value is no finding. |
| UA013 | Error | An alarm's severity is not 1 to 1000. |
| UA014 | Warning | A limit alarm has both HighLimit and LowLimit; the servers watch HighLimit only. |

![The Check tab after Check with one finding: an error UA002 for Plant/Device1, an instance of the abstract DeviceType](manual/check.png)

## Working with a running server

The **Server** tab is arranged by task, from top to bottom: the connection;
the commands (the server's types, taking nodes, binding, values, removing
server addresses); "What to take"; "This document as a server"; then the
server's address space with the details of the selected node and the parts
selected so far. Background: [servers](server.md).

### Connect

1. Enter the endpoint URL in the box at the top, for example
   `opc.tcp://plc:4840`. The list of the box holds the servers used recently.
   Not sure of the address? The magnifier beside the box (**Find servers…**)
   asks a discovery server which servers it knows: the Local Discovery
   Server at port 4840 of a computer, or any OPC UA server about itself. Type
   a host (`plc`), a host and port (`plc:4841`) or a URL; empty asks this
   computer. Pick a server to see its endpoints with their security and the
   users they admit, and **Use** takes the endpoint chosen, or the server's
   discovery URL. A secured endpoint ticks **Secure**; an unsecured one
   leaves it as it is, and the status line says so: with **Secure** ticked,
   **Connect** takes a secured endpoint of that server if it offers one.
   Untick **Secure** yourself to use the unsecured one.
2. For a user login, fill in **User** and **Password**; leave both empty to
   connect anonymously. In a narrow pane they stand on a second line, below
   the endpoint URL. Once connected, the password box is emptied.
3. Leave **Secure** ticked (the default) to connect only to a signed, or
   signed and encrypted, endpoint. A server that offers none is refused
   rather than used unsecured. Untick **Secure** to allow an unsecured
   endpoint. A user name and password are never sent over an unsecured
   connection. **Secure** belongs to the server: unticked for a server and
   connected, it is unticked again when you pick that server's address from
   the list (or its full address matches one there), take it from **Find
   servers**, or connect it with **Connect all**; any other address picked
   ticks it. While you type, **Secure** stays as you set it. Before a connection that is
   neither signed nor encrypted the plugin asks once ("Connect without
   security?"), also for **Add server…** and **Connect all**; **Cancel**
   does not connect, and the status line says so. Where the administrator locked connections without
   security, **Secure** stays ticked and greyed (see
   [For administrators](#for-administrators-lock-and-write-log)).
4. Click **Connect**, or press Enter in the box.
5. The first time, a server's certificate is unknown. The dialog "Trust this
   server?" shows its subject, issuer, validity and SHA-256 fingerprint.
   Compare the fingerprint with the one the server's administrator gives you,
   then click **Trust this certificate**. Exactly this certificate is kept; a
   server that later shows another certificate is asked about again.

![The dialog "Trust this server?" for opc.tcp://127.0.0.1:4840/AMLOpcUa: subject CN=AMLOpcUa NodeSet server, O=AMLOpcUa, issued by itself, valid 2026-11-08 to 2027-11-08, its SHA-256 fingerprint, and the buttons Trust this certificate and Cancel](manual/trust-certificate.png)

The field at the left of the connection band shows the state, for instance
"Connected · signed and encrypted, Basic256Sha256". The plugin asks the
server every five seconds. When it no longer answers (the PLC restarts, a
download runs, a switch reboots, the Wi-Fi is gone), the plugin restores the
connection by itself; nothing has to be clicked and nothing set up again:

- The dot turns orange and the field says "Reconnecting since 10:42:13
  (attempt 4, BadTimeout)", with the status the last attempt failed with. The
  status line says "Connection to … lost; it is being restored. Nothing has to
  be set up again."
- The plugin tries again after one second, then after two, four, and so on up
  to every 30 seconds, as long as the server stays away.
- Once the server answers, the dot turns green again and the status line says
  "Connection to … restored after 37 s; values go on." Values kept live, the
  watched values, the binding check, the limits watched and the events go on
  by themselves: the plugin asks the server whether it still has what was
  subscribed, and subscribes anew what the server lost meanwhile (also after
  the PLC restarted and forgot the session). The dot turns green only when the
  server has every subscription again; one the server does not take yet (a
  PLC still starting) keeps the dot orange and is tried again. Until then no
  value is passed on, so a value of another node cannot slip in when the
  restarted PLC numbers its namespaces differently. The values are sent anew,
  and alarms still open are asked for again.
- A node the server refuses (a download removed it, or its namespace comes
  only with an online change) is asked for again every 30 seconds and watched
  from when the server has it.
- While the connection is being restored, a command that needs the server
  (browsing, reading, writing) says so at once instead of waiting.
- Connecting to the same server again meanwhile (for instance at another
  address) replaces the connection being restored. **Disconnect** stops the
  attempts; the PLC keeps the lost session until its timeout (60 seconds)
  and counts it among its sessions until then.
- A new session is made only with the same server: when another server
  answers at the address (another ApplicationUri, a second machine with the
  same IP address), or the server shows another certificate than before (or
  one this computer does not trust), the dot turns red and the status line
  says "Another server answers at the address of …" or "The certificate of …
  changed"; the plugin does not try again. Connect again to use that server
  or to check its certificate.

The log (**Log** in the status bar) names each loss with the status the server
or the network gave (BadSecureChannelClosed, BadTimeout …), each failed
attempt, every subscription made anew, and how long the server was away.

The plugin creates its own client certificate. A server that admits only
known clients may need its administrator to trust that certificate before
the connection succeeds; which file to hand over is said in
[Connect an existing plant model to a PLC](#connect-an-existing-plant-model-to-a-plc).

### Several servers at once

A line often has a PLC for each station, and its model binds values to all of
them. While connected, the button **+** beside **Disconnect** (**Connect one
more server…**) asks for the address, **Secure**, the user and the password
of one more server and connects it as well; the servers connected stay. A
server connected already is not connected twice: the same address, or the same
ApplicationUri with the same certificate (one server reached by two names). A
server whose certificate is not known (one without secured endpoints) counts as
another server when its address differs.

Two PLCs of a series, loaded from one TIA Portal project, often give their OPC
UA servers the same ApplicationUri. Both are connected, but a binding names its
server by the ApplicationUri and cannot tell them apart: the bindings naming it
belong to the one connected first, which is read and written; the other gets
none of them. The status line and the log say so: "… and … both call themselves
…". Give the PLCs different application names (in TIA Portal, the name of the
OPC UA server of each CPU), then connect again. Disconnecting the first does not
hand the bindings to the other unasked: a question asks whether the values bound
to that name are to be read from and written to the other now. Said no, they go
to no server, and the status line says so; connecting the first again later does
not take them back from one they were given to. **Write model values to the
plant…** on a server not chosen so is refused with a text that says why.

From the second server on, the connection band shows a dot for each server,
with its name and address: green while it answers, orange while its connection
is being restored (with the time it was lost and the attempt), red when it
was not restored (another server, another certificate). A
click on a dot selects the server in the address space, its cross disconnects
that server alone. **Disconnect** ends every connection. The address space
holds a node for each server, with that server's Objects folder and Views
below it. A node shows and acts on its own server: its details and value,
**Write value…**, **Call method…**, **History…**, binding and taking it.

The values run on every server connected, each binding on the server it
names: **Keep document values live**, **Read values into document**,
**Watch** (a node of any server), **Check bindings**, the limits watched and
the events. From the second server on, the lists Watched, Bindings, Limits
and Events show a column Server. A server connected or disconnected while
values are live is taken in or let go; the check and the limits read their
bindings anew.

A binding that names no server (no ServerInstanceUri, from an older document
or typed by hand) belongs to the server while it is the only one. With
several servers it belongs to none, so no value is read twice or written into
the wrong plant.

The plugin remembers for each server it connected where it was reached,
whether secured, and as which user; the password is never stored. When the
document's bindings name servers that are not connected, the status bar
offers **Connect all (n more servers in the document)**. It connects a server
it connected before, and that needs no user, without asking, secured or not as
it was then; it finds it by the server's name or, for a binding that names only
an address, by that address. For the others one window asks for address,
**Secure** (ticked), user and password; untick **Secure** for a server that
offers no secured endpoint, such as the practice plant. When the document
describes a server, an element with the attributes `ServerInstanceUri` and
`EndpointURL` (or `DiscoveryURL`) after BPR 007, its row comes with that
address filled in, and with **Secure** unticked when its `MessageSecurityMode`
or `SecurityPolicy` says `None`. The window still asks: a description says
where a server is, not that it can be trusted. An address left empty
skips that server. A server is connected secured unless it was connected
without security before; the switch **Secure** of the connection band does
not carry over to the servers of the document.

With several servers connected, the status bar offers **Assign bindings…**
for the bindings that name no server; after **+** or **Connect all** has
connected a server, it opens by itself once for a document. It shows those
bindings in the tree of the model, each with a choice of server. The plugin
asks every server first whether it has the variable: where exactly one has
it and every other says it has not, that one is chosen; where none or several
have it, or a server does not answer, the binding is left open. A part of the model chooses for everything
below it at once. **Assign** writes the ServerInstanceUri into the bindings;
Ctrl+Z in the editor does not undo it, as with every change of the plugin.
A binding changed in the editor meanwhile is left as it is. Connect all does
not take another server that answers at a remembered address for the one the
document names; it says which server answers there.

The commands that act on one whole server (**Bind model**, **Bind from
signal list**, **Write model values to the plant**, **Save bindings as
table**, **Check server**, **Types of the server**) take the server of the
node selected in the address space. With several servers and no node
selected, a small window asks which server; the command then takes the
bindings and values of that server alone.

BPR data variables whose data source has no EndpointURL name no server
either; the status line says how many belong to none while several servers
are connected. Give their data source an address.

### Browse the address space

The tree on the left starts at the server's Objects folder; the server's
Views, if it has any, form a further root "Views". Expand a node to see its
children. Each node shows its node class by the shape of its icon (rectangle
Object, rounded Variable, ellipse Method). A ✓ marks nodes already taken
from this server into the hierarchy named under **nodes into**. F5 reloads
the tree. A node with more than 500 children shows 500 of them and, last,
**Show 500 more of …**: selecting it, with a click or by reaching it with the
arrow keys, shows the next ones.

![The Server tab connected to the MPS 500 example server: MPS500 expanded in the address space, ST10_Distributing and ST30_Processing checked with everything below, ST10_Distributing selected with its details under Node, and both stations under Selection](manual/server-browse.png)

Selecting a node shows its details under **Node**: name, node class, NodeId
(with a button to copy it), BrowseName, the reference that holds it, its type
("not imported" when the document lacks the type's library), and for a
variable its current value, its DataType and, where the server states one
(the property EngineeringUnits), its **Unit**; its name is the tooltip. When
the node is already in the document, **Select** selects its element in the
editor.

The filters in the band "What to take" apply to the tree as well:

- **Leave out properties**: no nodes held by HasProperty;
- **Objects only**: no variables;
- **Show Server object**: the Server object with the server's own diagnostics
  and capabilities, hidden by default;
- **Namespaces: all**: a list of the server's namespaces; only nodes of the
  ticked ones are taken, with what they hold. Nothing ticked takes all.

### Import the server's types

A node taken into the document gets its UA type as class only when the
document holds that type's library. Taking nodes and binding work without the
types; importing them adds the server's libraries to the document. To have
the classes, import the server's types before you take nodes:

1. Click **Types of the server…**.
2. The dialog "Types of the server" lists the server's namespaces with
   **Version**, **Published**, and under **NodeSet** where the NodeSet comes
   from: "published file" when the server offers the NodeSet of the namespace
   as a file, "by browsing" when the plugin has to rebuild it from the
   server's types.
3. Select the namespace and click **Import types** (or double click it).
   **Open in modeler** opens the NodeSet in the **Modeler** tab instead,
   **Save as…** saves it as a file.

A published file is taken as it is if it is a NodeSet of that model alone and
at most 64 MB. A NodeSet rebuilt by browsing lacks what a server does not
expose: Documentation links, Category, SymbolicName, the type dictionaries,
and nodes that no reference leads to. Models the NodeSet requires that no
folder holds are fetched from the server the same way. **Include the
namespace's objects** adds the objects of the namespace, for the modeler or a
file; an import takes only the types, and the objects come in through **Take
into document**.

### Take nodes into the document

Every variable and property of a server becomes an element of its own; a DI
device alone gives 50 to 100 elements. So you choose what to take:

1. Tick nodes in the tree. A ticked node is taken with everything below it,
   down to the depth given. Space ticks the selected node. Methods cannot be
   ticked.
2. A right click on a node says how much to take: **Take the node only**,
   **Take it with its children**, **Take it with everything below**, **Do not
   take it**. **Leave it out of checked parts** excludes a node below a ticked
   one. **Instances of a type below it…** ticks every instance of a type.
3. **Instances of a type…** in the band "What to take" does the same below the
   selected node, or below Objects when none is selected: choose one of the
   server's ObjectTypes or VariableTypes, and the plugin lists the instances
   found, subtypes included, each to be taken with everything below it. Untick
   the ones to leave out.
4. The list **Selection** on the right shows the parts chosen. Its buttons
   remove the selected part or clear the selection. With nothing ticked,
   **Take into document** takes the selected node with everything below it.
5. Set the limits in the band "What to take":
   **depth**: the levels taken below a node taken with everything below it,
   0 for no limit but the node limit (default 3);
   **at most**: the number of nodes taken at once, against taking a whole
   server by accident (default 2000; the value is remembered);
   **nodes into**: the InstanceHierarchy that receives them (default
   `OpcUaServer`).
   A value outside its range is marked red and named when a command needs it.
6. **Count nodes** says how many elements the selection gives, without
   changing the document.
7. Click **Take into document**. While the selection is read, the status line
   counts the nodes found.

The nodes arrive below an element for the server, which carries the server's
`ServerUri` and `EndpointUrl`. It is named after the last part of the
server's ApplicationUri (`NodeSetServer` for the practice plant), or after the
host of the endpoint when the server gives none, with `_2` appended when the
hierarchy holds that name already. The nodes on the way from the Objects (or a
View) folder down to each part become elements too. Every element carries its
NodeId (OPC 10000-83 Annex A) including the server's ApplicationUri, and its UA
type as class where the document holds the type's library. Variables get a
`Value` attribute with the current value. When that attribute has no data type
yet, it gets the XML Schema type of the value: `xs:double` for a Double,
`xs:dateTime` for a DateTime, `xs:string` for a String, a LocalizedText (its
text, without the locale) and a QualifiedName (its name, without the
namespace). An enumeration arrives as its number (`xs:int`), as OPC UA sends
it. An array is written as its elements separated by spaces, without a data
type. A NodeId is written with its namespace URI (`nsu=…;i=…`), since the
index a server gives a namespace holds for one session only. A structure
(ExtensionObject) or a Guid is written as the text the OPC UA stack makes of
it, without a data type. The
editor then selects the server element, and the status line counts the nodes:
added, updated, typed by an imported UA type, linked to a planned element.

**Planned elements.** When the document already models a node, that is, an
element outside the receiving hierarchy carries the same NodeId, the element
taken from the server refers to it: its attribute `refBaseObj`
(AutomationML object reference attribute types) holds the ID of the planned
element. The planned element does not change; the attribute library is added
to the document if it is missing. A node that several planned elements claim
is not linked, and a type that differs between server and plan is reported in
the log. Names are never compared. An element of yours carries a NodeId when
**Bind to element…** gave it one, when it is an instance that **Apply to
document** took from a model in the **Modeler** (such instances keep the
NodeIds of their NodeSet), or when a script wrote one, as
`examples/mps500/plan.py` in the repository does for the MPS 500 plant
structure. **New instance…** gives none.

### Take the same part again

The selection is kept with what was taken, as the attribute `MirrorSelection`
of the server element. **Load kept selection** puts it back into the tree,
with its filters and depth, so the same part can be taken again.

When the hierarchy under **nodes into** already holds what was taken from this
server, **Take into document** asks, in the dialog "Take again":

- **Update it**: values and types are read again and new nodes are added.
  Choose what happens to elements whose node the server no longer has: "keep
  them, list them in the log", "keep them, mark them with NotOnServer" (the
  mark goes when the node is back), or "remove them from the document, after
  asking". Removing asks once more, naming the elements.
- **Take into a new InstanceHierarchy**: the earlier state stays as it is; the
  new hierarchy gets the name with `_2` (`_3` and so on) appended.

### Bind a node to an element

To give an element of your own model the address of a server node:

1. Select the node in the tree.
2. Click **Bind to element…**.
3. Search the element by name or path, select it and click **Bind**. The
   element selected in the editor is chosen already, also when one of its
   attributes is selected: its name is in the search field, so **Bind** or
   Enter binds it.

Or drag the element from the editor's InstanceHierarchy onto the node in the
address space. The node the element would be bound to is marked while you
drag; over a method, outside the address space or without a connection the
pointer shows that nothing happens. Only an InternalElement of the open
document can be bound so; a class from a library cannot.

The element gets the node's address as its `NodeId` attribute (Annex A), with
the server's URI; bound to a variable, it also gets a `Value` attribute, which
reading and keeping values live fill in (before 0.3.1 it did not, and such an
element was never read). When it is bound to another node already, the plugin shows
both addresses and asks before it replaces the binding. The editor then
selects the element. Bound to a variable, the plugin reads it once and the
status line says what the plant has: "'SpindleSpeed' is bound. The plant shows
1183, the model holds 1200." The model's value stays as it is; only where it
is empty or the same, the status names the plant's value alone. When the read
fails, the status says so and the binding stays.

One variable can be bound to several elements, say the spindle speed in the
plant model and in a process model; values kept live go to each of them. The
status line names the elements bound before. **Bind model…** still proposes
each variable for one signal only.

A node bound to elements of the document shows a chain in the address space,
with their number when there are more than one; its tooltip and the node's
details name each element by its path, and clicking one in the details
selects it in the editor. The chain counts elements whose `NodeId` names this
server or none, outside the hierarchy that mirrors the server (those have the
green check); bindings by a browse path or an alias are not counted, as their
node is known only once the server resolves them.

To remove a binding, right-click the node and choose **Unbind from
'…'**, or, with several elements, **Unbind** and one of them or **Unbind
all**. The element loses its `NodeId` attribute and keeps its `Value`; values
kept live let go of it within two seconds. Deleting the `NodeId` attribute in
the editor does the same.

![A plant model of one's own without any OPC UA in it, ProcessingStation with Drill, SpindleSpeed, PartsCounter and Turntable: connected to the practice plant, the drill spindle's Speed is bound to SpindleSpeed and PartsProduced to PartsCounter; SpindleSpeed gets the attributes NodeId and Value, and with document values kept live its Value follows the plant in the attribute details](manual/bind.gif)

### Bind a whole model

**Bind model…** binds all values of a model of your own at once:

![A plant model of one's own without any OPC UA in it, connected to the practice plant: Bind model proposes MPS500/ST30_Processing/MD_Drilling_unit/DV_Drill_spindle/Speed for SpindleSpeed and ParameterSet/PartsProduced for PartsProduced, both sure, and none for Running, Temperature and the turntable; binding gives SpindleSpeed the attributes NodeId and Value, and with document values kept live its Value follows the plant](manual/bindmodel.gif)

1. Connect to the server. To search only a part of it, select an object in
   the address space (a station, say); otherwise the whole server is read.
   The variables' paths begin at the top either way, so the station's name
   counts as when the whole server is read.
2. Select your model's element in the editor, or pick an InstanceHierarchy in
   the dialog. Its values are its elements without elements below them, and
   its elements with a `Value` attribute. Elements taken from a server and
   instances of UA types are not offered: their NodeIds come from the server.
3. Check the table. For each value the plugin proposes the variable whose path
   has the same words: `Drill/SpindleSpeed` gets
   `MD_Drilling_unit/DV_Drill_spindle/Speed`, `Feeder/SensorOccupied` gets
   `GVL/DI_FB_SensorOccupied`.
4. Click **Bind**. Every ticked row binds as **Bind to element…** does: the
   element gets the NodeId and a `Value` attribute.

How the proposals are made:

- The value's own name counts most, its parents' names less. A word few
  variables have counts more than one most have, such as the name of a
  station.
- Names are split into words as they are written: `DI_FB_SensorOccupied` is
  di, fb, sensor and occupied. Short forms and a few German words count as
  the same word: Temp and Temperature, Drehzahl and Speed, ST and Station,
  MD and Module, DV and Device.
- An element of your model that clearly stands for an object of the server
  (ProcessingStation for ST30_Processing) keeps the values below it to the
  variables below that object.
- An element whose name has a word the object found for it lacks, while the
  object's name has a word of its own (ProcessingStation and
  ST10_Distributing, ClampCylinder and DV_Ejection_cylinder), seems to be
  another object: none of the values below it is ticked, and a line above the
  table says so. A word more on one side only is no such difference
  (MainConveyor and DV_Conveyor).
- A number in a name must agree: Motor1 is never bound to Motor2. A value
  whose `Value` attribute has a data type gets no variable of another kind
  (a boolean, a number, a text, a time).
- Each variable goes to one value. An element that has a NodeId already keeps
  it; the table shows it as bound already.

The column **Match** says how sure a proposal is. **sure** and **likely** are
ticked. **check** means another variable fits nearly as well; the row is not
ticked, and the list in the row offers the next candidates. **none found**
means no variable shares a word with the value's own name. Picking a variable
ticks the row; picking **(none)** unticks it.

**Save report…** writes every value with its variable, and the variables no
value got, as a CSV file with semicolons: what the model and the plant do not
have in common.

The search stops after 20000 variables and says so; select a part of the
server to narrow it.

### Bind from a signal list

A signal list from the PLC's or the electrical planning names, row by row,
which signal of the plant belongs where. **Bind from signal list…** (More ▾)
reads one as it is: an Excel workbook (xlsx) or a CSV, of any layout, also
while Excel has it open. A CSV may be in UTF-8, in Windows-1252 as Excel
saves it, or Excel's "Unicode Text"; an Excel 97-2003 workbook (.xls) is
to be saved as xlsx first. Choose
the sheet when there are several, then the column that names the element and
the one that names the variable. The plugin guesses both from a heading
("Element", "Bezeichnung", "Name" ...; "NodeId", "OPC UA", "Variable",
"Adresse" ...) and skips the rows up to it; without one it takes the first
two columns. The columns chosen are kept for the next list: by their heading,
or by their place.

The element may be named by its name or by a path ("Drill/Spindle/Speed",
with or without the instance hierarchy); the variable by a NodeId
(`ns=3;s="DB_Spindle"."Speed"`, `nsu=...;i=1074`), by a path on the server
or by its name. Case does not count. Each row says what it found:

| Note | Meaning |
|---|---|
| found | ticked, bound when you choose Bind |
| bound so already | nothing to do |
| bound to another variable or server | not ticked; ticked, it is bound to this one instead (the same NodeId on another server counts as another variable) |
| bound another way already | an aml-opcua-variable or a BPR DataVariable; not bound a second time |
| no such element, no such variable | the name or path is nowhere |
| several elements, several variables | choose one in the row |
| a row above binds this element | the list binds it twice |
| skipped | an empty cell, or a row of the table below that binds another attribute than Value |

Binding is what Bind model… does: the element gets the NodeId attribute
with the server's ServerInstanceUri, and a Value. The variables are read
below the object selected in the address space, or the whole server; a
path in the list may still begin at the top. A NodeId the list names beyond
them is asked of the server. A browse path or alias already bound counts by
the variable the server resolves it to.

**Save bindings as table…** writes every binding to the connected server
as a CSV file for the spreadsheet on this computer (its list separator, see
below): element (its path), attribute, NodeId, path
on the server, data type and unit. Bind from signal list… reads it back
without asking for the columns, so bindings can be edited in a spreadsheet.

### Connect an existing plant model to a PLC

Your plant model exists, and a PLC or another OPC UA server delivers the
values. Three commands lead there; they differ in where the values land and
how a node finds its element.

| | **Take into document** | **Bind to element…** | **Bind model…** |
|---|---|---|---|
| Where the values land | In a copy of the server's nodes, below a server element in the hierarchy under **nodes into** | In your own elements, where they are | In your own elements, where they are |
| How a node finds its element | By NodeId only: a taken node is linked to an element of yours (`refBaseObj`) when that element already carries the same NodeId (see [Planned elements](#take-nodes-into-the-document)). Names are never compared. | You pick the element for each node | By the words of both paths, proposed and checked in a table (see [Bind a whole model](#bind-a-whole-model)) |
| Effort | One command for many nodes | One dialog per value | One dialog for the whole model |

On the command line, `uaaml bind` does what **Bind model…** does:

```
uaaml bind opc.tcp://plc:4840 plant.aml --model Plant --below /MPS500/ST30_Processing --report binding.csv
uaaml bind opc.tcp://plc:4840 plant.aml --model Plant --apply -o plant-bound.aml
```

It lists each value with its variable and how sure the match is, writes the
report with `--report`, and binds the sure and likely ones only with
`--apply`; without it the document stays as it is. `--model` names an
InstanceHierarchy, or an element below one (`Plant/ProcessingStation`);
`--below` the part of the server to search, as a NodeId or a path of browse
names; the paths it lists begin at the top all the same, so the names above
that part count as when the whole server is searched. Searched below another
station than the model's, it says which element does not seem to be which
object and binds none of their values. A value already bound,
by a NodeId, a browse path, an alias, a BPR DataVariable or an
aml-opcua-variable, stays as it is. A `--below` the server
does not have is an error; nodes that could not be browsed are named, and
`--apply` then binds nothing, as the proposals rest on part of the server.

For a model of your own, bind:

1. Model each value as an element of its own, not as an attribute: a child
   InternalElement, for instance `Motor1/Speed`. An OPC UA variable is a node,
   and the plugin binds elements; an attribute `Speed` of `Motor1` cannot be
   bound. Binding gives the element its `NodeId` and `Value` attributes.
2. Connect to the server. Its types are not needed for binding.
3. For each value: select the variable in the address space, click **Bind to
   element…** and pick the element. **Bind model…** proposes them all at once
   (see [Bind a whole model](#bind-a-whole-model)).
4. **Read values into document** reads them once; **Keep document values
   live** follows every change.
5. Save. The bindings are attributes of the elements and work again in the
   next session, with the same server. Each `NodeId` names its server by the
   `ServerInstanceUri` (the server's ApplicationUri), and reading and keeping
   values live leave out elements whose `ServerInstanceUri` names another
   server.

**From the practice plant to the real PLC.** Bindings made against the
practice plant name the practice plant. Where the PLC has the same nodes, the
same namespace URI and identifier, save a copy with **Copy without server
addresses…** (see [Passing a document on](#passing-a-document-on)), open it and
connect to the PLC: a `NodeId` without `ServerInstanceUri` is read from
whatever server is connected. Where the PLC's nodes differ, bind each element
again; the plugin shows both addresses and asks before it replaces a binding.

Tutorial lesson 4 walks through this with the practice plant. The plugin
also reads two conventions it does not create: AutomationML BPR 007
DataVariables and the sub-attribute `aml-opcua-variable` on an attribute
(see [servers](server.md#addressing-a-node-from-aml)).

**A server that admits known clients only.** Give its administrator the
plugin's client certificate, the file
`%LOCALAPPDATA%\AMLOpcUa\pki\own\certs\AMLOpcUa [<thumbprint>].der`, and ask
for the SHA-256 fingerprint of the server's certificate, to compare it in the
dialog "Trust this server?".

### Read, keep and watch values

| Command | What it does |
|---|---|
| **Read values into document** | Reads the current value of every element bound to this server once and writes it into the document: every element with a `NodeId` and a `Value` attribute, every AutomationML BPR 007 DataVariable and every attribute with an `aml-opcua-variable` sub-attribute. Bindings to another server are skipped: a `NodeId` whose `ServerInstanceUri` names another server, and a DataVariable or `aml-opcua-variable` of another endpoint. A `NodeId` without `ServerInstanceUri` is read from the connected server. |
| **Keep document values live** | The same bindings, subscribed: every change the server reports is written into the document until you click **Stop keeping values live**, disconnect, or close the document. The status line shows the last change. An element you bind, copy or delete meanwhile is followed or dropped within two seconds, and the status line names it ("Live: now also Blinker"); a copy of a bound element gets values of its own, no mirror needed. The document is not saved; Ctrl+S keeps the last values. A value the server reports as Bad (a broken sensor) is not written: the document keeps the value last written, which may be an Uncertain one. An Uncertain value is a value and is written, except UncertainInitialValue, which a server reports before it has measured anything (often 0 just after it started): that counts as Bad. Either is named, with its element and status, in the status line, the log and the list **Not current** below the address space; while a server's connection is lost, its elements are listed there as "stale since …" until it is back. |
| **Watch (view only)** | Shows the value of the selected variable in a list below the tree (**Node**, **Value**, **Unit** where the server states one, **Status** in words as **Not current** says it, with the status code beside it, and a dot: green "good", orange "uncertain (UncertainLastUsableValue)", red "bad (BadSensorFailure)", grey "stale since …" while the server's connection is lost; **Source time**, when the PLC gave the value; **Received**) as it changes. Nothing is written into the document. The button beside it stops watching and clears the list. **Save values…** writes every value the watch received since it started, with the time it arrived, as a CSV file (see below). |

Both bring the unit along where the server states one (the property
EngineeringUnits of the variable) and the `Value` attribute has none yet: it
becomes the attribute's **Unit**, as the editor shows it in the attribute
details (`min⁻¹`, `°C`). A unit your model gives already stays. Taking nodes
into the document does the same for the variables it takes.

Live values, the binding check, the limits and the watch share what they ask of
the server: a node watched by several of them is one monitored item, and a
binding changed adds or removes items instead of subscribing everything anew.
A PLC that allows few monitored items (an S7-1500 about 1000 in all) so takes
600 bound values with limits as 600, not 1800. Items no list wants any more are
removed on the server also when a list ends while the connection is being
restored, and a removal the server did not take is tried again at the next
change. A list that starts while the connection is lost gets no value from before
as if it were current. A node the server still refuses
is named with the reason, in the lists and in the status line of live values:
"the server allows no more monitored items", "not on this server", "no right to
read", "only over a secured connection". A refused node is asked for again every
30 seconds, so it comes once another client frees room on the PLC.

A structure (an UDT of a PLC, the date and time DTL of an S7) is shown field by
field, JSON-like, in the invariant culture:
`{"Running":true,"Mode":1,"CycleCount":42,"LastCycleEnd":{"YEAR":2026,…}}`.
The plugin loads the server's structure types the first time one arrives (once
per connection; a reconnect keeps them). Structures that arrive while the types
load wait, each node with its latest value only, and are then read again in one
request: a PLC with hundreds of UDTs gets one read, not one per value. A
structure whose type the server does not describe shows "(structure not
decoded)" in the lists; the attribute in the document keeps its last value. An
array of texts keeps each text whole: one with a space is in quotes. A structure
is not written as a whole: **Write value…** says so; write its fields where the
server has them as variables of their own.

A namespace that an online change of the PLC program adds while connected is
taken up when a binding names it: the plugin reads the server's namespaces once
more before it says "not on this server".

**Save values…** keeps what a variable did while it was watched. The file has
one row per value received, in the order they arrived:

```
Time;Node;NodeId;Value;Unit;Status;Quality;Source timestamp (UTC)
2026-11-24T10:00:00.000+01:00;Speed;"nsu=http://hsu-hh.de/UA/MPS500/;i=1035";1200,5;min⁻¹;Good;good;2026-11-24T09:00:00.000Z
```

**Quality** is good, uncertain or bad; **Source timestamp (UTC)** is when the
source (the PLC, the sensor) gave the value, in ISO 8601 UTC, empty where the
server does not say. Both are the last columns, so a spreadsheet that reads
the columns before by position finds them where they were.

Times are ISO 8601 with the offset to UTC. The list separator and the
decimal sign are those of Windows' regional format, as the spreadsheet on the
same computer reads them: semicolon and comma for German (above), comma and
point for English (US). Cells holding the separator are quoted, a text that
starts like a formula (`=`, `+`, `-`, `@`) gets an apostrophe so it stays
text, and the file is UTF-8 with a byte order mark, so the units stay intact.
A value with an Uncertain status is kept with its status; only a Bad one has
no value. The plugin keeps the last 100000 values and says how many older ones it dropped.
Stopping the watch clears them; disconnecting does not, so they can still be
saved.

When no element of the document is bound to the connected server, both say so
and how to change it: take its nodes into the document, or bind an element.
Values bound to another server are left out and counted; values the server
cannot read or does not have are counted and named in the log.

A NodeId given as a browse path or an alias is resolved by the connected
server when values are read or kept live. How the conventions of addressing a
node from AML differ: [servers](server.md#addressing-a-node-from-aml).

### The history of a value

Many servers keep what a variable was (OPC 10000-11, Historical Access).
Where they keep it is their business: some PLCs keep a short history
themselves, in a plant it usually lies in a historian or a database whose
server offers it. **History…** in the right click menu of a variable, and
the button **History…** in the node details, read it from the connected
server. The details grey the button out when the server keeps no history
for the variable (HistoryRead is not in its AccessLevel); the menu asks the
server when clicked and says so in the status line.

The window reads the last 10 minutes at first, counted with the server's
clock (its Server/ServerStatus/CurrentTime): when the server's clock and
this computer's differ by more than a minute, the line below says by how
much, and the log too. A server whose clock is not set, or that does not
answer within five seconds, leaves this computer's clock. **today** begins
at this computer's midnight. **last hour**, **today** and
**from … to …** (local times as `2026-11-26 10:30`, the first before the
second) read another time. A
curve shows numbers, and booleans as steps; texts and other values are
listed only. The table holds time (local), value and status, the newest
first. At most 10 000 values are read; the line below says when there are
more. A server that stops partway with an error leaves the values it gave
before; the line below says it stopped and names the status code. A value
the server gives without any time is left out and counted there.
**Save as CSV…** writes them with the time in ISO 8601 UTC, as
**Save values…** does; a history the server stopped partway, or with values
left out for want of a time, says so in the last lines of the file, after an
empty line. A read that fails as a whole on a later page (a timeout, the
connection lost) keeps the pages before and is shown as stopped too.

A history held by another server than the PLC's, a historian with NodeIds
of its own, is not read yet.

The practice plant keeps a history while it simulates, for the last two
hours: a value that changed every five seconds at most, one that stays once
a minute, and every value a client writes.
History… belongs to the feature Watch (see [Choose the
features](#choose-the-features)).

### Check the bindings

Whether each element hangs on the right signal is seen best at the plant:
trigger a signal and look which element reacts. **Check bindings** (More ▾)
watches every value bound to the connected server, below the element
selected in the editor or all of them, in the list **Bindings** below the
address space. The columns are the tick, the element, the variable (its
browse path), the value now, the time of its last change and how often it
changed since the check began. The first good value of each is where it
stands, no change. A binding that cannot be resolved (a malformed NodeId, a
browse path or alias the server does not know) has a row too, at the end:
"not resolved", and why where its variable would be.

A row whose value changes lights up for a moment and moves to the top. A
value that changes all the time (a counter, a cycle time, a noisy measured
value) shows by its count; once it changed more than three times it stays
where it is, so it does not push away the signal just triggered. A value
that turns bad shows "bad" and the server's status in red; an Uncertain one
shows its value in orange with "(uncertain)", its status as the tooltip. The
column **Source time** says when the source gave the value. While the
server's connection is lost the values turn grey with "(stale since …)" until
it is back. The words are there for a screen reader too, not only the colour.

The tick is yours: the plugin never sets it. **Only unchecked** hides the
rows ticked already, the line above the list counts them. Clicking a row
selects its element in the editor, where a wrong binding is put right as
usual; the list follows a binding changed meanwhile, and that row loses its
tick. **Start again** counts every change from zero and keeps the ticks.
**Save…** writes the list as CSV with the server, the time and each
row's server and status, a simple record, not a commissioning protocol.
The row's server comes after the status: its name where several are checked,
the address otherwise, empty for a binding of none of them; a value is
written as the server gave it (`0012` stays `0012`, long integers keep every
digit), with the decimal sign of the spreadsheet. Excel itself turns `0012`
into `12` when it opens the file; the file is right, import it as text to
keep the zeros. The last two columns are **Quality** and **Source timestamp
(UTC)**, as in **Save values…**; **Quality** is "stale" for a value whose
connection was lost, and empty for a binding never read. **End** closes the list;
disconnecting or opening another document ends it too.

Nothing is written into the document. The check belongs to the feature
Watch.

### Watch limits

A model may say what a value is allowed to be: an attribute's constraint
gives a minimum and a maximum (OrdinalScaledType, both included, or one
required value) or the values allowed (NominalScaledType), and **Create
alarm…** writes a limit or state alarm on a value. While the plugin is
connected, it checks every value bound to the server against these limits,
by itself; a document without limits subscribes nothing. A constraint of
free text (UnknownType) is not checked, nor is an alarm the servers could
not raise.

The list **Limits** below the address space shows once limits are watched;
its header counts the limits out now. A value out of its limit puts its row
first and the status line says so: "Limit out: Plant/ST30/Spindle/Speed =
3150, allowed 0 to 3000." The columns are the time it went out, the
element, the value now (red while out), the limit, the state ("out", or
"back at" and the time) and how often it went out since the watch began.
Listed are the limits that were out, and those whose value is not judged
now: without a valid value or stale (added at the end). The line above
says how many are watched and, while any is not judged, how many have no
valid value and how many are stale, so "none out" is never said of a
value nobody can see. A value out already when the watch begins went out then. An
Uncertain value is judged and marked: "out (uncertain)". A Bad value judges
nothing, nor does UncertainInitialValue (no value measured yet): the state says "no valid value" with the server's status. A value
that cannot tell (a text for a range) changes nothing. While the server's
connection is lost the state says "stale since …" until it is back. The
column **Source time** says when the source gave the value.

Clicking a row selects its element in the editor. **Save…** writes the
rows as CSV with the server and the time, each row with its server and the
value as the server gave it, and **Quality** and **Source timestamp (UTC)**
last, as **Check bindings** does (empty for a limit never read, "stale" while its connection is lost). Limits and bindings changed in
the plugin or the editor are followed within two seconds. Disconnecting or
opening another document ends the watch. Nothing is written into the
document or the plant: an alarm made with **Create alarm…** is raised only
where the plugin serves the document itself; against a PLC it shows here.
The watch belongs to the feature Watch.

### Write a value, call a method

Both act on the running server at once: a PLC may move the plant. Use them
only on a plant you may change.

**Write value…** writes into the variable selected in the address space. The
dialog shows its data type and its value now, and where the server states
them its unit (EngineeringUnits), its EURange and InstrumentRange (OPC 10000-8),
and the limits the document sets for a bound element (the constraints
**Watch limits** knows). Type the new value and click **Write**. The plugin
checks the text against the data type before anything goes to the server:

| Data type | Type |
|---|---|
| Boolean | `true` or `false` (`1`, `0`) |
| SByte to UInt64 | a whole number within the type's range |
| Float, Double | a number, with a point or a comma: `1.5`, `1,5`; one beyond the type is refused, not written as Infinity |
| an enumeration | the number of the value, as the node details show it |
| String, LocalizedText | the text as it is |
| DateTime | ISO 8601 only, such as `2026-11-24T10:00:00Z` or `2026-11-24`; without a zone it is taken as UTC. `01.02.2026` is refused rather than guessed |
| Guid, ByteString | a GUID; Base64 |
| an array | the elements separated by spaces: `0 10 2.5`; an element with spaces, or an empty one, in quotes, a quote in it doubled: `"Line 1" "Line 2" ""` |

The dialog shows the value now in the same form, so it can be written back
unchanged; a Byte array shows its numbers, not Base64. Structures and
matrices cannot be typed in. A variable the server lets you
only read (its AccessLevel or UserAccessLevel without CurrentWrite) is not
offered for writing; the status line says so.

A value outside the EURange, the InstrumentRange or a limit of the model is
not refused (a plant may need it), but asked about a second time: "5000 1/min
is outside the EURange 0 to 3000 1/min. Write it anyway?" names each range and
the unit; **Cancel** keeps the dialog open. Each element of an array is
checked. `NaN` and infinite numbers lie outside every range. A range a PLC
leaves unset (0 to 0) is not judged. When the ranges cannot be read, the dialog
says so in red: the value is then not checked against them. The dialog shows
the unit the server states; where an element of the document bound to the
variable gives another unit (its attribute's `Unit`, compared by UNECE code,
else as text), "Unit in the model: mm, not the plant's m" says so. A limit of
the model is shown in its own attribute's unit, not the server's. When no answer
comes (the request timed out, the connection broke), the value may be on the
plant: the status line says "No answer from the server … the value may have
reached the plant" and what the variable reads now, where the server answers.
Every write, call
and acknowledgement goes into the [write log](#the-write-log); when the log
cannot be written, nothing is sent and the status line says why. When the server refuses the
value, the status line shows its status code, such as `BadTypeMismatch` or
`BadUserAccessDenied`. A server that admits only known users needs the user
name of one allowed to write (see [Connect](#connect)).

**Call method…** calls the method selected in the address space on the
object above it. The dialog has a field for each input argument, with its
data type and description, typed as for writing. **Call** shows the server's
answer below: `Done: Good` and the output arguments, or the status code the
server refused with (`BadNotImplemented` for a method the server declares but
does not run, `BadInvalidArgument` naming the argument). The dialog stays open
for another call; **Close** ends it.

The practice plant lets the speeds of its drives be written (the variables
`Speed`, revolutions per minute). They move as the other values do until
you write one; a written speed stays, as a parameter of a PLC does, until the
practice plant starts again. It has no methods of its
own. To try calling one, its published NodeSets offer the methods of a file: below the Server
object (tick **Show Server object**), `Namespaces`, a namespace, then
`NamespaceFile` with **Open** (mode `1`), **Read** (the handle Open gave, and a
length) and **Close**.

### Write the model's values to the plant

The model often holds the values a plant is to run with: speeds, limits,
recipe parameters, planned in engineering. **Write model values to the
plant…** (behind **More ▾** on the **Server** tab) puts them on the PLC in
one go, after showing them beside the plant's.

The values are those **Read values into document** reads, in the other
direction: below the element selected in the editor, or every bound value of
the document when none is selected. Bindings to another server are left out.
The table shows for each the element, the variable, the value in the model
and in the plant, and a note:

| Note | Ticked | Why |
|---|---|---|
| (none) | yes | the plant holds another value and takes the model's |
| same | no, can be ticked | the plant holds the model's value already; `1200` and `1200.0` are the same for a Double, and a value **Read values into document** wrote is the same as long as the plant holds it |
| read only | cannot be | the server lets the variable only be read, as a measured value |
| no value in the model | cannot be | the element's `Value` is empty |
| the reason, such as "'many' is not a whole number." | cannot be | the model's text is no value of the variable's type; the forms are those of **Write value…** |
| another element bound to it holds another value | cannot be | several elements bound to one variable hold different values, also where one of them is no value of the variable's type, which the row then says too: which one the plant is to get is yours to settle in the model |
| the variable cannot be read | cannot be | the server has no such variable, or the binding names a namespace it lacks, with the status code |
| the plant's value cannot be read | no, can be ticked | the server knows the variable but answered the read with its status code |
| outside the EURange 0 to 3000 1/min (or the InstrumentRange, or the model's limit) | no, can be ticked | the model's value lies outside a range the server states or a limit the document sets (NaN and infinite numbers always); tick it to write it all the same |
| unit differs: model mm, plant m | no, can be ticked | the attribute's `Unit` is not the unit the server states (EngineeringUnits): the number would mean another quantity |

The column **Unit** shows the unit the server states. When the ranges could not
be read, a red line above the table says the values are not checked against
them.

While the window is open the status line says how many of the values
differ from the plant's. The line below counts what will be written.
**Write** asks once, "Write 4 value(s) to ST30 (opc.tcp://plc-st30:4840)?",
naming how many of them lie outside their range or in another unit, and below
how many each element gets (`Plant/ST30/Drilling: 3`, at most eight lines),
then writes the ticked rows
in their order; a PLC may act on each at once. With **Stop at the first
refusal** (on by default) each value goes to the server alone, and nothing
after a value refused is sent. Without it the values go together, the first
alone, then ten, then a hundred in each request, which is faster for many
values. While it writes, the line below counts them and **Cancel** becomes
**Stop**: it stops between two requests, the values being written still get
their answer. Each value has its own two rows in the write log. The
window then stays open, compares again and notes for each row written
`written` or why the server refused it (`refused: the server does not let it
be written`, or its status code), `no answer (BadRequestTimeout): may have
reached the plant` for a value whose answer was lost (the column **In the
plant**, read again, shows what it holds now), `not sent: the connection to
the server was lost` for a value that never went out, and `not attempted` for
those left. A connection lost while writing stops it: the line below says
"Stopped: the connection to the server was lost" (or "the server gave no
answer", where values only got no answer) and counts the values
without an answer and those not sent apart from those refused. Where the plant
cannot be read again then, it says so, and the column **In the plant** keeps
what it showed before: read it back once the server answers. The line
below and the status line say how many were written, refused and not
attempted, and why it stopped; closed without writing, that nothing was
written. While the window is open the status line says how many values differ
and how many are in conflict or hold no value. Nothing in the document
changes.

### The write log

Every value written, method called and alarm acknowledged from this computer
leaves two rows in `%LOCALAPPDATA%\AMLOpcUa\audit\writes-YYYY-MM.csv`: one
before it goes to the server and one with the server's answer. A crash or a
lost connection in between still leaves the first, so a write that may have
reached the plant is never missing. The two rows of one write share an `Id`
and stand in the same file (the row after follows its row before, also into
last month's file). **Write model values** leaves two rows for each value.
Programs of this Windows session (several editors, `uaaml`) take turns through a
named mutex, so rows never mix. **Settings ▾ › Open write log** opens the folder. `uaaml` writes no
values into a plant.

| Column | Holds |
|---|---|
| `TimeUtc` | when, in UTC, ISO 8601 (`2026-12-02T10:42:13.125Z`) |
| `Id` | the same for the two rows of one write |
| `Phase` | `before` (sent next) or `after` (the answer came) |
| `Action` | `Write`, `Call` or `Acknowledge` |
| `WindowsUser` | the Windows user (`DOMAIN\user`) |
| `OpcUaUser` | the user of the OPC UA session, or `anonymous` |
| `Endpoint`, `ServerUri` | where it went: the endpoint URL and the server's ApplicationUri |
| `SecurityMode`, `SecurityPolicy` | the session's security: `SignAndEncrypt` and `Basic256Sha256`, or `None` |
| `NodeId` | the variable, method or alarm, in the `nsu=` form |
| `Object` | for a call, the object the method was called on |
| `DisplayName` | the node's name; for an alarm, its condition |
| `OldValue` | the value read just before writing, as AML writes it; empty for calls and acknowledgements, and when the server gave no good value |
| `NewValue` | the value written; for a call the arguments (`Factor=2`); for an acknowledgement the comment |
| `Status` | empty before; after, the server's status code (`Good`, `BadUserAccessDenied`); `Unknown (BadRequestTimeout): may have reached the plant` when the answer was lost (a timeout, a closed channel or connection); `Not sent (the session was closed)` when it never went out |

The file is comma separated (RFC 4180) and UTF-8 for every language, so a
spreadsheet in German opens it with **Data › From Text/CSV**. A text that
starts like a formula gets an apostrophe in front, as in the plugin's other
CSV files. Rows are only added: the plugin and `uaaml` never roll the file away
or delete it, and remove nothing from it. When the file of the month is open in
a program that holds it against writing (a spreadsheet), the rows go to
`writes-YYYY-MM.2.csv` and so on. When no row can be written at all (the folder
is not writable, the disk is full), nothing is sent to the plant: the status
line says "Nothing was written: the write log cannot be written". The log is
not part of **Save diagnostics…**: it may hold values of the plant, and you
decide whom to give it.

### For administrators: lock and write log

An administrator switches commands off for every user of a computer with
`%PROGRAMDATA%\AMLOpcUa\policy.json` (usually `C:\ProgramData\AMLOpcUa\policy.json`;
give users read access only):

```json
{
  // Engineering station of line 2: reading and binding only.
  "allowWrite": false,
  "allowCall": false,
  "allowAcknowledge": false,
  "allowInsecure": false,
  "allowNetworkServe": false
}
```

| Key | Locks when `false` |
|---|---|
| `allowWrite` | **Write value…** and **Write model values to the plant…** |
| `allowCall` | **Call method…** |
| `allowAcknowledge` | **Acknowledge…** of an alarm |
| `allowInsecure` | connections without security (MessageSecurityMode None). In the plugin **Secure** stays ticked and greyed for every server, one on this computer too, also in **Add server…** and **Connect all**: a server that offers no secured endpoint is not connected, and the status line says why. The practice plant offers secured endpoints and is reached; **Present** connects to the practice plant it started without security. `uaaml --insecure` and programs using the library still connect without security to this computer (`localhost`, `127.0.0.1`, `::1`): whatever listens there is trusted, including a gateway, a tunnel or a port forward on this computer that carries the traffic on to another one |
| `allowNetworkServe` | **to the network** for the document server, the live values page and the Asset Administration Shell, and `uaaml serve --network` |

A key left out is allowed; without the file everything is. The plugin reads the
file when the editor starts, `uaaml` at each run; the log names what it locks.
Locked commands are greyed with the tooltip "Locked by your administrator
(policy.json)"; where the file itself is at fault, the tooltip and the status
line say what ("Locked: policy.json has an unknown key 'allowWrites'"). The
library itself refuses a locked write, call or acknowledgement, so no other way
around the greyed commands of this product writes anyway; code using the library
can add locks, never take one away.
Comments and a comma after the last entry are allowed. A file that cannot be
read (no JSON, no access, also where its folder may not be listed) locks all
five, and so does a key the plugin does not know (`allowWrites`): whoever put
the file there wanted restrictions, and a typing error must not open them
silently. A key whose value is neither `true` nor `false` locks its action.

The lock is a guard rail for this product, not a security boundary: a user may
run another OPC UA client that ignores it. What a user may change on the plant
is decided by the plant's user rights.

Use both. The
[write log](#the-write-log) lies in each user's profile and the user can delete
it; where the record must be kept beyond the user's reach, collect the files
centrally (a logon or backup script). More in [security.md](security.md).

### Check the server against its types

Does the PLC implement the companion specification it claims? **Check
server** checks the instances of the server against the types they name:
below the node selected in the address space (an Object or a Variable,
itself included), or the whole server without its own nodes (the Server
object). Nothing is taken into the document, and the server's types need not
be imported: the plugin reads them from the server. The findings go to the
**Check** tab, as those of **Check** do:

| Rule | Severity | Finding |
|---|---|---|
| SV001 | Warning | A node has no type definition. |
| SV002 | Error | A node is an instance of an abstract type. |
| SV003 | Error | A Mandatory child its type, a supertype, or its parent's declaration declares is missing. |
| SV004 | Error | A child is of another NodeClass than declared. |
| SV005 | Error | A child is of another type than declared, and not of a subtype of it. |
| SV006 | Error | A variable holds another data type than declared, and not a subtype of it. |
| SV007 | Error | A MandatoryPlaceholder has no child of its type or a subtype. |

The line above the list names the server and how many nodes were checked. A
check stops after 20000 nodes and says so; select a part of the server to
check the rest. A node reached on two ways is checked once. The practice
plant has no findings. On the command line: `uaaml check-server <endpoint>
[--below <node>] [--limit <n>]`, which ends with exit code 1 when there are
errors, for a script or a pipeline; a `--below` the server does not have, or
one that is no object or variable, is an error too.

### Before and after

Before work on the plant (new parameters, a conversion, commissioning) **Server › More ▾ › Before
and after…** keeps the state of every bound value: **Keep the state now…** reads them from the
servers connected and saves them as a JSON file. Afterwards **Compare with a state…** reads them
again and lists every binding: *changed* first, then *added* (bound now, not then), *missing*
(bound then, not now), *not read* (the server did not give a good value) and *same*. A binding is
one value of one element at one node; an element bound to another node since is missing there and
added here. Numbers are equal within the tolerance given (0: exactly), texts without case;
**Only what differs** hides the same ones. **Save comparison…** writes the list as CSV in the
notation of your spreadsheet (its list separator and decimal sign), for the commissioning report;
each line names the node and the status before and after.

The state is kept only when every server connected answered; bindings no server connected reads
are not in it, and the message says how many. What makes a comparison doubtful is said in red
above the list: a server that did not answer, bindings read by no server then or now (they show as
added or missing), a state cut short, other servers than then, or a state kept of another
document. Reading can be cancelled; while it runs the buttons wait.

### Station profile as PDF

**Server › More ▾ › Station profile as PDF…** makes a profile of the element selected in the editor
(an attribute selected: its element; nothing selected: the first top element), to print or to file
with the plant's documentation. Each page shows an element: its name, path, role, class and ID, its
description, its properties (attributes with a value that are not bound) and its bound values with
unit, node and the limits and alarms the document sets for them. **A page for each element below
that holds bindings** gives a line a page per station; it is ticked when two or more hold
bindings. What the selected element holds itself (its own bound values and properties) then gets a
page of its own, first. The foot counts the stations ("Station 2 of 5"); a station with many
bindings goes on over more than one sheet. Bindings no server connected reads are counted in the
notes on the last page. **With the values read now** (only with a server connected) reads the bound values below
the element and puts each beside its binding; the foot of each page says when and from which
server. Without a server the profile is made all the same, without values.

The PDF is printed by WebView2, which the modeler uses too. Where its runtime is missing, the
profile is saved as a web page next to the file asked for, to print from a browser.

### Asset Administration Shell

**Server › More ▾ › Asset Administration Shell…** writes the bindings below the element selected as
Asset Administration Shells, a shell per station as the station profile cuts its pages: an Asset
Interfaces Description (IDTA 02017, 1.1) of the OPC UA variables with endpoint and node, a submodel
BoundValues with the values (read now with **With the values read now**, a server connected), and an
Asset Interfaces Mapping Configuration (IDTA 02027) from each variable to its value, so that an
AAS runtime keeps the values live. **Mapping (AIMC)** chooses its version: 1.0, which FA³ST, the AASX
Package Explorer and nodered-dmp read, or 2.0, the newest, which AAS-Camel-DMP reads (as of November
2026); the tooltips say so. **Save…** writes an AASX package or, with the extension .json,
the AAS environment as JSON. What could not be done as asked (a server not connected, a binding
without a node) is said below. **Serve live** serves the shells as an AAS repository for reading
(AAS API, Part 2) at the base address shown, with the values read at each request, until you stop
it or close the editor; it needs a server connected. Details in [aas.md](aas.md).

### Live values as a web page

**Server › More ▾ › Live values as a web page…** shows the bound values of the open document as a
page a browser opens, on a tablet beside the plant for instance. **Start** serves it at the port
given (48480 unless changed); the window lists its addresses with **Copy** and **Open**. The page
asks for the values every two seconds, each read from the server its binding names, as
[an assistant reads them](assistant-pipe.md); a value the server reports as bad is shown in red.
Nothing can be changed from the page.

By default only this computer reaches the page (127.0.0.1). **To the network** lets tablets and
other computers reach it too, at this computer's name and addresses; Windows may ask once whether
the editor may take connections. Every address carries a key (`?t=…`): without it the page shows
no values, only a line that the key is missing. The key keeps chance visitors out, it is no
password: whoever has the address sees the values. The page runs until you stop it or close the
plugin; a new start makes a new key. Tablets asking within a second share one reading of the
values, so more tablets do not mean more load on the servers; a new start at a port that is
taken keeps the page that runs.

### Check the security of a server

How is the server secured? **Server › More ▾ › Check security** asks the server for the
endpoints it offers (GetEndpoints) and reads from them how it is secured: the security mode and
policy of each endpoint, the users it admits, and its certificate. Nothing is logged in, so a
server can be checked before you connect to it and trust it: without a connection the address
typed is checked (`plc1` or `plc1:4840` is enough, as for **Find servers**), with one the server
connected (with several, the one of the node selected, or the one you choose). The findings go to
the **Check** tab:

| Rule | Severity | Finding |
|---|---|---|
| SEC001 | Error | An endpoint offers no security (mode or policy None). |
| SEC002 | Warning | An endpoint signs but does not encrypt. |
| SEC003 | Error / Warning | An endpoint or a user token uses Basic128Rsa15 (deprecated and insecure, error) or Basic256 (deprecated, warning), as OPC 10000-7 marks them. |
| SEC004 | Warning | The server admits anonymous users. |
| SEC005 | Error | A password or issued token would travel where neither the channel encrypts (mode not SignAndEncrypt) nor the token's own policy does. A token without a policy of its own uses the endpoint's (OPC 10000-4, 7.42). |
| SEC006 | Error | The server's certificate has expired or is not valid yet. |
| SEC007 | Warning | The server's certificate expires within 30 days. |
| SEC008 | Warning | The certificate is signed with SHA-1 or MD5, or its key is short: fewer than 2048 bits for RSA, fewer than 256 for an elliptic curve. |
| SEC009 | Warning | The certificate does not name the server's ApplicationUri. |
| SEC010 | Warning | The certificate does not name the host the server was reached at. Hosts are compared as the OPC UA stack compares them: case does not matter, `plc1` matches `plc1.plant.local`, `localhost` matches 127.0.0.1. |
| SEC011 | Error | No endpoint encrypts with a current policy (Basic256Sha256, the Aes policies, the ECC policies). A policy the check does not know counts as no current one. |
| SEC012 | Warning | A certificate of the server could not be read. |
| SEC013 | Error | The server listed no endpoints. |

Every certificate the endpoints show is checked, so a server with an RSA and an ECC certificate
gets both looked at. A discovery server answers with its own endpoints; the line above the list
says so, and to check a server it knows, type that server's address.

The line above the list names the endpoints and says how long the certificate is valid and
whether it is self-signed (allowed, but every client has to trust it on its own). **Save
security report…** writes it all as a Markdown file, to keep with the documentation of a plant.
The check reads what the server says about itself; it does not test its trust lists, its users,
the network or the software it runs. Its findings can feed into a risk assessment as the Cyber
Resilience Act and NIS2 ask for one; the report is not a conformity assessment.

### Certificates of this computer

**Settings ▾ › Certificates…** shows the certificates the plugin's OPC UA client keeps in
`%LOCALAPPDATA%\AMLOpcUa\pki`:

- **Trusted servers**: each one you trusted when Connect asked about it. Beside it, how long
  it is valid (expired ones in red) and the known servers whose host it names: the recent
  addresses, the servers connected, the practice plant. **Remove…** takes the trust back; at
  its next connection the server is asked about again, with its fingerprint.
- **Refused servers**: certificates the client turned down. **Trust** moves one to the trusted
  ones; compare its SHA-256 fingerprint first. Trust is offered only for a certificate valid
  now. A certificate issued by a CA also needs its issuer trusted, or connecting still fails.
  The issuers a server sends along are listed as *issuer (CA)* and never trusted here: that
  would trust every server they issued a certificate. The client keeps a copy of every server
  it refused, also of one you then trusted; such a copy is not listed again.
- **This computer**: the client's own certificate, made at the first connection. A server that
  admits only known clients refuses this computer until its administrator trusts it:
  **Export…** saves it as a `.der` file to hand over (the public part only, never the key).

Choosing a certificate shows what it says: subject, issuer, validity, application URI, the host
names and addresses it names, the key, the SHA-256 fingerprint and the file. **Open folder**
opens its folder in Explorer. The client reads `.der` and `.pem` files only; a file it cannot
read (locked, or no access) is named in the line at the bottom.

### Events and alarms

Below the address space, beside the watched values, the tab **Events** lists
the events and alarms of the connected server. They are received from
connecting on; **Settings ▾ › Receive events after connecting** turns that off,
and **More ▾ › Receive events** starts it for one connection. When the plugin
starts receiving, it asks the server for the alarms already active
(ConditionRefresh), so they are in the list at once.

![The practice plant connected: the tab Events lists its alarms, drill spindle overloaded, robot controller offline and magazine empty, each with time, source, severity, message and state; one is selected and acknowledged with the comment "Spindle checked, load back to normal", and its row turns to active, acknowledged](manual/alarms.gif)

```
   Time      Source         Severity  Message              State
 ● 10:41:12  DV_Drill_spindle   800  Drill spindle overloaded  active, unacknowledged
 ● 10:40:55  DV_Magazine_…      500  Magazine empty            active, acknowledged
 ○ 10:39:40  DV_Drill_spindle   800  Drill spindle overloaded  inactive, acknowledged
             Connected to AMLOpcUa NodeSet server
```

Each change of an alarm is a row of its own, the newest first: the list is the
history of the alarms. A full dot is an active alarm, an empty one an alarm
that went; the dot's colour follows the severity. An event that is no alarm
says "event". The source's tooltip is its NodeId; the message's tooltip is the
comment of an acknowledgement, with the user who gave it.

- **Only open alarms** shows each alarm once, in its last state, while the
  server retains it: while it is active or not acknowledged. Only the alarms
  of the current connection count: one seen before may have closed meanwhile,
  or belong to another server.
- **Severity from** hides the events below 200, 500 or 800.
- The list keeps 10000 rows; older ones go, and the status line says so once.
- Disconnecting ends receiving, not the list: connecting again, to the same
  server or another, adds a row "Connected to …" with the server's name, and
  the rows go on below it.
- A new alarm from severity 500 on is told in the status line, which a screen
  reader reads out.
- A server that sends no events says so in the status line.

**Acknowledge…** acknowledges the selected alarm. It is offered for the newest
state of an alarm that is not acknowledged. The dialog names the alarm, its
source, since when and its severity, and warns that the controller gets the
acknowledgement at once; the comment is optional, Escape cancels. For an
active alarm it says since when it is active, for another when it last
changed. The
acknowledged state comes from the server as a new row. When the alarm changed
meanwhile, the server refuses, and the status line says "The alarm has
changed; select it again."

**Save events…** saves every row, the oldest first:

```
Time;Server;Source;Severity;Message;State;Comment;User;Condition;EventType;EventId
2026-11-19T09:41:12.000Z;AMLOpcUa NodeSet server;DV_Drill_spindle;800;Drill spindle overloaded;active, unacknowledged;;;"nsu=http://hsu-hh.de/UA/MPS500/;s=Alarms/SpindleOverload";"nsu=http://opcfoundation.org/UA/;i=9482";…
```

Times are UTC. The server is named by its application name, never by its
address, so a file passed on names no computer. The state is in fixed English
words (`active, unacknowledged`, `event`, `connection`), whatever the language
of the plugin. Separator, numbers and the guard against formulas are those of
**Save values…**.

- **As a CSV file**: where you choose.
- **As an attachment of an element**: the file goes beside the document, named
  `<document>.events-<yyyyMMdd-HHmmss>.csv`, and the element selected in the
  editor (or the topmost one; **Element…** chooses another) gets an
  ExternalInterface of the class ExternalDataReference
  (AutomationMLInterfaceClassLib) that names the file, with MIMEType
  `text/csv`. Each save adds a new one. Beside an `.aml` document the file is
  named relative to it: pass it on with the document. For a container
  (`.amlx`) this is preselected, and the file goes beside the `.amlx`; when you
  save the container with Ctrl+S, the AutomationML Editor offers to take the
  file in ("Select external data", **Add as part**). Keep it ticked there, and
  the container holds the history. Until then the interface names the file by
  its full path, which names your folder; unticked, it keeps that path. The
  editor tells a plugin no path for a container; the plugin reads it from the
  editor's window, and where that fails (a later editor may hide it) the file
  goes to `%LOCALAPPDATA%\AMLOpcUa\attachments`.

### A plant to practise on

The plugin brings a plant to connect to: the MPS 500 learning factory of the
Helmut Schmidt University on DI, with stations, modules, devices and a state
machine per station ([examples/mps500](../examples/mps500/README.md)).
**Practice plant** beside **Connect** starts it as an OPC UA server on this
computer, with moving values, and puts its address into the endpoint box; it
takes the next free port when another server holds 4840. Clicking it again
stops it, and so does closing the editor.

1. Click **Practice plant**, then **Connect**, and trust its certificate.
2. **Types of the server…**, choose `http://hsu-hh.de/UA/MPS500/`, **Import
   types**.
3. Tick `MPS500` or one station, **Take into document**. The drives with
   their speeds lie one level deeper than the default depth 3: set **depth**
   to 5 first to have them too.
4. **Keep document values live**: cycle times, counters and, with depth 5,
   spindle speeds move in the document. Select one in the editor's tree and
   click its attribute `Value`; the attribute details show it change.

The plant raises four alarms: the drill spindle of ST30 overloaded (speed above
1200, severity 800), the magazine of ST10 empty (its sensor true, 500), the PLC
of ST30 loaded (above 57 %, 200) and the robot controller of ST40 offline (800).
The values they watch move slower than the others (a wave of two minutes, a
change every minute), so each alarm comes about every one to two minutes and
stays long enough to be acknowledged. They hang off their objects by
HasCondition, not in the plant's hierarchy: **Take into document** takes what it
took before.

No network and no command line is needed. The plant's NodeSet lies in the
plugin's folder `examples` (see
[Where the plugin keeps its files](#where-the-plugin-keeps-its-files)), in the
repository in `examples/mps500`. The command line tool serves the same plant
with `uaaml serve --nodeset <folder>\MPS500.NodeSet2.xml --simulate`. The
document itself can serve as a plant too (next chapter); the tutorial's fifth
lesson does that.

## Serving the document as an OPC UA server

The document server also raises the alarms of the document
([Create an alarm](#create-an-alarm)); see below.

The band "This document as a server" on the **Server** tab starts an OPC UA
server whose address space is the document's instance hierarchies. Clients can
then be tried against the engineering model before the plant exists.

1. Check the port under **port** (default 48400).
2. Tick **simulate values** if the values should move.
3. Leave **with types** ticked to serve instances of UA types as instances of
   their types (see below).
4. Tick **to the network** only if other computers must reach the server.
5. Click **Serve**.

The status line says how many nodes are served and where, for instance
"Serving 42 node(s) of this document at opc.tcp://127.0.0.1:48400/AMLOpcUa,
to this computer only." When the plugin is not connected to a server, that
endpoint is filled into the connection box, so **Connect** reaches the
document server at once (trust its certificate the first time). **Stop
serving** ends it; closing the document, opening another or closing the
plugin ends it too.

![The Server tab while the document is served with simulated values: the button reads Stop serving, port and options are locked, the two stations taken into the document carry a check mark in the address space, and the status line says "Serving 112 node(s) of this document at opc.tcp://127.0.0.1:48400/AMLOpcUa, to this computer only"](manual/serve.png)

![A plant model with values served with simulated values: the plugin connects to its own document server and watches SpindleSpeed, Running, Temperature and PartsProduced as they swing, toggle and count, the watch list showing their units °C and min⁻¹; the details of SpindleSpeed show the unit min⁻¹ the CAEX Unit gave it](manual/serve.gif)

What is served:

- each InstanceHierarchy is a folder below Objects;
- an element whose class is a UA VariableType becomes a Variable, one whose
  class is a UA ObjectType an Object; an element without a UA class becomes a
  Variable when it carries a `Value`, with children or without, an Object otherwise;
- with **with types**, an element whose class is a UA type is an instance of
  that type: its TypeDefinition is the type's NodeId (the Annex A NodeId of
  its class). The types come along: the plugin loads the NodeSets of their
  models, and of the models those require, from the bundled ones and the
  folders it knows (**Settings ▾ › NodeSet folders…**, the models it fetched),
  and serves their types, with their instance declarations, encodings and
  namespace metadata, below Types. The instances a model declares itself,
  such as DI's DeviceSet, are not served: below Objects are the document's
  elements only. Each model is offered as the NamespaceFile of its namespace,
  so another AMLOpcUa can take the types with **Types of the server…**. The
  status line names the models; a model whose NodeSet is nowhere is named
  too, and instances of its types are served as plain objects;
- an element without a UA class, and every element without **with types**,
  is a BaseObjectType or a BaseDataVariableType, held by HasComponent. A
  property is served the same way, so a client sees no HasProperty and no
  PropertyType;
- elements with an Annex A NodeId keep it, except NodeIds of the namespace of
  the UA base model; the others get a NodeId from their path in the namespace
  `urn:amlopcua:document`. Where two elements carry the same NodeId, such as a
  planned element and the element taken from the server that refers to it,
  the first in the document keeps it and each further one gets the string
  NodeId `<identifier>#2` (`#3` and so on) in the same namespace;
- values come from attributes named `Value`, typed by their AttributeDataType;
  other attributes are not served. A plant model whose values sit in
  attributes of other names is served as a tree of objects without values;
- a `Value` with a unit (the **Unit** of the attribute in the editor's
  attribute details) gives its variable the property `EngineeringUnits`, as
  OPC UA states units. Units of the UNECE list are recognised by their
  symbol (`°C`, `mm`, `min⁻¹`; upper and lower case matter), by a plain-text
  spelling (`1/min`, `rpm`, `m2`, `Nm`, `%`), by their code (`CEL`) or by
  their name (`degree Celsius`); any other unit is served as written;
- nothing is writable and no method is offered.

The command line tool does the same with `uaaml serve <doc.aml> --types`
(`--search <folder>` for NodeSets elsewhere). To serve a model as the NodeSet
it was, with its own instances, export it (see
[Exporting as a NodeSet](#exporting-as-a-nodeset)) and serve that file with
`uaaml serve --nodeset`. In OPC UA terms, what you get is described in
[AutomationML for OPC UA developers](aml-for-opcua-developers.md).

The nodes are those of the document when serving starts. Their values follow
the document: a value changed in the editor reaches the served node after a
short pause, and subscribed clients see it. Added or removed elements need a
restart; the plugin says so once.

With **simulate values**, the served values move as a running plant's would:
every half second each number swings on a slow sine (30 seconds) around the
document's value, by a fifth of it (by 10 around zero); counters (whole
numbers whose name ends in Count or Produced, such as CycleCount and
PartsProduced) count up from it by one about every five seconds; booleans
toggle every five seconds; texts stay. The document keeps its values; a value
edited there becomes the new middle, or for a counter the new start.

**This computer only (default).** The server listens on 127.0.0.1, offers the
unsecured endpoint besides the secured ones and admits every client. Only
programs on this computer reach it.

**To the network.** The server listens on every address under the computer's
name, offers secured endpoints only (Basic256Sha256 and newer, Sign and
SignAndEncrypt), and admits only clients whose certificate you trusted. A
client it refused appears under **Clients…**: tick it to admit it from its
next connection, untick a trusted client to drop it. Anonymous sessions stay
allowed, so the client certificate is the whole access control. The tick
**to the network** is not kept: every editor session starts with the server
for this computer only.

**A client on another computer, UaExpert for example:**

1. Tick **to the network** and click **Serve**. The status line names the
   endpoint, `opc.tcp://<computer name>:48400/AMLOpcUa`. The first time the
   server is offered to the network it makes itself a new certificate for
   that name; the log says so.
2. Windows may ask whether the AutomationML Editor may accept connections.
   Allow it for the network you mean. Without that prompt, an administrator
   opens TCP port 48400 in the Windows firewall.
3. In the client, add the server by that endpoint. When the other computer
   cannot resolve the computer name, use its IP address in the URL. Choose a
   secured endpoint (Sign or SignAndEncrypt, Basic256Sha256) and trust the
   server's certificate in the client.
4. The first connection is refused: the server does not know the client yet.
   Click **Clients…**, tick the refused client, and connect again.

## Passing a document on

A document with nodes taken from a server says where the server is: the
server element carries `EndpointUrl` and `ServerUri`, every NodeId a
`ServerInstanceUri` (which usually holds the host name), and a server element
after BPR 007 or DIN SPEC 16592 `EndpointURL` and `DiscoveryURL`. Elements
you bound by hand carry the `ServerInstanceUri` too. Before you pass the
document on:

1. On the **Server** tab, in the band "This document as a server", click
   **Copy without server addresses…**. It needs no connection.
2. Choose where to save the copy; the plugin proposes
   `<name>-without-addresses.aml` beside the document.

The copy lacks these addresses, in every instance hierarchy; the open
document stays as it is. What a node is known by (namespace URI and
identifier), links to planned elements, how a server is secured, and the
libraries all stay. Without `ServerInstanceUri` a binding names no server, so
in the copy **Read values into document** and **Keep document values live**
read every `NodeId` from whatever server is connected. A host name can also
sit in a value or a description; the log names every place in the instance hierarchies where one still
appears, names of elements included (a server element is often named after
its host); these places are not changed. The libraries that **Types of the
server…** brought are neither changed nor searched, and their namespace URIs
can hold a host name. Look at both before you pass the copy on. The plugin
never writes credentials into a document.

## UAFX Descriptors

A UAFX Descriptor (OPC 10000-83) passes the model of an OPC UA FX
AutomationComponent from one engineering tool to the next: an AML container
with the document, a manifest that names it, the files you attach, and your
digital signature. The receiver sees whether anything changed after you
signed, and decides whether to trust you.

![An OPC UA FX AutomationComponent saved as a UAFX Descriptor: identifier urn:hsu:mps500:processingstation, version 1.0.0.0, OPC UA FX 1.00.04 read from the document, the manual attached, a new certificate HSU Institute of Automation; the check finds it valid and trusted, the receiver's check too, and after a line of the manual is changed it reports DX009: the file was changed after it was signed](descriptor.gif)

**Save as a Descriptor.** On the **Namespaces** tab, **More ▾ › Save as
UAFX Descriptor…** asks for:

- the **identifier**, a URI that names this Descriptor and no other, such as
  `urn:hsu:mps500:station1`;
- the **version**, up to four numbers (`1.0.0.0`);
- the **OPC UA FX version** it adheres to, read from the document's OPC UA FX
  AML library. A document without one is not an OPC UA FX information model,
  as Part 83 asks of a Descriptor; the dialog says so, and the check warns;
- **attachments**: manuals, pictures, anything that helps to use the
  component. An attached Descriptor (`.amlx`) is embedded as one;
- the **certificate to sign with**: one the plugin keeps, one of your
  Windows certificate store, or a `.pfx` file (**From file…**). **New…** makes
  a self-signed certificate under the name you give, valid for three years;
  its key stays in your Windows profile. Everyone who checks your Descriptors
  sees that name.

**Save…** asks where to write the file and checks it right away; the findings
go to the **Check** tab. The open document stays as it is.

**Check a Descriptor.** **More ▾ › Check a UAFX Descriptor…** opens
an `.amlx` and checks it without the editor opening it: the manifest, the
Root AML files, which files are related to what, and every signature with its
certificate. The line above the findings names the Descriptor, its version,
its attachments and who signed it when, and whether the signature is valid
and trusted. The rules (DX001 to DX017) are listed in
[descriptor.md](descriptor.md#the-check). A signature counts as valid only
when nothing else is wrong with it: a file it does not cover, an entry beside
the files, a key too short or a certificate not for signing all make it not
valid.

A valid signature by a certificate nobody trusts yet is an error (DX015), as
Part 83 asks. **Trust signer…** above the findings shows the certificate with
its SHA-256 fingerprint; it is offered only for a valid signature. Compare that fingerprint with the one the sender tells you
another way, by phone or in person, before you trust it: anyone can sign a
Descriptor with a certificate of any name. Descriptors you sign yourself count
as trusted.

On the command line, `uaaml descriptor create`, `check` and `certificate` do
the same.

## Diagrams

The **Diagram** tab draws a UA type or an instance of one in the notation of
OPC 10000-3. Background: [diagram](diagram.md).

1. Pick what to draw in the list: instances appear as "instance …", types as
   "type …". The search box before it filters the list; Enter takes the first
   entry. Picking an entry draws it. From the details of a namespace, a double
   click on a type draws it too.
2. **depth** sets the levels drawn (1 to 10, default 3); **Show** draws
   again. A picture is cut at 300 nodes, and the line below it says
   "truncated".
3. Zoom with the slider or Ctrl and the mouse wheel; **Fit** fits the picture
   into the view.
4. A click on a shape selects its element in the editor. A double click draws
   the shape's type; for a type, its supertype.
5. **Export SVG…** saves the picture as SVG.

For a type the diagram shows its instance declarations, inherited ones
included, as an instance of the type would hold them; for an instance, its
children.

| Shape or mark | Means |
|---|---|
| rectangle | Object |
| rounded rectangle | Variable |
| ellipse | Method |
| shaded shape | ObjectType or VariableType |
| one stroke across the line | HasComponent |
| two strokes across the line | HasProperty |
| two filled heads | HasTypeDefinition |
| two hollow heads (at the supertype) | HasSubtype |
| open head | other hierarchical reference |
| filled head | non-hierarchical reference |
| M, O, MP, OP, E | ModellingRule: Mandatory, Optional, MandatoryPlaceholder, OptionalPlaceholder, ExposesItsArray |

![The Diagram tab with DI's ConfigurableObjectType drawn at depth 2: the shaded type, its Mandatory folder SupportedTypes and the OptionalPlaceholder <ObjectIdentifier>](manual/diagram.png)

State machines are drawn as state charts in the page that
**Documentation…** writes, by `uaaml diagram --state-chart`, and in the
modeler while a machine is built; the **Diagram** tab draws the tree of what
a type holds.

## The Modeler tab

The **Modeler** tab holds the graphical modeler
[NodeSet.js](https://github.com/HamiedNabizada/NodeSet.js). It draws OPC UA
types and instances in the notation of OPC 10000-3 Annex C and edits NodeSet
files: types, instance declarations with ModellingRules, method arguments,
DataTypes, values, references and instances. It edits NodeSets, not the
document: the document gets the result through the same import as every other
NodeSet. Background: [modeler](modeler.md).

The modeler starts the first time the tab is shown. The plugin's toolbar
above it holds the list of the document's namespaces with **Edit**, a field
for a namespace URI with **New model**, **Open NodeSet file…** and a button
to reload the modeler. The modeler's own toolbar holds **Apply to document**,
**Save NodeSet**, **Undo**, **Redo**, while a diagram is shown **Reset
layout** and **Export SVG**, then **Model** and **Checks**; at its right end
the tick **Types of required models** lists the types of the models the
model builds on as well.

![The Modeler tab with the MPS 500 model opened: its ObjectTypes on the left, StationType drawn on the canvas with its ParameterSet and state machine, the node editor on the right, and the toolbar with Apply to document and Save NodeSet](manual/modeler.png)

### Edit a model of the document

1. Choose the namespace in the list of the plugin's toolbar and click
   **Edit**, or click **Edit in the modeler** in the details of a namespace.
2. The plugin looks for the NodeSet file the namespace was imported from, in
   the modeler's models folder, its copies of imported NodeSets, the NodeSet
   folders, what it fetched from the OPC Foundation, the Cloud Library and
   servers, and the NodeSets it brings along, and opens it with every NodeSet
   it requires.

When the file is not found, the status line says so. This only happens for a
namespace imported before version 0.3.0 from a folder the plugin does not
search: import it again, or open the file with **Open NodeSet file…** (see
[Where the plugin keeps its files](#where-the-plugin-keeps-its-files)). The UA
base model is built into the modeler and is not edited there.

**Open NodeSet file…** opens any NodeSet file; the models it requires come
from its own folder and the NodeSet folders.

### Start a new model

1. Enter the namespace URI of the new model in the field (it proposes
   `http://example.org/MyModel/`) and click **New model**.
2. In the modeler, **+** beside a group of types (ObjectTypes, VariableTypes
   and the others) adds a type of that kind, **+ machine** beside ObjectTypes
   a state machine type; children are added from the context pad of a shape.
3. **Model** shows version, publication date and the models in use; there the
   model can load DI or another NodeSet file (**Load a NodeSet file…**) to
   build on.
4. **Checks** lists what the modeler finds wrong in the model.

### Apply the model to the document

Click **Apply to document** in the modeler's toolbar. The plugin keeps the
NodeSet in its models folder and imports it into the document like any
NodeSet: the libraries of the namespace are replaced unless the document holds
a newer publication. The modeler counts the model as unchanged only once the
import worked; a failed import reaches the modeler as a warning.

When the model holds instances, the dialog "Instances of the model" asks where
they go, every time:

- **Into 'IH_…'**, named after the last part of the namespace URI (for
  `http://example.org/MyPlant/` it reads **Into 'IH_MyPlant'**): an
  InstanceHierarchy of their own. Every Apply replaces it, with the same IDs;
  the rest of the document stays as it is.
- **Below '…'**, naming the element selected in the editor: the instances are
  added to what that element holds, with IDs of their own, on every Apply.
  Select an InstanceHierarchy or an element in the editor first; without a
  selection this choice is not available.
- **Not at all**: only the types are taken; the instances stay in the NodeSet.

**Take** follows the choice; **Types only** takes no instances.

![The dialog "Instances of the model" after Apply to document: the model holds one instance, MPS500; the choices Into 'IH_MPS500', Below the selected element (off, nothing selected in the editor) and Not at all](manual/instances-after-apply.png)

### Save and unapplied changes

**Save NodeSet** in the modeler's toolbar opens a save dialog of the plugin
and writes the NodeSet file.

"Modeler *" in the tab header means changes that are neither applied nor
saved. **Edit**, **New model**, **Open NodeSet file…**, reloading, and **Open
in modeler** from the server's types ask before they drop them. Changes in the
modeler's node editor that were not taken over yet (arguments, fields, a
structure value) are asked about before another node is selected, and before
Apply and Save. Diagram positions are kept in the NodeSet and survive the way
through the document.

The modeler also keeps an unsaved model in its own storage. When one is left
from an earlier session, it offers **Restore** or **Discard**.

## Exporting as a NodeSet

**Export NodeSet…** on the **Namespaces** toolbar writes a NodeSet. The
dialog "Export as OPC UA NodeSet" offers two modes:

- **The document**: instances, classes and libraries by the rules of the
  AutomationML/OPC Foundation working group (AML-UA-XSLT, the successor of
  OPC 30040), with documented deviations that fix evident errors of those
  rules. OPC UA models that the import put into the document come out as AML
  classes in UA, not as the UA nodes they were.
- **An imported OPC UA model, as it was**: the types, DataTypes,
  ReferenceTypes, methods and objects that Annex A put into the document,
  written back as UA nodes with their NodeIds. Choose the namespace in the list
  below it. This mode is not a standard; it is the inverse of Annex A. What
  Annex A leaves out, such as Documentation and type dictionaries, does not
  come back, unless **Settings ▾** › **Additions to Annex A** was on when the
  model was imported and is on when it is exported: then the document carries
  it and the export reads it back. The export reads only the additions the
  document records; with the switch on, a model imported without it is
  written as with the switch off, and a note in the log says so (the status
  line counts it).

  Instances you made with **New instance…** come along with new NodeIds of
  the model, in whatever InstanceHierarchy they are (`OpcUaInstances`,
  `Plant` …), when their type is one of the chosen model. At the top of the
  model's own hierarchy (`IH_<name>`, see [Apply the model to the document](#apply-the-model-to-the-document))
  an element is written whatever its type. An instance of another model's type
  elsewhere, such as an object of the UA base model in `OpcUaInstances`, is
  not written; the log names it, and the status line counts the notes.

Click **Export…**, choose the file (the plugin proposes a name ending in
`.NodeSet2.xml`), and the status line says how many nodes it wrote. The export
works for CAEX 2.15 and CAEX 3.0 documents.

In the first mode the export also notes what it cannot carry over as the
document has it: a class, element or interface whose class lies in a library
the document neither holds nor references, what a RoleRequirements holds
(its attributes and interfaces are not written), a value that does not fit its
data type (such as `ToDo` in an `xs:double`, which is written without value),
and a document without FileName. The log names each element, and the status
line counts the notes; `uaaml export` prints them as `note:` lines. Correct
the document where a note names a defect of your own, such as a wrong value.

![The dialog "Export as OPC UA NodeSet" with the second mode selected and the namespace http://opcfoundation.org/UA/Machinery/ chosen in the list](manual/export.png)

A tool that loads a NodeSet of the first mode needs the AML base types
(`Opc.Ua.AMLBaseTypes.NodeSet2.xml`), and, when the document uses the
AutomationML base libraries without holding them, the AutomationML standard
libraries (`Opc.Ua.AMLStandardLibraries.NodeSet2.xml`). Both lie in the folder
`nodesets` of the installed plugin (see
[Where the plugin keeps its files](#where-the-plugin-keeps-its-files)).

The first mode exports every library of the document, also the OPC UA
models an import put there, as AML classes. A document with the UA base model,
DI and one instance came to about 220,000 nodes in 240 MB. The export has no
option to leave libraries out, and **Remove…** refuses a namespace while
elements use its types, so a plant model typed by UA classes always comes out
with them. To get an imported model back as it was, use the second mode; to
give a client the plant's structure and values, serve the document (see
[Serving the document as an OPC UA server](#serving-the-document-as-an-opc-ua-server)).
What a server makes of the result, in OPC UA terms:
[AutomationML for OPC UA developers](aml-for-opcua-developers.md).

Background: [export](export.md) for the rules and deviations,
[round trip](roundtrip.md) for what survives the way out and back. Options
such as a fixed publication date or output identical to the stylesheets are
available on the command line (`uaaml export`).

## AutomationML editions

The plugin works with documents of AutomationML Edition 2.1: CAEX 3.0 with
the SuperiorStandardVersion "AutomationML 2.x" (written "AutomationML 2.1",
and by some tools "AutomationML 2.10"), or none. A line above the tabs names
the edition of the open document: "AutomationML Edition 2.1".

- **Edition 1** (CAEX 2.15): the line names it, and the plugin offers a CAEX
  3.0 copy (see [CAEX 2.15 documents](#caex-215-documents)).
- **Another edition**, such as Edition 3, which references by ID: the line
  becomes a warning, "AutomationML Edition 3.0 (currently not supported)" (a
  CAEX version of no edition is named by it, "CAEX 3.1 (currently not
  supported)"), and the plugin leaves the document alone. None of its
  commands reads or changes it; connecting to a server, browsing, watching,
  writing values and calling methods still work. Open a document of Edition
  2.1 to work with it. Live values and the document server of the document opened
  before stop.

The command line refuses a document of another edition with exit code 1 and
says which edition it is. How the plugin tells the editions apart:
[aml-editions.md](aml-editions.md).

## CAEX 2.15 documents

The OPC UA libraries need CAEX 3.0. When the open document is CAEX 2.15, the
**Namespaces** tab says so, and **Import NodeSet…**, **Companion specs…**,
**Cloud Library…**, **New instance…** and **Link VDI 3682…** are not
available. **Export NodeSet…** works for CAEX 2.15 documents too.

1. Click **Save a CAEX 3.0 copy…**.
2. Choose where to save the copy; the plugin proposes `<name>_CAEX3.0.aml`.
   The conversion is that of Aml.Engine, the AutomationML e.V. library for
   CAEX documents that the editor is built on.
3. Open the copy in the editor and import there.

The editor does not let a plugin replace its open document, so the plugin
writes a copy. On the command line, `uaaml import --into` converts a CAEX 2.15
document on its own.

## Linking VDI 3682 process descriptions

A Formalised Process Description (VDI/VDE 3682) and an OPC UA model can live
in the same document: the process from the FPB plugin, the devices from an
OPC UA import or a running server. **Link VDI 3682…** connects them:

| From (VDI 3682) | To (OPC UA) | Attribute on the process element |
|---|---|---|
| TechnicalResource | the Object that represents the same resource | `refOpcUaObject` |
| ProcessOperator | the Method whose call executes the process | `refOpcUaMethod` |

1. Click **More ▾ › Link VDI 3682…** on the **Namespaces** toolbar.
2. Under **Relation**, choose "TechnicalResource to UA object" or
   "ProcessOperator to UA method".
3. Select the element under **VDI 3682 element** and its counterpart under
   **OPC UA element**, and click **Link**.
4. Repeat for further pairs; **Links in this document** lists them all.
   **Close** ends the dialog.

VDI 3682 elements are recognised by a class path or role ending in
`FPD_TechnicalResource` or `FPD_ProcessOperator`, as the FPB plugin writes
them; OPC UA elements are elements typed by an Annex A class. The attributes
are object references of the AutomationML object reference attribute types;
the first link adds their libraries to the document. **Check** reports a link
whose target is gone (UA008). Background: [VDI 3682](vdi3682.md).

## The command line tool uaaml

Most of what the plugin does can also be done without the editor, with the
command line tool `uaaml`, for scripts and tests. Only in the plugin: binding
a node to an element, keeping values live in a document, removing a
namespace, and taking a NodeSet's instances with **Apply**. The plugin
package brings the tool as its converter: `uaaml.exe` in the plugin's folder
`converter`, which runs on .NET 8 or newer. The folder's path holds the
plugin's version, so it changes with every update, and it is not on the PATH.
Call the tool by its full path, for instance in PowerShell:

```powershell
& "$env:APPDATA\AutomationMLEditor\PlugIns6\Aml.Editor.Plugin.OpcUa.0.6.0\lib\net8.0-windows7.0\converter\uaaml.exe" help
```

or add that folder to the PATH. `dotnet <folder>\uaaml.dll` runs the same
tool. This manual and the other documents write `uaaml` for it. In the
repository it is built with the .NET SDK:

```bash
dotnet run --project dotnet/OpcUaAml.Tool -- help
```

`uaaml help` lists every command with its options. Connections to servers are
secured by default; `--insecure` allows an unsecured endpoint.
`--accept=<sha256>` trusts the server certificate with that SHA-256
fingerprint for one run, as the error of a first try or the plugin's dialog
"Trust this server?" shows it (colons optional); any other unknown certificate
is still refused. The pin forgives only that the certificate is unknown (or
its issuer missing): one that is expired, names another host or whose
revocation cannot be checked is still refused. `--accept` alone trusts whatever
certificate the server shows
and is refused together with `--user`, whose password would go to it.
`uaaml` obeys the administrator's [policy](#for-administrators-lock-and-write-log)
as the plugin does. `--user <name>` logs in;
the password comes from the environment variable `AMLOPCUA_PASSWORD` or is
asked for, never given on the command line. `cloud` logs in to the UA Cloud
Library instead: its password comes from `UACLOUD_PASSWORD`, an API key from
`UACLOUD_API_KEY`; with `--user` and neither of them set, the password is
asked for.

| Command | What it does | Background |
|---|---|---|
| `info` | Model, version and required models of a NodeSet, and which of them cannot be found | [import](import.md) |
| `import` | Converts a NodeSet by Annex A into a new document, or with `--into` into an existing one | [import](import.md) |
| `convert` | Converts a NodeSet by Annex A into a document of its own and describes the result beside it; the plugin converts this way | [import](import.md) |
| `types` | Lists the UA types of a document | [instances](instances.md) |
| `instantiate` | Creates an instance with its Mandatory, chosen Optional and placeholder children | [instances](instances.md) |
| `check` | Checks instances against their types | [instances](instances.md) |
| `upgrade` | Adds the Mandatory children that updated types now declare | [instances](instances.md) |
| `export` | Writes a document as NodeSet, or with `--annex-a-inverse` an imported model as it was | [export](export.md) |
| `browse` | Lists the children of a node of a running server | [servers](server.md) |
| `read` | Prints the current values of nodes, given by NodeId or by a path of BrowseNames | [servers](server.md) |
| `watch` | Prints the values of nodes as they change, until Ctrl+C | [servers](server.md) |
| `nodeset` | Lists a server's namespaces, or fetches and imports the NodeSet of one | [servers](server.md) |
| `mirror` | Takes nodes of a server into a document | [servers](server.md) |
| `snapshot` | Reads the current value of every bound element | [servers](server.md) |
| `aas` | Writes the bindings below an element as Asset Administration Shells (AASX or JSON), with the values read from a server or the document's | [AAS](aas.md) |
| `serve` | Serves a document, or with `--nodeset` a NodeSet with its types, as an OPC UA server | [servers](server.md) |
| `clients` | Lists the clients the document server (with `--nodeset` the NodeSet server) refused or trusts, and trusts or drops one | [servers](server.md) |
| `strip-addresses` | Writes a copy of a document without server addresses | [servers](server.md) |
| `doc` | Writes the HTML documentation of an imported model | [README](../README.md) |
| `diagram` | Draws a type or an instance as SVG, with `--state-chart` a state machine | [diagram](diagram.md) |
| `link` | Links a VDI 3682 element to an OPC UA object or method | [VDI 3682](vdi3682.md) |
| `descriptor` | Writes the document as a signed UAFX Descriptor, checks one, or makes a certificate to sign with | [Descriptors](descriptor.md) |
| `opcf` | Searches and downloads the NodeSets the OPC Foundation publishes | [import](import.md) |
| `cloud` | Searches, downloads and publishes models in the UA Cloud Library | [import](import.md) |
| `design` | Exports, compiles and imports ModelDesign files | [ModelDesign](modeldesign.md) |
| `roundtrip` | Sends models through both mappings and back and reports what survives | [round trip](roundtrip.md) |
| `compare` | Compares the class libraries of two documents, or two NodeSets as graphs | [round trip](roundtrip.md) |

Exit codes, also listed at the end of `uaaml help`: 0 when the command is
done; lines starting with `note:` on the error output are notes, not
failures, so `import` and `export` exit with 0 when they warn. 1 on an error,
and when what the command looks for is found: `info` a required model it
cannot find, `check` an error in an instance, `compare` a difference,
`roundtrip` a chain that broke off, `descriptor check` an error in the
Descriptor. 2 when no command is given. A NodeSet sent
through `roundtrip` without `--inverse` goes back by the AML-UA-XSLT rules,
which keep no Methods, DataTypes or ReferenceTypes; `roundtrip` says so in a
note.

## Assistants (AML MCP server)

An assistant that works with the [AML MCP server](https://github.com/hsu-aut/AMLMcp)
(Claude Desktop, Claude Code or another MCP client) can ask what the bound values of
the open document show now: "What does ST10 show?" Its tool `get_bound_values` asks
the plugin, and the plugin reads the values fresh from the servers connected, each
binding from the server it names, also while **Live values** is off. The document is
not changed. Without the plugin, or while it is not connected, the tool lists the
bindings from the file with the value last saved, and says so.

- Only the editor that has this very file open answers, and only to your own Windows
  user. With the same file open in two editors, the one that opened it first answers.
  A document never saved, or opened from an AMLX container, cannot be asked.
- A server that has not answered after 8 seconds is named in the answer; what the other
  servers gave comes all the same.
- Each question is in the log; the status line says "An assistant read 6 bound value(s)."
- **Settings ▾** › **Let assistants read bound values (AML MCP server)** switches it
  on. It is off for a new installation; an installation that had it on (every
  earlier version saved it on) keeps it on until you switch it off. Off, the
  assistant hears that no editor answers.
- An assistant only reads. Writing to the plant stays with **Write model values**.

The way the two talk is described in [assistant-pipe.md](assistant-pipe.md).

## Language

The plugin speaks English or German, as the display language of Windows
says: German when it is German, English otherwise. The editor itself stays
English. To choose, use **Settings ▾** › **Language**: **As Windows**,
**English** or **Deutsch**; the choice applies from the next start of the
editor. The environment variable `AMLOPCUA_LANGUAGE` (`en` or `de`) comes
before that choice, for support. The modeler gets the same language.

OPC UA and AutomationML terms stay as the specifications name them in both
languages: NodeSet, NodeId, InstanceHierarchy, SystemUnitClass, ModellingRule.

Some texts stay English whatever the language: messages that come from the
OPC UA stack or from the conversion, the texts of the plugin's core (such as
the warnings of an import), most lines of the log, the command line tool and
the [manual](manual.md). The status line, the dialogs, the import summary,
the findings on the **Check** tab and the help behind each **?** follow the
plugin's language. So do the files saved for people: the CSV of **Check
bindings**, **Watch limits**, **Before and after** and **History** (columns
and words such as yes and no) and the report of **Check security**. The CSV of
**Save values…** and **Save events…** keep English column names for now. In
German, **Manual** in the status bar opens the
[Kurzanleitung](kurzanleitung.md), which leads into this manual.

## Where the plugin keeps its files

| Folder or file | Holds |
|---|---|
| `%APPDATA%\AutomationMLEditor\PlugIns6\Aml.Editor.Plugin.OpcUa.<version>\lib\net8.0-windows7.0` | The plugin itself, as the PlugIn Manager installed it; its folder `nodesets` holds the bundled NodeSets (UA base model, DI, the AML base types and the AutomationML standard libraries), `converter` the conversion and `uaaml.exe`, `examples` the NodeSet of the practice plant (`MPS500.NodeSet2.xml`) |
| `%APPDATA%\AMLOpcUa\settings.json` | The settings: NodeSet folders, the options of the Settings menu, recent endpoints, the Cloud Library user name, the node limit, the lessons done. Never a password. |
| `%LOCALAPPDATA%\AMLOpcUa\conversions` | The cache of conversions (the last 40) |
| `%LOCALAPPDATA%\AMLOpcUa\opcfoundation` | The list and the files of the OPC Foundation's published NodeSets |
| `%LOCALAPPDATA%\AMLOpcUa\cloudlibrary` | Models downloaded from the UA Cloud Library |
| `%LOCALAPPDATA%\AMLOpcUa\server-nodesets\<server>` | NodeSets taken from servers |
| `%LOCALAPPDATA%\AMLOpcUa\models` | Models applied from the modeler |
| `%LOCALAPPDATA%\AMLOpcUa\pki` | The plugin's client certificate (`own\certs\AMLOpcUa [<thumbprint>].der`, the file a server's administrator needs) and the server certificates you trusted |
| `%LOCALAPPDATA%\AMLOpcUa\pki-server` | The certificate of the document server and the clients it trusts or refused |
| `%LOCALAPPDATA%\AMLOpcUa\pki-nodeset-server` | The same for the NodeSet server of `uaaml serve --nodeset` |
| `%LOCALAPPDATA%\AMLOpcUa\WebView2` | The modeler's browser profile |
| `%LOCALAPPDATA%\AMLOpcUa\descriptors` | The keys you sign UAFX Descriptors with (`signers`) and the certificates you trusted for them (`trusted`) |
| `%LOCALAPPDATA%\AMLOpcUa\audit` | The [write log](#the-write-log): `writes-YYYY-MM.csv`, one file per month. Never rolled away or deleted by the plugin or `uaaml` |
| `%PROGRAMDATA%\AMLOpcUa\policy.json` | The administrator's lock, for every user of the computer; see [For administrators](#for-administrators-lock-and-write-log) |
| `%LOCALAPPDATA%\AMLOpcUa\logs` | The log files: `opcua-plugin-debug.log`, archived at 5 MB; archives older than 30 days are deleted at the start, and at most ten are kept; the log a second editor wrote (`opcua-plugin-debug.<process id>.log`) becomes an archive once that editor has ended. Until version 0.5.3 the log lay in `%TEMP%\opcua-plugin`, which the plugin leaves as it is; delete it when you like. |

The settings file keeps the ModelCompiler of **Settings ▾ › ModelCompiler…**
as `ModelCompilerPath`. A settings file that cannot be
read is kept as `settings.json.unreadable`, and the plugin starts with its
defaults and a warning in the log.

## Troubleshooting

### Reading the log

Most questions are answered by the log: what an import did, which models were
missing, why a connection failed. Click **Log** in the status bar to see it.

- For more detail, switch on **Settings ▾** › **Debug log** and repeat the
  step. The setting is kept.
- **Log file** beside the log opens the file. It is
  `%LOCALAPPDATA%\AMLOpcUa\logs\opcua-plugin-debug.log`; a second editor
  running at the same time writes `opcua-plugin-debug.<process id>.log`. Beyond
  5 MB the file is archived with a time stamp in its name and a new one begun.
- For a question to support, **Settings ▾** › **Save diagnostics…** puts the
  logs, the settings without user names, the versions and the servers
  connected into one zip.
- An error the plugin catches is written to the log with its details and
  shown in the status line as "Something went wrong: … The log has the
  details."; the editor goes on.

### "The PlugIn AMLOpcUa raised an exception!"

The editor shows this message when an error leaves the plugin. The plugin
catches the errors of its own commands, so the message points at a case it
did not foresee.

1. Save your work, under a new name if you are unsure the document is sound.
2. Open the plugin's log file (see above) and look for lines marked ERROR
   near the time of the message; they carry the error and where it happened.
   The editor keeps an error log of its own as well.
3. Switch on **Debug log**, repeat the step, and report it with the log file.

Up to version 0.1.3, opening or closing a document in the editor raised this
message; later versions fix that (see the [changelog](../CHANGELOG.md)).

### The plugin does not appear after installing

- Check that the editor is version 6.4 or later.
- Check that no file was copied into the installed plugin folder by hand, in
  particular no `Aml.Editor.Plugin.Contract.dll`: with a second copy of it the
  editor ignores the plugin without a message. Uninstall and install again
  through the PlugIn Manager.
- Close every other window of the editor and install again.

### Commands are greyed out

- **Import NodeSet…**, **Companion specs…**, **Cloud Library…**, **New
  instance…** and **Link VDI 3682…** need an open CAEX 3.0 document (see
  [CAEX 2.15 documents](#caex-215-documents)).
- All commands wait while the plugin works (the progress bar runs).
- On the **Server** tab most commands need a connection; **Watch (view
  only)** and **Write value…** need a variable selected; **Call method…** a
  method; **Bind to element…** a node selected; **Bind model…** an open
  document.
- **Write value…**, **Call method…**, **Write model values to the plant…**,
  **Acknowledge…**, **Secure** (kept ticked) and **to the network** are greyed
  with the tooltip "Locked by your administrator (policy.json)" when the
  administrator's policy locks them; see
  [For administrators](#for-administrators-lock-and-write-log).
- **Save after import** is greyed when this editor version has no save
  command the plugin knows; its tooltip says so. Save with Ctrl+S.
- **Remove…** in the details of a namespace is greyed while something still
  needs the namespace; its tooltip names what.

### Imports are slow

The first conversion of a NodeSet converts the whole UA base model as well and
takes about 10 to 25 seconds; it runs in a process of its
own (`converter\uaaml.exe` in the plugin folder), so the editor stays usable.
The same files again come from the cache in under a second. Merging the
result into the document takes a few seconds. The log line "Import took:
conversion …, merge …, editor updating …" says where the time went; "(cache)"
marks a conversion taken from the cache. **Forget earlier conversions** empties
the cache, so only use it when a conversion seems wrong.

Up to version 0.1.3 an import inside the editor could take many minutes or
not end at all, and importing a model again cleared the types of the
instances typed by it. Later versions fix both; update if you see either.

### Required models are missing

The dialog **Models missing** offers three ways; the first,
**From the OPC Foundation**, covers every released companion specification. If
a model is published neither there nor in the Cloud Library, get its NodeSet
file from its publisher, put it into a folder and add that folder under
**NodeSet folders…**. The log names the models the OPC Foundation does not
publish.

### The Modeler tab stays empty

The status line below the modeler says why:

- "The WebView2 runtime is missing or failed to start": install the Microsoft
  Edge WebView2 Runtime, then open the tab again; the plugin tries again each
  time the tab is shown.
- "The modeler is missing from the plugin folder": the package lacks the
  modeler, as the package of 0.1.0 did. Install 0.1.1 or later.
- "The modeler stopped …; reload it with the button above": click the reload
  button in the plugin's toolbar.

### Connecting to a server fails

- "… offers no secured endpoint. Switch security off to connect unsecured.":
  the server has no signed endpoint. Untick **Secure** only for a server you
  trust on a network you trust.
- "A user name over an unsecured connection would send its password in clear
  text.": with **Secure** unticked, connect anonymously, or tick **Secure**.
- "No endpoint at …": the URL is wrong, or the server is not running or not
  reachable from this computer.
- "No endpoint at … (BadDecodingError) 'Could not process
  OpenSecureChannelResponse.'", for every server, the practice plant too: up
  to version 0.4.1, another plugin with an OPC UA stack of its own (MTP
  Control, for instance) was loaded first. Update AMLOpcUa in the PlugIn
  Manager.
- The certificate dialog appears again for a server you trusted: the server
  now shows another certificate. Compare the fingerprint before you trust it.
- "The certificate of … is valid from … to …, not now.": the PLC's clock, or
  this computer's, is wrong (a PLC whose clock was never set makes its
  certificate in 1970 or 2000), or the certificate has expired. Set the clock
  or make the PLC a new certificate; trusting it does not help, so the plugin
  does not offer it.
- "The certificate of … is issued by '…', whose certificate this computer
  lacks.": the PLC's certificate is signed by the plant's CA. Copy the CA's
  certificate into the folder named (`issuer\certs`, or `trusted\certs` to
  trust every certificate it issues) and its revocation list (CRL) into
  `issuer\crl` or `trusted\crl`. Trusting the PLC's certificate alone does not
  help.
- "… whose revocation list (CRL) this computer lacks": the CA is known, its
  revocation list is not; copy it into the folder named.
- "… was made for another host than …": connect by a name or address the
  certificate names. "… was revoked by …": ask for the PLC's new certificate.
- "Connected to …, but its certificate was made for another host": the
  certificate you trusted names another name or address than the one in the
  endpoint (a PLC reached by its IP address whose certificate names only its
  DNS name, say). The plugin connects and says so at every connect; the trust
  question shows the hosts in the row **Host**. Connect by a name the
  certificate names to be sure it is that machine. A certificate fits the
  host when it names the same address; the same name, its short form either
  way (`plc1` and `plc1.plant.local`, but not `plc1.office.local`) or a
  wildcard for its first label (`*.plant.local`); or, for a certificate with
  IP addresses only (as TIA Portal makes them), an address the name resolves
  to. An IPv6 zone (`%eth0`) does not count.
- Connecting from the CLI with `--accept` to a server whose certificate names
  another host fails: such a certificate is not accepted unasked. Pin it with
  `--accept=<sha256>` after comparing the fingerprint. A certificate signed by
  a CA in the trusted certificates counts as agreed to, with or without
  `--accept`. Connected to a certificate agreed to that names another host,
  uaaml says so on the error stream ("warning: the certificate of … was made
  for another host"), as the plugin does.
- "The server at … did not accept this computer's certificate. Its
  administrator has to trust it; it is in '…'.": the server admits only
  clients whose certificate its administrator trusted. Hand over the file in
  the folder named (see [Connect an existing plant model to a PLC](#connect-an-existing-plant-model-to-a-plc)).
  A PLC that answers with a certificate status (not trusted, not valid now)
  about this computer's certificate is told so too, not as a problem of the
  PLC's certificate: the PLC's own certificate passed the checks here. Where it
  says "not valid now", check this computer's clock.
- "Reconnecting since … (attempt …)": the server stopped answering; the plugin
  restores the connection by itself once the server is back. If the attempts
  go on, check the server and the network; the log names the status of each
  attempt.

### The document server does not start, or a client cannot reach it

- "Starting the document server failed": another program may use the port.
  Enter another port under **port**.
- A client on another computer cannot connect: tick **to the network** before
  **Serve**, and admit the client under **Clients…** after its first attempt.
- A client that trusted the document server asks about its certificate again:
  the server made itself a new certificate for the address it is served at.
- Added or removed elements do not show: click **Stop serving** and **Serve**
  again.
