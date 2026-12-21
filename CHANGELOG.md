# Changelog

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and the versions follow [Semantic Versioning](https://semver.org/spec/v2.0.0.html).
Until 1.0.0 the command line and the plugin's API may still change between
minor versions.

## [Unreleased]

## [0.6.0] - 2026-12-20

### Upgrading from 0.5.3

What changes for you after the update, beyond the new commands:

- **Writing to the plant is visible.** **Write value…**, **Call method…** and **Write model values
  to the plant…** appear in the Server tab and the node menu, each in a window of its own that
  shows what will be written. Hide them under
  **Features** (writing to the plant) where nobody should write; a command of a later version is shown
  until you hide it. The plant's user rights decide what may be written.
- **Several servers.** As long as one server is connected, a binding without a server name belongs to
  it, as before. From the second server on, such a binding belongs to none: give it one with **Assign
  bindings…** (status bar).
- **Assistants.** **Let assistants read bound values** is off for a new installation. An installation
  updated from 0.5.3 keeps what its settings file holds, and every earlier version saved it on: a
  program of the same Windows user (the AML MCP server) may then read the bound values of the open
  document until you switch it off in **Settings ▾**.
- **Secure is kept for each server.** The one switch **Secure** that was saved for all servers is no
  longer read: it is ticked for every address except a server you connected without security before.
  It follows an address chosen (picked from the list, taken from **Find servers**, connected by
  **Connect all**), not one being typed. Before a connection without security the plugin asks once
  ("Connect without security?"); the discovery data of **Find servers** no longer unticks it.
  **Connect all** asks once for a server it never connected, with **Secure** ticked; untick it there for a
  server without secured endpoints.
- **Write log.** Every value written, method called and alarm acknowledged goes into
  `%LOCALAPPDATA%\AMLOpcUa\audit\writes-YYYY-MM.csv` (**Settings ▾ › Open write log**). When the
  log cannot be written, nothing is written to the plant.
- **Write model values** asks once before writing, stops at the first value the server refuses
  (untick **Stop at the first refusal** to try each) and can be stopped between two values. Values
  outside their EURange, InstrumentRange or the model's limit, or whose unit differs from the plant's,
  are no longer ticked by themselves.
- **Administrators** can lock writing, method calls, acknowledging, connections without security and
  serving to the network with `%ProgramData%\AMLOpcUa\policy.json` (manual, For administrators), for the
  plugin and `uaaml` alike. Without the file nothing changes. A file that cannot be read, or that has a key
  the plugin does not know, locks all five. Under `allowInsecure: false` the plugin keeps **Secure** ticked
  for every server, one on this computer too.
- **Live values write Uncertain values** into the document (0.5.3 left out everything that was not Good):
  a value the server marks as usable with care (a sensor out of its range, the last usable value) is
  written and named under **Not current**. A Bad value is still not written, and neither is an
  UncertainInitialValue, which many servers send before they have measured anything.
- **Live values follow every half second** instead of every second, as the check, the limits and the
  watch do; they share one monitored item per node with them.
- **Arrays of texts** are written into the document with a text that holds a space in quotes, so each
  text stays whole; 0.5.3 wrote them separated by spaces only.
- **Files.** The log moved to `%LOCALAPPDATA%\AMLOpcUa\logs`; the old `%TEMP%\opcua-plugin` can be
  deleted. CSV files and the security report are German when the plugin is. The CSV of **Check bindings**
  and **Watch limits** has the columns Server, Quality and Source timestamp added at its end, and writes each
  value as the server gave it, with the spreadsheet's decimal sign.
- **Manual.** **Manual** opens the manual of the version installed, and the copy beside the plugin where
  GitHub does not answer.
- **Export NodeSet** (the document, and `uaaml export`) writes a different NodeSet from the same document
  than 0.5.3 did where the document has what the stylesheets get wrong (docs/export.md, D21 to D28):
  objects of an unknown class are typed `CAEXObjectType`, values that do not fit their type and the
  interfaces of RoleRequirements are left out, links written in brackets are kept, every alias used is
  declared, a document without FileName gets a model URI of its own, and a class derived from an
  AutomationML base class the document does not hold derives from the bundled AutomationML standard
  libraries, whose NodeSet an importer then needs. Each such case is named in a note (the log, stderr of
  `uaaml export`). `--xslt-compatible` still writes what the stylesheets write.
- **Export NodeSet of an imported OPC UA model, as it was** (`uaaml export --annex-a-inverse`) writes
  the locales of LocalizedTexts, all RequiredModels, a ParentNodeId as most models name it, and instances made
  in any InstanceHierarchy; NodeSets written back differ from those of 0.5.3.
- **`uaaml roundtrip` counts differently**, so its totals cannot be compared number for number with reports
  of 0.5.3: the locale of a LocalizedText is a fact of its own beside the text, an absent ValueRank counts as
  -1, a reference listed several times counts once, the base model's own nodes count when it is measured,
  and the split between lost on the way into AML and lost by the inverse moved (the base model, IRDI targets;
  docs/roundtrip.md).
- **`uaaml`** refuses `--accept` together with `--user`; give the server's fingerprint instead:
  `--accept=<sha256>`. `--accept` also refuses a certificate made for another host than the one in the
  endpoint (a name or address it does not name): compare its fingerprint and pin it with
  `--accept=<sha256>`, or trust it, then it connects with a warning. `uaaml read` and `uaaml watch` print an
  Uncertain value as a value marked `uncertain (<status>, source <time>)`; `uaaml watch` ends with exit code 1
  when its connection is not restored.
- **Additions to Annex A** (**Settings ▾**) is off after the update, as for a new installation: imports and
  exports carry nothing more than before until you switch it on.
- **Code using the library** is to be built again: several methods have new optional parameters (source
  compatible), and `UaReadResult` carries the quality and both timestamps.

### Added

- **Live update interval.** Settings has **Live update interval** with 100 ms, 250 ms and 500 ms (default). A shorter interval shows changes that follow each other within half a second, which the default merges into the newest one, and costs more CPU. It takes effect at the next start of Live.
- **Connect all fills in the servers the document describes.** A server the bindings name by its ServerInstanceUri, and that an element of the document describes with `ServerInstanceUri` and `EndpointURL` (BPR 007), comes into the window of **Connect all** with its address; **Secure** is unticked when the description's `MessageSecurityMode` or `SecurityPolicy` says `None`. The window still asks before connecting.
- **Additions to Annex A** (**Settings ▾**), off by default: on, every NodeSet the plugin converts
  carries the five additions to Annex A (Documentation, type dictionaries, encodings, values the AML
  holds none of, descriptions), and **Export NodeSet…** of a model as it was and **ModelDesign…** read
  them back, as far as the document records them; a note in the log names an addition asked for and
  not recorded, and the status line counts it. The additions keep information Annex A has no place
  for; other tools that read the AML do not know them (docs/roundtrip.md, "Additions to Annex A").
  A conversion with them is cached apart from one without.
- `--annex-a-extension <name>` for `uaaml convert`, `uaaml export --annex-a-inverse`
  and `uaaml roundtrip --inverse`: optional additions to Annex A for what it has
  no place for, carried in the CAEX `AdditionalInformation` of each element of a
  node, so that a reader that does not know them reads the document as before.
  Off by default; off, the conversion is the same as before. First addition:
  `documentation`, the Documentation of a node, written by Opc2Aml patch 0026 and
  read back by the inverse (docs/roundtrip.md, "Additions to Annex A").
- Addition `type-dictionaries`: the type dictionaries of a model, which Annex A
  leaves out with the Types folder, go into the `AdditionalInformation` of the
  model's library as a fragment of a UANodeSet (Opc2Aml patch 0027), and the
  inverse writes them back, without the references to encodings, which the
  result does not have.
- Addition `encodings`: the encodings of a DataType (Default Binary, XML,
  JSON) go into the `OpcUaNodeInfo` of its AttributeType as a fragment of a
  UANodeSet (Opc2Aml patch 0028). The inverse writes them back instead of
  inventing encodings for the structure, and invents only what they lack.
  Together with `type-dictionaries` the descriptions keep their references
  to the encodings. Invented NodeIds now start above every NodeId an addition
  carries.
- Addition `value-states`: where the AML attribute Value of an element holds
  none of the node's Value (white space only, a matrix, a value Opc2Aml cannot
  write; an empty value it holds as an empty Value element since patch 0025),
  the `OpcUaNodeInfo` of the element carries the Value element as the NodeSet
  file states it (Opc2Aml patch 0029). The inverse
  writes it instead of what it read, and with the switch on writes no value
  where the attribute holds none and nothing is carried.
- Addition `descriptions`: where the Description an element holds is not the
  node's (a DataType or ReferenceType, for which Opc2Aml writes none; one the
  element of an instance took from its class), the `OpcUaNodeInfo` of the
  element carries the node's
  Description elements as the NodeSet file states them, with their locales,
  and on the AttributeType of a DataType the descriptions of the fields the
  AML does not hold, such as option set bits (Opc2Aml patch 0030). The inverse
  writes them instead of what it read; with the switch on, a DataType's
  Description comes from the carrier only. No addition is planned any more.
- A type dictionary written as a CDATA section between white space
  (MTConnect) keeps that white space through the AML (patch 0027).
- A converted document records which additions it was written with (an
  element `Extensions` of `OpcUaModelInfo` on the library of each model and on
  the instance hierarchy, Opc2Aml patch 0031). The inverse reads only the
  additions the document records; one asked for but not recorded is read as
  switched off, with a note. Without this, `--annex-a-extension
  descriptions,value-states` on a plain conversion or on AML from another tool
  dropped the Descriptions of AttributeTypes and Values the AML holds.
- A test holds the default conversion (no addition) byte for byte to the one
  of commit 59413ee, before the additions, for four small NodeSets.
- A Documentation or Description of white space only keeps its white space
  through the additions: the converter took it from its model, which reads such
  text as empty, and now takes it from the NodeSet file (patch 0032). An
  `xml:space` the file states on a Description or Value comes back from the
  inverse, which no longer removes it and adds none.
- `uaaml roundtrip` checks the measurement itself, beside the criteria and
  without changing them: `--null` writes each NodeSet again with the writer of
  the inverse and no AML, `--twice` runs chain C on its own result, `--extended`
  counts node and node class apart, the attributes Annex A Tables A.5 to A.7
  map (AccessLevel, AccessLevelEx, MinimumSamplingInterval, WriteMask,
  RolePermissions, AccessRestrictions, EventNotifier) and all facts as
  serialization artefacts or model content, `--load-check` validates the
  written NodeSet against UANodeSet.xsd and loads it with the OPC UA .NET
  stack after its required models (with `--model-compiler`, the OPC
  Foundation's ModelCompiler compiles it as well; with `--load-check-original`
  the original NodeSet is checked the same way), and `--no-bundled-encodings` keeps the
  bundled UA and DI NodeSets out of the export (docs/roundtrip.md,
  "Measurement checks"). They write `<report>.checks.md` and `.checks.csv`.
- **Structures** (an UDT of a PLC, the DTL of an S7, a Range): values are shown field by field, JSON-like and
  in the invariant culture (`{"Running":true,"Mode":1,"LastCycleEnd":{"YEAR":2026,…}}`), in the lists, the
  details and the document. The server's types are loaded the first time a structure arrives, once per
  session (the stack's complex type system, now shipped with the plugin). A structure is not written as a
  whole; **Write value…** says to write its fields.
- `uaaml aas`: the bindings below an element as Asset Administration Shells without the editor, AASX or JSON, AIMC 1.0 or 2.0, with the values read from a server or the document's (docs/aas.md).
- **Asset Administration Shell…** (Server › More ▾): the bindings as AAS, a shell per station, with an Asset Interfaces Description (IDTA 02017-1-1), the values, and an Asset Interfaces Mapping Configuration (IDTA 02027) between them, as AIMC 1.0 (read by FA³ST, the AASX Package Explorer and nodered-dmp) or 2.0 (read by AAS-Camel-DMP); as AASX or JSON, or served live as an AAS repository for reading (AAS API, Part 2) with the values read at each request (docs/aas.md).
- **Station profile as PDF…** (Server › More ▾): a page per station below the element selected, with its properties, its bound values with their limits and alarms, and the values read now when a server is connected.
- **Before and after…** (Server › More ▾): keep the state of every bound value as a file, compare with it later (changed, added, missing, not read, same), with a tolerance for numbers; what makes a comparison doubtful (servers that did not answer, bindings no server read, another document) is said beside it; the comparison as CSV in the notation of the spreadsheet.
- **Live values as a web page…** (Server › More ▾): the bound values of the document as a small read-only page for a browser, on this computer or, when asked, in the network; the address carries a key.
- **Present (booth mode)…** (Settings ▾): the plugin presents itself in a loop on the practice plant, scene by scene with large captions, and hands over at the first click or key.
- **Exercises** (Tutorial): tasks for teaching, checked on request in the document and the plant, with a hint per point not met; two for the practice plant, more as JSON files a lecturer writes (docs/exercises.md); **Save result…** writes a report to hand in.
- **Certificates…** (Settings ▾): the server certificates this computer trusts and those it refused, with the known servers they belong to and how long they are valid; take trust back, trust a refused one, export this computer's own certificate for a server's administrator.
- **Check security** (Server › More ▾): how a server is secured, from the endpoints it lists, also without connecting: endpoints without security or with deprecated policies, anonymous access, passwords sent unsecured, an expired, weak or misnamed certificate (rules SEC001 to SEC013, in the Check tab). **Save security report…** writes a Markdown report.
- An assistant working with the AML MCP server can ask for the bound values of the open document: `get_bound_values` asks the plugin, which reads them fresh from the servers connected and leaves the document as it is. **Settings ▾** › **Let assistants read bound values (AML MCP server)** switches it off.
- With several servers, the commands that act on one whole server (Bind model, Bind from signal list, Write model values, Save bindings as table, Check server, Types of the server) take the server of the node selected, or ask which server when none is.
- Connect the servers a document names: the plugin remembers each server's address, security and user (never the password); the status bar offers **Connect all** and asks once for what it does not know. **Assign bindings…** gives the bindings that name no server one of the servers connected, chosen beforehand where only one server has the variable.
- **Several servers at once**: **+** beside **Disconnect** connects one more
  server (address, Secure, user and password in a small window); the servers
  connected stay. From the second on, the connection band shows a dot for
  each (green, orange while its connection is being restored, red when it was not restored; a click selects it, its cross
  disconnects it alone), and the address space a node for each, with its
  Objects folder below. A node shows and acts on its own server. Values kept
  live, read into the document, watched, checked, watched for limits, and
  events come from every server, each binding from the server it names; the
  lists show a column Server. A binding naming no server belongs to none
  while several are connected. A server connected already is refused.
- **The plant's value after binding**: binding a variable (with **Bind to
  element…** or by dragging) reads it once, and the status line says what the
  plant has beside what the model holds; the model's value stays as it is.
  It names the elements bound to the variable before, as one variable can be
  bound to several elements.
- **A chain on bound nodes**: a node of the address space bound to elements of
  the document shows a chain, with their number when there are several; the
  tooltip and the node's details name each element, a click in the details
  selects it in the editor.
- **Unbind by right click** on a bound node: one element, or all of them. The
  element loses its NodeId and keeps its Value.
- **Write model values to the plant…** (Server tab, More ▾): the values the
  model holds for bound variables beside the plant's, in a table; those that
  differ and that the plant takes are ticked, the others say why not (read
  only, no value in the model, no value of the variable's type, another
  element bound to it holds another value). Writing notes each row's result.
  Below the element selected in the editor, or every bound value.
- **History…** of a variable (right click, or the node details): the
  values the connected server kept (OPC 10000-11 HistoryRead) over the last
  10 minutes, hour, today or two times typed, as a curve and a table,
  saved as CSV. The practice plant keeps a history of its values (a
  changed one every 5 s at most, one that stays once a minute, two hours)
  and of every value written.
- **Bind from signal list…** (Server tab, More ▾): an Excel workbook or a
  CSV of any layout; choose the sheet and the columns of element and
  variable (guessed from a heading, kept for the next list). An element is
  named by name or path, a variable by NodeId, path or name. Each row says
  what it found (found, bound so already, bound to another variable, no such
  element or variable, several to choose from, twice in the list); ticked
  rows are bound as Bind model… binds. **Save bindings as table…** writes
  the bindings as CSV, which comes back the same way.
- **Check bindings** (Server tab, More ▾): every bound value, below the
  element selected in the editor or all, in a list Bindings beside Watched
  and Events. Trigger a signal at the plant: the row whose value changes
  lights up and moves to the top (one that changed more than three times
  stays where it is), so you see which element reacts. A binding that
  cannot be resolved is listed too, with the reason. You tick a row, the
  plugin never does; a row selects its element in the editor. **Start
  again** counts from zero and keeps the ticks, a binding changed meanwhile
  is followed and loses its tick, **Save…** writes CSV with the server and
  the time. Nothing is written into the document.
- **Watch limits**: while connected, every bound value is checked against
  the limits the model sets for it, the constraints of its attribute
  (minimum and maximum, or the values allowed) and the alarms made with
  **Create alarm…**, so these alarms tell something against a PLC too. A
  value out of its limit shows first in a list Limits beside Watched and in
  the status line, red until it is back; the header counts those out now.
  It starts by itself, follows limits and bindings changed meanwhile, a row
  selects its element, **Save…** writes CSV. Nothing is written into the
  document or the plant.
- **Features** in the status bar: show or hide groups of commands by task
  (reading and watching, binding, writing to the plant, modelling, checking,
  showing, services). **Simple** shows reading and watching, **All**
  everything; a tick of your own is **Custom**. The choice is kept; a
  feature of a later version is shown until hidden. A lesson that needs a
  hidden feature asks to turn it on.
- **The practice plant's speeds can be written**: the variables `Speed` of
  its drives; a written speed stays, where the measured values move on.
- `uaaml serve --nodeset … --like s7`: the practice plant behaves as a small S7-1500 does, with its limits (10 sessions, 10 subscriptions per session, 1000 monitored items, 5 browse continuation points, 1000 references per node, OperationLimits advertised and kept, 1 MiB messages; `--limit` changes one), data blocks with structures (a station UDT and the DTL, decodable by a client with a complex type system) and, with `--sensor-faults`, a broken sensor now and then; `--application-uri` takes a PLC's own; `--control <file>` makes values Bad or Uncertain, adds a namespace while it runs, or quits (docs/server.md, "Behave like a PLC"). The plugin's practice plant stays as it was.
- **Honest values**: every value comes with its quality (Good, Uncertain, Bad) and the time the source gave it, and the server's (reads ask for both). **Keep document values live** writes Uncertain values (they are values) and keeps the value last written for a Bad one; either is named with its element and status in the status line, the log and the new list **Not current**, as are the elements of a server whose connection is lost ("stale since …"). **Watch**, **Check bindings** and **Limits** show the quality and the source time and turn grey, "stale since …", while the connection is lost, until values come again. The limit watch judges an Uncertain value and marks it ("out (uncertain)"); a Bad one has "no valid value (status)". The CSV files of **Save values…**, **Check bindings** and **Limits** end with the columns Quality and Source timestamp (UTC, ISO 8601). **History…** counts "the last 10 minutes" with the server's clock and says when it differs from this computer's by more than a minute. For the library: `UaReadResult.Quality`, `SourceTimestamp`, `ServerTimestamp`, `UaClient.ServerTimeAsync`, `LiveValues.NotCurrent` and the `quality` callback of `LiveValues.FollowAsync`, which gets the changes that came together as one list.
- **A lost connection restores itself**: after a PLC restart, a download, a switch rebooted or a Wi-Fi gone, the client tries again (after 1 s, then doubling up to every 30 s) until the server is back or you disconnect; the session is taken up again where the server kept it, else a new one is made. Each subscription is checked once the server answers and subscribed anew where the server lost it, so values kept live, watched values, the binding check, the limits and the events go on with no one connecting again; alarms still open are asked for again where events were missed. The server's dot turns orange, "Reconnecting since 10:42:13 (attempt 4)"; the status line and the log say when it was lost and after how long it is back; the log names the status of each loss and attempt (BadSecureChannelClosed, BadTimeout …). The connection counts as restored only when the server has every subscription again; a restore that fails (a PLC still starting, too many subscriptions) keeps the dot orange with the status and is tried again, and nothing received before is passed on, so no value of another node slips in after a restart that numbered the namespaces anew. A new session is made only with the same server: another server at the address, a changed or an untrusted certificate turn the dot red ("Another server answers at the address of …"), and no attempt follows. Nodes the server refuses (removed by a download, a namespace not there yet) are asked for again every 30 s. `uaaml watch` says on the error stream when its connection is lost and back. For the library: `UaClient.ConnectionState`, `ConnectionStateChanged` and `Diagnostic` (states Connected, Reconnecting, Restored, Refused with `UaRefusal`), and in `UaConnectOptions` the keep-alive interval, session timeout, reconnect periods, subscription lifetime and how often refused nodes are asked for again.
- The manual comes with the plugin: **Manual** opens the manual of the version installed (its tag on GitHub; a prerelease the main branch), and where GitHub does not answer within 1.5 seconds (no network, or a plant network without the internet) the copy beside the plugin; **Settings ▾ › Manual on this computer** shows that copy at any time.
- **Save diagnostics…** (Settings ▾): one zip for support with the log files, the settings without user names, the versions of plugin, editor, Windows, .NET and the OPC UA stack, and the servers connected with their security. The Settings menu names the plugin's version, and the log names the versions at the start.
- **Write log** (industry round, P4): a row before and a row after each value written, method called
  and alarm acknowledged, from the plugin and from the library, in `%LOCALAPPDATA%\AMLOpcUa\audit\writes-YYYY-MM.csv`:
  time (UTC), Windows user, OPC UA user, endpoint, ServerUri, security mode and policy, NodeId, display
  name, the value read just before writing, the value written, the server's status. Comma separated,
  UTF-8, only appended to, never rolled away or deleted. **Settings ▾ › Open write log** opens the folder.
- **Ranges before writing**: **Write value…** shows the unit, the EURange and the InstrumentRange the
  server states (OPC 10000-8) and the limits the document sets for the variable; a value outside is
  asked about a second time, naming the range and the unit; NaN and infinite numbers are outside every
  range. A unit the document gives the bound attribute that differs from the server's is said, and a
  limit of the model is shown in its own attribute's unit. **Write model values** has a column Unit,
  marks the rows outside or in another unit and leaves them unticked. Ranges that could not be read are
  said in both windows.
- **Write model values** asks once ("Write 4 value(s) to ST30 (opc.tcp://…)?", with how many values each
  element gets), writes one value after another with **Stop** between them, has **Stop at the first
  refusal** (on), and says how many were written, refused, not attempted and without an answer.
- **A write without answer** (a timeout, a closed channel or connection) is logged as `Unknown (<code>):
  may have reached the plant`, not as refused; **Write value…** says so and reads the value back,
  **Write model values** notes it in the row and shows the plant's value read again. A write that never
  went out is logged as `Not sent`. **Call method…** says in its dialog and the status line that the
  method may have run; **Acknowledge…** says the alarm may have been acknowledged and reads the
  condition's AckedState again to say what it is now.
- **Administrator lock**: `%ProgramData%\AMLOpcUa\policy.json` with `allowWrite`, `allowCall`,
  `allowAcknowledge`, `allowInsecure` and `allowNetworkServe`, read when the editor starts and at each
  `uaaml` run. Locked commands are greyed with "Locked by your administrator (policy.json)", and the
  library refuses them itself. A file that cannot be read (also where its folder may not be listed) or
  that has an unknown key locks all five; what is wrong is shown on the greyed commands and in the
  status line. Code using the library can add locks, never loosen the machine's.
- `uaaml … --accept=<sha256>` trusts exactly the server certificate with that SHA-256 fingerprint for
  one run (colons optional); an unknown certificate is named with its fingerprint in the error.

### Changed

- **Watched** says the status as **Not current** does: "good", "uncertain (UncertainLastUsableValue)",
  "bad (BadSensorFailure)", in German "gut", "unsicher (…)", "schlecht (…)", the status code of the
  specification in brackets. It showed the bare code ("Good", "BadSensorFailure") before.
- **Live values, Check bindings, Watch limits and Watch share their monitored items**: one per node and
  interval for each server, counted by the lists that want it; a binding changed adds or removes items
  instead of subscribing anew. 600 bound values with limits take 600 of an S7-1500's 1000 monitored items,
  not 1800, and **Keep document values live** follows every half second, as the others, instead of every
  second.
- **Two servers with the same ApplicationUri** (two PLCs of a series from one TIA Portal project) are both
  connected instead of "Already connected"; the bindings naming that ApplicationUri belong to the one
  connected first, and the status line and log say so and how to fix it (different application names).
- An array of texts keeps each text whole as a value: one with a space is in quotes, as **Write value…**
  reads it back.
- **Connecting to a server whose connection is being restored** replaces that connection instead of saying "Already connected"; its watched values move to the new one. While a connection is being restored, a command that needs its server (also the server check and the list of the server's namespaces) fails at once with "it is being restored", in the plugin's language, instead of waiting for the timeout. Disconnecting while a connection is being restored does not wait for the server; the PLC keeps that session until its timeout.
- **Large plants** (measured with a generated plant of 10 000 variables and a document of 5 000
  bindings): keeping values live and checking bindings read the document again only when something
  other than a value changed, not every two seconds; the check and the limit watch take the values
  the server sends together, not in one call each; a node with more than 500 children shows them
  500 at a time (**Show 500 more of …**); the paths of the checked variables, the comparison of
  **Write model values**, and the browse paths and aliases bound are asked of the server for all at
  once; **Write model values** with **Stop at the first refusal** unticked writes up to a hundred
  values in one request (one, then ten, then a hundred), each with its own rows in the write log;
  ticked, it sends one value at a time as before.
- **Secure** is remembered for each server, never as a default for the others: it follows an address
  chosen (picked, taken from **Find servers**, connected by **Connect all**), ticked unless that server
  was connected without security before; typing leaves it as it is. **Find servers** ticks it for a
  secured endpoint and unticks it only for a server remembered as unsecured; the status line says when
  the endpoint taken is not secured.
- Declining a connection without security, and a connection the administrator locked, are told plainly
  in the status line, not as errors.
- **Let assistants read bound values** is off for a new installation; an existing settings file keeps
  its value.
- The password box is emptied once a connection succeeded.
- CI runs on every branch and pull request, checks the packages for known high and critical vulnerabilities, builds the core and `uaaml` on Linux and runs a round trip and the practice plant there. Dependabot proposes package updates weekly (`.github/dependabot.yml`). `SECURITY.md` says how to report a vulnerability.
- Files saved from a German user interface are German: the CSV of **Check bindings**, **Watch limits**, **Before and after** and **History**, with their yes/no and state words, and the report of **Check security**. The command line writes them in English as before.
- The log lies in `%LOCALAPPDATA%\AMLOpcUa\logs` now, beside the plugin's other files, not in `%TEMP%\opcua-plugin`; archives older than 30 days are deleted, at most ten kept. A task of the plugin that failed without anyone waiting for it is logged.
- **The edition line** names "AutomationML Edition 2.1" for every document of
  that edition, without the SuperiorStandardVersion in parentheses; the other
  texts name Edition 2.1 too (Rainer Drath).
- `uaaml roundtrip`: whether a lost fact was lost on the way into AML or by the
  inverse is decided per fact by `LossAttribution`, which also names the reason
  (`node-not-in-aml`, `no-arraydimensions-attribute`, `field-left-out`, ...);
  the criteria count by it, and a dump of every lost fact can print the same
  decision. The totals stay as they were.

### Fixed

- **The status line said "Reading 'Open' …" after Call method…** had closed, though nothing was read any more; the
  same after Write value… was cancelled. It now tells the server's answer to the last call ("Called 'Open': Good"),
  that the method was not called, or that nothing was written.
- **Column headers were cut off in the editor**, whose theme writes them in capitals: "SOURCE TIME" of the lists
  Bindings, Limits and Not current showed as "SOURCE TIMI", and in German "ZEIT DER QUELLE", "VERÖFFENTLICHT",
  "BIBLIOTHEKEN", "MODELLVERSION" and "SCHWEREGRAD" did not fit either, nor "SCHREIBEN" and "AUF DER ANLAGE" in
  **Write model values to the plant…**. These columns are wider now.
- **The plugin's tests wrote into the log of the editor** on the same computer
  (`%LOCALAPPDATA%\AMLOpcUa\logs\opcua-plugin-debug.log`). They log into a folder of their own under `%TEMP%` now.
- **The path under Bound to** in the node details wrapped character by character in a narrow plugin (about
  700 DIP), squeezed beside **Select**. **Select** stands below the path now, and the path's tooltip shows it whole.
- **A server that offers no secured endpoint** was told with "Switch security off to connect unsecured" also where
  the administrator's `allowInsecure: false` keeps **Secure** ticked and greyed. The status line now says that the
  administrator allows connections with security only, and otherwise to untick **Secure**, in the plugin's language.
  The manual said such a server on this computer was still reached under the lock; in the plugin it is not, as
  **Secure** stays ticked for every server. `uaaml --insecure` still reaches this computer; manual and security.md
  say so now.
- **Export NodeSet left classes without supertype that derive from the AutomationML base role or interface
  classes** when the document names them without holding them (the communication and AAS libraries of
  AutomationML e.V.: 36 classes in five libraries). Such a class now derives from the class of the bundled
  AutomationML standard libraries, whose model the NodeSet requires (docs/export.md, D28); 2 classes of a BPR
  library that is not bundled remain.
- **Export NodeSet wrote Objects without a type definition**, which OPC UA requires and on which Opc2Aml
  fails: elements and interfaces whose class is in no library of the document, and interfaces without class.
  They are now `CAEXObjectType` objects (docs/export.md, D27); the note naming them stays.
- **Instances of a model whose URI holds no slash were neither checked nor upgraded** (`urn:…` models):
  Aml.Engine writes their type path `SUC_urn:…/Type` without brackets, and Check, Add missing Mandatory children
  and the other places that look for instances of UA types took only `[SUC_…]` paths.
- **Export NodeSet passed values that do not fit their type**, such as "ToDo" in an `xs:double`, 255 in an
  `xs:byte` or "0.0" as an `xs:boolean`, and the NodeSet could then not be read at all, with a message that named
  neither element nor attribute. Such an attribute is now written without its value, and a note names the
  element, the attribute, the value and its type (docs/export.md, D26).
- **Export NodeSet left elements, interfaces, attributes and role references without type and without a
  word** when their class is in a library the document neither holds nor references. A note now names each, with
  the class path (docs/export.md, D25), as it did for classes already.
- **Export NodeSet wrote the interfaces of RoleRequirements as Objects without parent or type**, which Opc2Aml
  could not read (AR Drive Configurations with examples). They are left out, as the stylesheets leave out the
  attributes of RoleRequirements; a note now names both per element, where the export said nothing before
  (docs/export.md, D24).
- **Export NodeSet of a document without FileName named its model like the AML base types**
  (`http://opcfoundation.org/UA/AML/`), so a tool loading it took it for them (five CAEX 2.15 libraries of
  Aml.Engine). Such a model is now named after the first library or InstanceHierarchy, `…/AML/<Name>.aml`,
  and a note says so (docs/export.md, D23).
- **Export NodeSet of a document with its own AutomationML interface class library could not be read back**:
  class paths such as `AutomationMLInterfaceClassLib/AutomationMLBaseInterface` were written as aliases the
  NodeSet never declares, and Opc2Aml stopped with "IdentifierMissing" (all four MTP manifests measured). Such a
  path now names the class the document holds, or an alias that is declared; a path to no class the document
  knows gives a note instead (docs/export.md, D22).
- **Export NodeSet dropped InternalLinks whose sides are written in brackets**, `[element ID]:[interface]`, as
  CAEX 2.15 allows: all 18 links of the RobotCell example of AutomationML e.V. were lost. Such a side is now read
  without its brackets (docs/export.md, D21); the compatibility mode drops it as the stylesheets do.
- **Instances made with New instance… were left out of Export NodeSet** (an imported model, as it was) unless
  they stood at the top of `IH_<model>`: the plugin proposes `OpcUaInstances`, and none of 617 instances made
  there came back. An element without a NodeId whose type is one of the exported model's is now written from any
  InstanceHierarchy, with new NodeIds of the model, as from `IH_<model>`. An instance of another model's type
  outside `IH_<model>` is still not written, but no longer silently: a note names it in the log (and on stderr
  of `uaaml export`).
- **A new instance's references between its own children led into the type**: an alarm made with New instance…
  had its EnabledState as a true substate of the type's ActiveState (30 HasTrueSubState references in 15
  alarm and condition instances, one instance made of each concrete ObjectType of 30 companion specifications). The instance now lists its own elements, also
  inside a typed child; written back, the references join the instance's own nodes. A reference between
  declarations that Opc2Aml repeats below a typed declaration (BoxType/Alarm/EnabledState to its ActiveState)
  is written back in the type as well; it was left out before.
- **A child added by Add missing Mandatory children listed the type's elements**: the EnabledState added to an
  alarm made before its type declared it was a true substate of the type's ActiveState, not of the alarm's own.
  Its lists now name the instance's own elements, as those of a new instance do.
- **Export NodeSet of large documents** went through every InternalLink of the document for each
  ExternalInterface, so the time grew with the square of the document: an Annex A import of OCT-MSS
  (64 000 interfaces, 51 000 links) took 124 s to export, CleaningPretreatment did not finish in half an
  hour. The links are looked up by their sides now (OCT-MSS: 33 s); the NodeSet is the same byte for byte.
- **Two servers with the same ApplicationUri:** disconnecting the one holding the bindings no longer hands
  them to the other unasked; a question asks, and said no they go to no server and the status line says so.
  Connecting the first again does not take them back from the one they were given to. **Write model values
  to the plant…** on a server not chosen is refused with a plain text. Two servers without a known
  certificate at different addresses count as two, not as one connected twice.
- **Structures arriving while the server's types load** each started a read of their own: hundreds of UDTs
  every half second flooded the PLC. They wait now, each node with its latest value, and are read again in
  one request once the types are there; a value received meanwhile is not replaced by an older one read. A
  read whose caller gives up no longer waits for the types. A structure the session cannot decode no longer
  writes "(structure not decoded)" into the document over its last value; the lists still show it.
- **A list ended while a lost connection was being restored** (live values stopped, a check ended) kept its
  subscription or its monitored items on the PLC for good. They are removed once the restore is done; a
  subscription whose items no list wants any more is no longer made anew at every restore, and a removal the
  server did not take is tried again at the next change, only in the subscription it was of: a subscription made
  anew after a restart (where a server may number its items from 1 again) never loses a live item by it. A list that starts while the connection is lost no
  longer gets a value from before the loss as if it were current.
- **The host check of server certificates** warned where nothing was wrong: connected by name to a certificate
  with IP addresses only (as TIA Portal makes them), or by `plc1` to one made for `plc1.plant.local`, `uaaml
  --accept` refused it and the plugin warned at every connect. A certificate with IP addresses now fits a name
  that resolves to one of them, a short name fits its full name either way, a wildcard fits its first label
  (RFC 6125), and an IPv6 zone does not count. A certificate signed by a trusted CA counts as agreed to with
  `--accept` too.
- **A namespace table that moved while connected** (a PLC program downloaded anew) was only logged; reads and
  writes went on with the old indexes, to other nodes. It is taken as a lost connection now: nothing is read or
  written until the restore has read the table again and made the subscriptions anew with it. The table is read
  again, and a move noticed, when a binding names a namespace the session does not know; a move that brings no
  new namespace is noticed only at the next lost connection.
- **Browsing a PLC that keeps few continuation points** (an S7-1500 five per session) failed with
  BadNoContinuationPoints when several folders were opened at once. A client browses at most three nodes at
  once now, and a browse refused so is asked again once a moment later.
- `uaaml` said nothing when the certificate of a server, trusted or pinned before, names another host; it
  warns on the error stream now, as the plugin does at every connect.
- A PLC refusing this computer's certificate with a certificate status (BadCertificateUntrusted, or
  BadCertificateTimeInvalid for an expired client certificate) was told as a problem of the PLC's certificate.
  Where the PLC's own certificate passes the checks here, the status is the PLC's about ours, and the text says
  so and where this computer's certificate is.
- **Editing a large document while it was open in the plugin** read the whole document at every change of its XML
  to tell a value written from a binding changed: creating and binding 20 elements in a document of 10 000
  variables took a minute. A change is now told apart without reading the document; values written while the
  bound attributes are not known are told apart at the next look, with one read for all of them.
- **Write model values** took a connection lost while writing for refusals: "refused: UaConnectionException",
  counted as refused, "Stopped at the first refusal". It stops with "the connection to the server was lost" now,
  counts the values without an answer (they may have reached the plant) and those not sent on their own, and
  says when the plant could not be read again afterwards instead of "the table shows what it holds now". The
  write log of values not sent while the connection is being restored is written in one go.
- **Not current** kept the stale rows of a server disconnected, or replaced by connecting again while its
  connection was being restored; they go now when live values start anew.
- A node whose namespace the server no longer has after a restart was told with the text of an error as its
  status; it is `BadNodeIdUnknown` now, as for a node the server does not have, and the lists say "not on this
  server".
- An Uncertain value is a value everywhere, as live values write it: **Read values into document** writes it and
  names it among its notes, the live page and the AAS server serve it with its status, and `uaaml read` and `uaaml
  watch` print it marked `uncertain (<status>, source <time>)` instead of the status alone.
- `uaaml watch` whose connection was not restored (another server at the address, another certificate) went on
  until `--for` or Ctrl+C and ended with 0; it ends at once with exit code 1 now.
- A lost connection listed its stale limits under **Watch limits** one by one, a change of the list for each; they
  are listed together now, as **Not current** does.
- The live values page said a server that does not answer, or did not answer in time, in English whatever the
  plugin's language; it says so in the plugin's language now, as its other texts.
- A node the server refused to watch was always "not on this server". The lists and the status line of live
  values give the reason now: "the server allows no more monitored items", "not on this server", "no right
  to read", "only over a secured connection".
- A binding into a namespace that an online change added while connected was "not on this server" until the
  next connection; the server's namespaces are read once more before that is said.
- A connection not restored because of the server's certificate says what is wrong with it (the clock,
  the CA's certificate or revocation list), not only the status.
- A folder of a server that dropped a browse continuation point (a PLC keeps few) was shown cut off without
  a word; the browse is made again once, and a list lost twice is said to be cut off. **Check server**
  does the same, instead of reporting the children it did not get as missing.
- **Certificate problems** are said plainly when trusting would not help: a certificate not valid now
  (the PLC's clock, or expired), one signed by a CA whose certificate or revocation list this computer
  lacks (with the folders to copy them into), one made for another host, one revoked. A CA-signed
  certificate was offered for trust, and once trusted the failure was taken for "the server did not
  accept this computer's certificate".
- Whether an alarm is acknowledged was asked of the server with a browse path the stack made inverse, which
  no server resolves; the client browsed instead, two requests more for each answer.
- **Keep document values live** took each change of quality in a call of its own on the editor's
  thread, with a search of the list **Not current**, a log line and the status line each: a gateway
  dropping 5 000 tags at once made the editor freeze. The changes that come together are taken in
  one call now, with the values, and told in one log line and one status line ("5000 value(s)
  without a valid value, 0 uncertain; see Not current"). Every attempt to restore a lost
  connection made all its values stale again; that happens once per loss now.
- **Not current** kept the rows of elements bound anew, unbound or deleted while values were kept
  live, and an element whose value was Bad before such a change and Good at once after it stayed
  "bad" for good. The list follows the bindings now, and the first value after a change always counts.
- After a lost connection was restored, **Not current** no longer named the elements whose value
  was Bad or Uncertain before: "stale since …" had taken their place and went with the outage. They
  show their quality again once the connection is back, until a value says otherwise.
- The limit watch listed a limit only when its value went out: a value within its limits that
  turned Bad, or went stale with its connection, was in no list, and the line above said "none out
  so far" during an outage. Such limits are listed now, and the line counts them ("1 limit(s)
  watched, 0 out now, 1 without a valid value, 0 stale").
- UncertainInitialValue, which many servers report before they have measured anything (often a 0
  right after they start), was taken as an Uncertain value: written into the document and judged
  by the limit watch, a false "Limit out". It counts as Bad now (`UaReadResult.Quality`): not
  written, not judged, named as without a valid value.
- The CSV files of **Check bindings** and **Limits** wrote "good" as the quality of a value stale
  while its connection was lost, and **Limits** also for a limit never read. They write "stale"
  and nothing now.
- **Save values…** kept a value by the name of its status, so the 0 of an UncertainInitialValue was
  saved as a value; it goes by the quality now.
- **History…** counted with this computer's local time plus the server's lead, which went wrong by
  the zone's offset for **today** (it began at midnight UTC); it counts in UTC now, today from this
  computer's midnight. A server clock that is not set (`ServerTimeAsync` throws now) or a server
  that does not tell its time within five seconds leaves this computer's clock.
- **Check bindings** told an Uncertain or stale value only by its colour, and a screen reader heard
  it as a good one. The value says "(uncertain)", "bad (status)" or "(stale since …)" now, and so does
  the row's name for a screen reader (`BindingCheckRow.ToString`). The CSV files' "stale" has its
  German word.
- The list **Not current** still showed with **Keep document values live** hidden under
  **Features**; it goes with it now.
- A watched, checked or limited value whose node the server refuses stayed "stale since …" after its
  connection was back, as it gets no value; it shows the server's refusal again, as before the
  outage. For the library: `UaClient.RefusedNodes()`.
- **Bind model…** below a selected object, and `uaaml bind --below`, rated a
  station's values far lower than against the whole server, though the
  variables proposed were the same: of the 37 values of the AAS example 1
  was sure, 35 were left to check and Ready got none, so `--apply` bound one.
  The variables' paths began below the object, so the station's name was in
  none of them and the model's ProcessingStation was taken for StationState.
  Their paths begin at the top now wherever the search starts; below
  ST30_Processing the 37 are sure or likely, as against the whole server.
- **Bind model…** and `uaaml bind` searched below another station than the
  model's bound parts that station does not have: the model of ST30 below
  ST10 took the swivel drive for its indexing drive, the ejection cylinder for
  its clamp cylinder and the ejection sensor for its drill's end sensor, as
  likely, with 13 more of ST10's values as sure. An element whose name has a
  word the object found for it lacks, while the object's name has one of its
  own (ProcessingStation and ST10_Distributing), now keeps nothing below it,
  and the dialog and the command line say which element does not seem to be
  which object. Against the whole plant and below its own station the model
  of each station is rated as before.
- The practice plant's alarms named their children (AckedState and the others) in the DI namespace,
  where the server had no such nodes; they are in the alarm's own namespace now, so a client can read
  whether an alarm is acknowledged.
- The inverse of Annex A wrote LocalizedTexts without their locale:
  `<Description Locale="en">` came back as `<Description>`, and so did
  DisplayNames, the descriptions of DataType fields and Arguments, EnumStrings
  and EnumValues, though Annex A keeps each locale as a LocalizedAttribute
  named after it. It writes the locale back (none for the `qaa`, `qab`, ...
  Opc2Aml names a text without one). `uaaml roundtrip` compared the text only
  and saw none of these losses (journal measurement R2-1: 6 716 locales); the
  locale of a DisplayName, Description, InverseName, field description or
  LocalizedText value is now a fact of its own beside the text, in the
  criterion of the text (5 353 in the 146 NodeSets). A DisplayName that is the
  BrowseName Opc2Aml does not write; its text comes back from the element's
  name (Annex A, Table A.5), its locale counts as lost on the way into AML
  (744 in 33 of the 146 NodeSets, CNC 679).
- `uaaml roundtrip`: a ValueRank of -1 that the original writes and the round
  trip leaves out counted as lost; UANodeSet.xsd gives a UAVariable and a
  UAVariableType the default -1, so the comparison takes the two as equal.
- `uaaml roundtrip --model-compiler`: compiles side by side failed at random
  with "wrote no NodeSet". The ModelCompiler opens every NodeSet it reads
  without sharing, so a required NodeSet another round trip read at the same
  time stopped it with an IOException, and the verdict looked only at the last
  12 lines of its output, where the stack trace had pushed that line out. The
  compiler now reads copies of its own of the required NodeSets, the verdict
  takes the first exception of the whole output, and with `-o` the whole
  output is kept in `<report>.modelcompiler/`.
- The export by the inverse of Annex A wrote NodeSets the OPC Foundation's
  ModelCompiler could not compile (found by `--model-compiler` in the round
  trip of the OPC Foundation's NodeSets):
  - A node two parents hold named the one met first as ParentNodeId, in a
    type often its MachineryBuildingBlocks instead of the type (Mining.General,
    Glass, Ijt.Base and 16 more); the compiler added the child twice. It names
    the parent as most models do now: a holder through HasComponent or
    HasProperty before one through HasAddIn, before a folder; then one no
    other holder holds; then the first. In an instance hierarchy the second
    holder's reference, which Opc2Aml keeps as an InternalLink, was lost; it
    is written now.
  - A method of an instance (IOLink, IA examples) was written as an object:
    Opc2Aml writes the method class there without brackets.
  - The RequiredModels were only the namespaces of the written nodes, in the
    order they were met (Extrusion_v2 Corrugator listed HaulOff without DI and
    Machinery). They are all models converted before the model, each after
    those it requires.
  - Nodes of another model that a node of this one holds (DI's
    `<ImageIdentifier>` in Powertrain, Machinery.Jobs in WireHarness) were
    written into the NodeSet a second time; they are referenced only.
  - A BrowseName that starts with a digit (Pumps `1XPhase` and `2XPhase`,
    IRDI) had no SymbolicName, and the compiler derived the same one for
    two nodes; the inverse writes the one the models write (`S1XPhase`).
- The inverse of Annex A on the libraries the OPC Foundation publishes (Opc2Aml
  1.2.9336): it read the empty ArrayDimensions list that version writes into
  every field definition as `ArrayDimensions="0"`, and the flag `AllowSubtypes`,
  spelled so there, not at all. Fields Annex A types with a class of the meta
  model (BuiltInType, AttributeId, ExplicitNodeId: UA i=15488, i=14273, i=537)
  were written without their DataType; they get Byte, IntegerId and NodeId.
- `uaaml roundtrip`, the split "lost on the way into AML / by the inverse": the
  set of NodeIds in the AML kept the base model's with their namespace, the
  comparison writes them bare, so every loss of the UA base model counted as
  lost on the way into AML. What an element in AML does not have
  (ArrayDimensions of a VariableType, ValueRank and IsAbstract the OPC
  Foundation's libraries leave out, a structure field Opc2Aml left out because
  it is called NodeId) counts as lost on the way into AML now, not as lost by
  the inverse. The comparison takes a field's DataType `i=24` and Value -1 as
  the schema's defaults where they are not written, and names a TypeId of the
  base model by its DataType also where the file lacks the encoding node.
  Chain C of the UA base model keeps 530 facts more (511 values, mostly
  Arguments, and 19 fields); of its losses none but Documentation is the
  inverse's. In the 146 NodeSets 32 fields more are kept (BaseDataType written
  as `i=24`).
- `uaaml roundtrip`, the same split: a String item of a list that holds white
  space alone, which Opc2Aml writes as an empty item, counted as lost by the
  inverse; it counts as lost on the way into AML now, as a scalar String does
  (9 values in IMM2MES and Pumps).
- `uaaml roundtrip`, the same split: a lost reference to an IRDI NodeId
  (`s=0112/2///61360_7#CBA031#001`) was read up to its first `#`, a node no AML
  holds, and counted as lost on the way into AML whatever the AML carried; its
  whole target counts now (592 lost references in PADIM, Powertrain and
  MetalForming).
- `uaaml roundtrip`: the null round trip (`--null`) read the written NodeSet
  back without text of white space, so a String of a line break and spaces
  (ADI, CNC and others) or an EUInformation with such a Description (DEXPI)
  counted as lost; it reads it as the originals are read now. A reference a
  NodeSet lists several times counts once (MachineVision.AMCM lists one eight
  times), an empty ParentNodeId counts as none, and the writer of the null
  round trip no longer stops at one (AMLBaseTypes). The criteria of chain C
  count the base model's own nodes when the base model itself is measured;
  before they counted none of its facts.
- The export by the inverse of Annex A wrote a value for a structure variable
  that has none: Opc2Aml gives its Value attribute the fields of the type
  without values, and the inverse wrote them as an ExtensionObject with empty
  fields (`<UnitId/>`, not a number), which Opc2Aml read back as 0. The fixed
  point of chain C lost these values (EUInformation, Range, TimeZoneDataType
  in 90 of 146 NodeSets). Such fields are no value now; a number, Boolean,
  date or Guid field without a value is left out instead of written empty;
  and the analysis no longer counts bare fields as a value carried into AML.
- The export by the inverse of Annex A wrote the items of an array field of a
  structure value (a `ListOfString` field, say) in the model's own Types
  namespace instead of the namespace of the item type, which OPC 10000-6 fixes
  for `ListOf` items; Opc2Aml could not read the written value back
  (PlasticsRubber.GeneralTypes in the fixed point of chain C). The field stays
  in the structure's namespace, its items take the UA Types namespace for
  built-in and base types and `<model URI>Types.xsd` for a model's own.
- `uaaml roundtrip`: a measurement check that failed (a fixed point Opc2Aml
  cannot read, a schema not found) stopped the NodeSet and dropped its
  criteria. The check is now reported as stopped, with its error; the
  criteria and the other checks stay.
- The export by the inverse of Annex A dropped the declarations of two types
  that hold each other (Robotics: AxisType holds a PowerTrainType,
  PowerTrainType an AxisType): it took the copy of a declaration that Opc2Aml
  writes inside the other type for the declaration and left the real one out
  as a copy. In chain C Robotics now keeps 34 facts more (4 323 to 4 357 of 4 457).
- **The editor crashed when a file was opened** while the plugin was shown:
  the editor unloads the document before it tells the plugin, and a selection
  reported in between made **Create alarm…** read the unloaded document. The
  plugin now takes an unloaded document for none (Rainer Drath).
- **Create alarm…** stayed grey when the editor had the value's `Value`
  attribute selected, as its attribute pane does when it shows an element; it
  takes the attribute's element now, as **Bind to element…** does since 0.5.3.
- The import dropped every non hierarchical reference from an instance to a
  type node, such as `HasCondition` from the base model's certificate groups to
  their alarm types (30 facts in each conversion, more in GDS and Eumabois):
  patch 0004, which keeps type nodes below Objects from being taken for
  instances, skipped them before it asked whether the reference makes a child.
  It now skips only children.
- The import gave a declaration held through `HasAddIn` (or
  `HasOrderedComponent`, or a subtype of `HasComponent` a model defines) the
  children of another declaration with the same name: Opc2Aml names the class
  of a declaration after the BrowseNames up to its type, but followed only
  `HasComponent` and `HasProperty`, so the second `Monitoring` AddIn of
  Machinery.Examples found the class made for the first and was written with
  its children and their NodeIds; its own were lost, and so were the non
  hierarchical references inside it (413 nodes in 8 of the 34 companion
  specifications measured). Opc2Aml patch 0012 follows every subtype of
  `Aggregates` and lets a node take only a class made for it.
- The import left out a declaration that its type holds through `Organizes`
  or another hierarchical reference that is not a kind of `Aggregates`, such
  as the `<ImageName>` a folder of the AutoID reader types organizes, and
  everything below it: Opc2Aml built a class from `Aggregates` references
  only. Opc2Aml patch 0013 takes such a declaration (a node with a
  ModellingRule, placeholders included) through the reference that holds it;
  the export by Annex A writes that reference and the ParentNodeId back. The
  models whose AML library the OPC Foundation publishes (UA, DI, Safety and
  the three UAFX models) are left as published, a deliberate deviation from
  Annex A, A.1, for two reasons: documents keep the class paths and IDs of
  the published signed libraries that every other tool uses, and applied to
  them the rule would grow the base library from about 38 to 114 MB in every
  conversion (14 555 class elements more, mostly expanded placeholders).
  Elsewhere the import follows A.1.
- The import left out the value of a VariableType: Opc2Aml gave the class a
  `Value` attribute without it, so a type's default value (TMC's quantity
  types, PNRIO's configuration structures, UAFX's address types; 30 values
  in 12 of the 146 NodeSets measured) was lost, while Annex A, Table A.7,
  maps the Value of VariableTypes as that of Variables. Opc2Aml patch 0014
  writes it; a declaration of the type without a value of its own still has
  none, and the export by Annex A writes the type's value back.
- The import wrote no value for a Variable whose value has another shape
  than its ValueRank states: Opc2Aml chose the list form from the ValueRank
  alone, so the 235 Variables of AML Libraries that hold a list of Arguments
  without a DataType or ValueRank, and 35 Variables of ValueRank 1 with a
  single value (I4AAS `Keys`, PNRIO, PlasticsRubber, PNENC, IOLink), arrived
  with an empty `Value`. Opc2Aml patch 0015 takes the form from the value
  (Annex A, A.3.4); the ValueRank attribute keeps what the NodeSet states,
  and the export by Annex A reads a list of items of their own types back.
  A `ListOfByte` stays a list of bytes: its value decodes like a ByteString,
  so the form is taken from the element of the NodeSet there (POWERLINK,
  7 nodes, which were written as a scalar `Byte` holding 0).
- The import replaced the value of an `EnumValues` or `EnumStrings` Property
  of a Variable by a constraint that lists the display names or texts:
  the numbers and descriptions of the entries, their locales and the value
  itself were lost (189 `EnumValues` in 14 and 76 `EnumStrings` in 9 of the
  146 NodeSets measured). Opc2Aml patch 0016 writes the entries as the value,
  in the form Annex A gives lists, structures and LocalizedTexts (A.3.3,
  A.3.4, A.3.7.2), and keeps the constraint; the export by Annex A reads them
  back.
- The import wrote an enumeration field of a structure value empty when the
  name of its field holds an underscore: Opc2Aml read `NST_6_6` (the field
  `NST_6` of MachineVision's `SystemState`) or PNRIO's `CURRENT-4-20_mA_0` as
  no field at all. Opc2Aml patch 0017 takes the number after the last
  underscore of the XML encoding's `Name_Value` (Annex A, A.3.5, writes the
  name).
- The import wrote an empty Description as the text `(null)` (441 in 6 of
  the 146 NodeSets measured: DEXPI, AML Libraries, MachineVision AMCM,
  ISA-95, AML Topology and BaseTypes), and the export by Annex A wrote that
  text back. Opc2Aml patch 0018 writes an empty text as an empty value
  (Annex A, Table A.5 and A.3.7.2), with its locale; the export writes it as
  an empty `<Description/>`.
- The import gave the attribute type `SByte` the data type `xs:Byte`, which
  XML Schema does not define. Opc2Aml patch 0019 writes `xs:byte`, as Annex
  A, Table A.2, names it (AutomationML library guideline, A_NKA_02).
- The import marked the attributes that only have meaning on a type with
  `OpcUa:TypeOnly`; Annex A (A.3.1, A.11.2.2, Table A.8) names the marker
  `OPC:TypeOnly`, and a tool that looks for that found none. Opc2Aml patch
  0020 writes `OPC:TypeOnly`. Documents written before, and the libraries the
  OPC Foundation publishes, keep the old spelling; both are read alike.
- A converted document did not say who wrote it: its CAEX
  `SourceDocumentInformation` was empty, while the AutomationML library
  guideline asks a library file to identify itself (A_NM_01). Opc2Aml patch
  0021 fills it as CAEX 3.0 defines it, with the converter and the converted
  model (`OriginProjectTitle`); a document AMLOpcUa converts names AMLOpcUa,
  its version, `https://github.com/hsu-aut/AMLOpcUa` as `OriginID`, and its
  vendor. The time of writing is unchanged.
- Every library and class of an import carried the version `1.0.0`,
  whatever the release of the model. Opc2Aml patch 0022 gives the libraries
  of a model and their classes the model's version as a semantic version
  (AutomationML library guideline, A_V_01 to A_V_03): the NodeSet's
  `ModelVersion` where it states one, else its `Version` without leading
  zeros in three parts (`1.05.07` becomes `1.5.7`, `1.01` becomes `1.1.0`).
  OpcUaLibInfo keeps the model's own `Version`, as OPC 10000-83 7.7 asks.
- The libraries of an import had no ID, nor had the `ListOf` attribute types
  and the types of the metamodel libraries (in DI 370 elements). Opc2Aml
  patch 0023 gives them IDs derived from the namespace and the name, as the
  other IDs are derived from NodeIds, so a second conversion gives the same
  IDs (AutomationML library guideline, A_AE_ME_07).
- An empty value of a variable, an empty String, ByteString or
  LocalizedText and an empty array, was imported like no value: the
  attribute had no Value element, and the export by Annex A wrote the node
  without a value. Opc2Aml patch 0025 writes an empty value as an empty
  Value element and an empty array as its ListOf attribute with an empty
  Value and no items (Table A.7: only a value that is not present is
  NULL); the export reads them back. An array with items of an empty text
  (IOLink's EnumStrings, 246 of 255 entries) came back without any entry;
  now it comes back whole. A value of white space alone is still lost:
  Opc2Aml drops it when it reads the NodeSet, and Aml.Engine when it loads
  a document.
- `uaaml roundtrip` counted a String of white space only as lost when it was
  the value, and as kept when it was an item of a list: the items were
  compared trimmed (9 values in the run of record, IMM2MES 7, Pumps 2). A
  String or ByteString item now counts as written, as a scalar does, and is
  lost on the way into AML where the AML holds it empty.
- A DateTime value was written with the offset of the converting machine but
  the UTC clock time (`2026-05-01T00:00:00Z` became `2026-05-01T00:00:00+02:00`
  in Germany in summer), two hours off for any other reader of the AML, and
  the AML differed between machines. Opc2Aml patch 0034 writes it in UTC
  (OPC 10000-6 5.3.1.6). The export by Annex A reads documents converted
  before as it did.
- A value written `<LocalizedText/>`, without Text, was imported like no value
  (146 values of the OPC Foundation's NodeSets): patch 0025 wrote an empty
  Text, not a missing one. It is the same value as an empty text (OPC
  10000-6 5.2.2.14 omits the Text when it is null or empty), and Opc2Aml
  patch 0033 writes it as one, an empty Value element (A.3.7.2), with its
  locale; the export by Annex A writes it back. `uaaml roundtrip` counts a
  LocalizedText without Text and one with an empty Text as the same value.
- The inverse of Annex A left out every value of a structure with optional
  fields, which needs an EncodingMask Annex A does not keep. It writes the
  mask from the optional fields that hold a value in the AML and only those
  fields (OPC 10000-6, 5.3.6), and a field that allows subtypes as an
  ExtensionObject of its own DataType. On the NodeSets of the run of record MachineVision
  keeps 312 of 355 values (300 before), Machinery Result 32 of 50 (27).
- No class, attribute type or interface class of an import carried a
  Description in its header. Opc2Aml patch 0024 writes the node's
  Description there (the English text, else the first), for types, the
  classes of declarations, interfaces, ReferenceTypes and DataTypes
  (AutomationML library guideline, A_AE_ME_03 and A_AE_ME_05). The attribute
  `Description` of Annex A stays as it was. The export by Annex A does not
  read the header, so a DataType or ReferenceType still comes back without
  its Description; the documentation of a model (`uaaml doc`) shows it
  now.
- The import ended in a NullReferenceException of Opc2Aml on a NodeSet that
  has no `<Models>` element but uses other models' namespaces (UA-Nodeset's
  `Pumps/instanceexample.xml`, which uses Pumps, Machinery and DI): Opc2Aml
  then takes the first namespace as the model and requires only the UA base
  model, so the types of the others are never loaded. Such a NodeSet, one
  without `<Models>` whose NamespaceUris hold more than one URI, is now
  refused before Opc2Aml runs, with the file and its namespaces named and the
  advice to add a `<Models>` element with the model and its RequiredModels
  (`uaaml convert`, `import`, `roundtrip` and the plugin's import). A NodeSet
  without `<Models>` and with one namespace is converted as before.
- **Watch limits** never reported an overflowing sensor: a value of plus or
  minus infinity counted as one that cannot tell the limit. Infinity beyond a
  finite limit is out now; NaN still tells nothing.
- **Write model values to the plant…** left "Comparing the model's values with
  the plant …" in the status line while its window was open, and for good when
  it was closed without writing. The status line now says how many values
  differ, and how many are in conflict or hold no value, and after closing
  without writing that nothing was written (not when another document was
  opened meanwhile).
- **Write model values to the plant…** wrote one element's value to a variable
  that another element, bound to the same variable, gave a text that is no
  value of its type: such a text was left out of the conflict. Different texts
  for one variable are a conflict now, valid or not.
- **Connect all** connected a server the document names only by its address
  with the switch **Secure** of the connection band, off for the practice
  plant, so without security and without asking. A server is connected secured
  now unless it was connected without security before. A server named only by
  its address is found by that address among the servers connected before, and
  a server never connected is asked for, with **Secure** ticked; one without
  secured endpoints was else refused every time.
- **History…** asked the server for the source's time only, so a value with
  only the server's time was left out instead of shown at that time; a page
  that failed as a call after others had come (a timeout, the connection lost)
  threw away the values read before. Both times are asked for now, and the
  values before stay, shown as stopped. **Save as CSV…** says in its last
  lines where the server stopped and how many values had no time.
- The CSV of **Check bindings** and of **Watch limits** passed each value
  through a floating point number: `0012` became `12`, an integer above 2^53
  lost its last digits. The value is written as the server gave it, with the
  spreadsheet's decimal sign. Both files have a column **Server** now, added
  as the last column so a spreadsheet that reads by position finds the others
  where they were; a row can be told to its server where several are
  connected, and a row of none of them leaves it empty.
- **Bind from signal list** took an element bound to the same NodeId on another
  server for bound already, so twin plants with the same NodeIds could not be
  bound from one list. The server is compared too.
- **History…**: a server that stopped partway with a bad status showed the
  values it gave before under "The server gave no history"; the line now says
  it stopped after them, with the status code. A value without any time was
  drawn in the year 1; it is left out and counted. **Show** read a time whose
  start was not before its end; it refuses that now.
- **Asset Administration Shell…** and `uaaml aas` wrote a mapping (AIMC 1.0 and
  2.0) for an interface without an address, which has a runtime connect to
  nothing. Such an interface is described, but not mapped.

### Security

- System.Text.Json 10.0.16, up from 10.0.8, which the OPC UA stack brings: two denial of
  service advisories of December 2026 (GHSA-jhxf-6qff-p2jg, GHSA-mr7c-36pq-2g89).
- A server certificate made for another host than the one connected to was taken by the stack's client
  without a word, with `--accept` even unasked. Such a certificate is now refused when accepted unasked
  (pin it with `--accept=<sha256>`), named in the trust question (row **Host**), and, once trusted,
  warned of at every connect.
- Signal lists from Excel, external libraries and XML text compared in NodeSets
  are read without a DTD, as NodeSets and documents already were.
- An .xlsx signal list, the root document of an .amlx container and a UAFX Descriptor that would
  unpack to far more than they hold (more than 200 times their packed size for a
  part above 1 MB, or beyond a size limit) are refused with a sentence.
- An external library a document references is opened as given, as the AutomationML Editor
  opens it, a share (`\\server\AML\Libs`) too, without a DTD; one at an address that is no file
  (`http://…`) is not fetched, and the log says so.
- The live values page and the AAS served live answer a failure with a plain
  "The answer failed" and write the reason into the plugin's log, not to the
  client; another computer may hold at most 16 of their 64 connections at once, this computer 48,
  and one more is answered 503 with Retry-After.
- A connection that is neither signed nor encrypted is asked for once per connection, in the plugin's
  connection band, **Add server…** and **Connect all**.
- `uaaml` refuses `--accept` (trust any certificate) together with `--user`, so a password never goes
  to a server whose certificate nobody checked.
- A write, call or acknowledgement whose row in the write log cannot be written is not sent.
- The two rows of one write stay together in one file of the write log, and the programs of a Windows
  session append through a named mutex; a failure after a write was sent never surfaces as an error of
  the write.
- The policy's locks are kept by the client library and the servers themselves, not only by greyed
  commands: a locked write, call or acknowledgement throws, a server asked to listen on the network
  while that is locked does not start.

## [0.5.3] - 2026-11-21

### Added

- **Bind by dragging**: an element dragged from the editor's InstanceHierarchy
  onto an object or a variable in the address space (Server tab) is bound to
  it, as with **Bind to element…**: the node's address as its NodeId attribute
  and, for a variable, a Value attribute; asking first when the element is
  bound to another node. The node is marked while the element is dragged over
  it (Rainer Drath).
- **Bind to element…** chooses the element selected in the editor, also when
  one of its attributes is selected: its name is in the search field, and Bind
  or Enter binds it (Rainer Drath).

### Changed

- **The line for a document of another AutomationML edition** is short:
  "AutomationML Edition 3.0 (currently not supported)"; a CAEX version of no
  edition is named by it, "CAEX 3.1 (currently not supported)" (Rainer Drath).

## [0.5.2] - 2026-11-21

### Added

- **The AutomationML edition of the open document** is named in a line above
  the tabs. AMLOpcUa works with AutomationML Edition 2 (CAEX 3.0,
  AutomationML 2.x). A document of another edition, such as Edition 3 with its
  references by ID, is left alone: the line warns, no command reads or
  changes it, and the commands for a server go on. `uaaml` refuses such a
  document with exit code 1, and importing into one is refused. How it is
  done: [docs/aml-editions.md](docs/aml-editions.md) (Rainer Drath).

## [0.5.1] - 2026-11-20

### Security

- System.Security.Cryptography.Xml, which signs and checks UAFX Descriptors,
  from 8.0.2 to 8.0.5: CVE-2026-96222 (spoofing), CVE-2026-96958 and
  CVE-2026-26171 (denial of service). The package's third-party notices name
  it and System.Security.Cryptography.Pkcs now.

## [0.5.0] - 2026-11-20

### Added

- **Events and alarms** of the connected server are listed below the address
  space, beside the watched values: each change a row of its own, the newest
  first, with time, source, severity, message and state. "Only open alarms"
  shows each alarm once, in its last state, while it is active or not
  acknowledged, the alarms of the current connection only; "Severity from"
  hides the lesser ones. New rows go on top without moving the list. Events are received
  from connecting on (a setting leaves that to More ▾ › Receive events), the
  alarms already active come at once (ConditionRefresh), the rows stay across
  connections with a row for each, and the list holds at most 10 000 rows. A
  new alarm from severity 500 on is told in the status line.
- **The practice plant raises alarms** (OPC 10000-9): the drill spindle
  overloaded, the magazine empty, the PLC load high and the robot controller
  offline, each about every one to two minutes. The values they watch move
  slower than the others (a wave of two minutes, a change every minute), so
  an alarm stays long enough to be read and acknowledged. The alarms hang off
  their objects by HasCondition only; the plant's hierarchy, and what "Take
  into document" takes, stay as they were.
- **The document server raises the alarms the document describes**: an
  element that is an instance of ExclusiveLevelAlarmType (with HighLimit or
  LowLimit) or OffNormalAlarmType from the UA base library, as OPC 10000-83
  Annex A writes it. The object above the watched value is the event source,
  the alarm hangs below it, where Create alarm… puts its element, and both the
  simulation and edits of the document move it. Its InputNode and NormalState name their
  elements by ID as well (an attribute `refNode` of the AutomationML object
  reference types), so renaming or moving the value keeps the alarm working.
  Alarms of other classes are served as objects, as before, and the log says
  why.
- **Acknowledge…** below the event list acknowledges the selected alarm
  (OPC 10000-9 Acknowledge), after asking as Write value… does, with a
  comment if one is given. It is offered for the newest state of an alarm
  that is not acknowledged; when the alarm changed meanwhile, the status line
  says so. The acknowledged state comes from the server as a row of its own.
  Both servers of the plugin let their alarms be acknowledged.
- **Create alarm…** beside New instance… creates an alarm for the value
  selected in the editor: above or below a limit for a number, away from its
  normal value for a boolean, with a severity (Info 200, Warning 500, Fault
  800 or one of one's own) and a text. The name and the text are proposed.
  A document without the OPC UA base library is offered to import it first.
  The limit is a number of the value's type. The Check tab finds alarms that
  watch no value (UA009), whose limit is no number (UA010), state alarms on a
  value that is no boolean (UA011), a watched value that is no number (UA012),
  a severity outside 1 to 1000 (UA013), and a limit alarm with both limits, of
  which the servers watch HighLimit only (UA014).
- **Export NodeSet** (Annex A, inverse) writes the InputNode and NormalState
  of an alarm as the NodeIds the export gives the elements they name, so an
  alarm on a value of one's own model points to that value in the NodeSet too.
- **Save events…** saves the event list, the oldest row first, as a CSV
  file (time in UTC, server by its name, source, severity, message, state,
  comment, user, condition, event type, EventId), or as an attachment of an
  element: the file goes beside the document, and the element gets an
  ExternalDataReference to it (AutomationMLInterfaceClassLib). For a
  container (.amlx) the attachment is preselected and the file goes beside
  the .amlx; when the container is saved, the AutomationML Editor offers to
  take the file in. The plugin reads where the container is from the
  editor's window, which tells plugins no path for it; where it cannot, the
  file goes to `%LOCALAPPDATA%\AMLOpcUa\attachments`.
- **Bind model…** binds a whole model of one's own to a server at once,
  instead of one dialog per value. For each value of the model (an element
  without elements below it, or one with a `Value`) the plugin proposes the
  variable whose path has the same words: its own name counts most, a word
  few variables have more than one most have, short forms and a few German
  words count as the same word (Temp, Drehzahl, ST, MD, DV), and an element
  that stands for an object of the server keeps the values below it there.
  Numbers in names must agree and kinds of value must fit. The sure
  proposals are ticked in a table; for the others the next candidates are
  offered. **Save report…** lists every value with its variable and the
  variables no value got. On the command line: `uaaml bind <endpoint>
  <doc.aml> [--model] [--below] [--report] [--apply]`, which binds only with
  `--apply`. Library: `OpcUaAml.Binding` (`ServerVariables`, `ModelBinder`).
- **Write value…** writes a value into the selected variable of a running
  server, and **Call method…** calls the selected method on the object above
  it, with a field per input argument and the server's answer and outputs
  below. Both say first that a PLC may act at once. What is typed is checked
  against the data type before anything is sent (whole numbers within their
  range, a point or a comma for decimals, ISO 8601 times, Base64, arrays
  separated by spaces); a variable the server lets only be read is not
  written. Library: `UaClient.DescribeVariableAsync`, `WriteValueAsync`,
  `DescribeMethodAsync`, `CallAsync`, `ValueEntry`.
- **The document is served with types.** With **with types** (on by
  default; `uaaml serve <doc.aml> --types`), an element whose class is a UA
  type is served as an instance of that type, and the types come along from
  the NodeSets of their models and the models those require, below Types,
  with their instance declarations, encodings and namespace metadata. The
  instances a model declares itself (DI's DeviceSet) stay out; each model is
  offered as its NamespaceFile, so another client can take the types. A
  model whose NodeSet is nowhere is named in the status line, and instances
  of its types stay plain objects. Library: `AmlServerOptions.WithTypes`,
  `Folders`, `AmlServerHost.ServedTypes`, `MissingTypes`.
- **Save values…** beside the watch list saves every value the watch
  received, with the time it arrived, as a CSV file with semicolons: what the
  watched variables did, to open in a spreadsheet. The last 100000 values are
  kept; stopping the watch clears them, disconnecting does not. Library:
  `WatchRecording`.
- **Find servers…** beside the endpoint box asks a discovery server (the
  Local Discovery Server at port 4840 of a computer, or a server about
  itself; OPC 10000-12 FindServers) which servers it knows, shows the
  endpoints of the one chosen with their security and the users they admit,
  and takes the address into the endpoint box, with **Secure** set to match.
  Library: `UaDiscovery.FindServersAsync`, `GetEndpointsAsync`,
  `DiscoveryUrl`.
- **Check server** checks a running server against the types its instances
  claim, what commissioning asks of a PLC: for each Object and Variable below
  the selected node (or the whole server), the Mandatory children its type,
  the type's supertypes and its parent's declaration declare, and the
  NodeClass, type and data type of each child (a subtype is fine), abstract
  types and MandatoryPlaceholders without a child (rules SV001 to SV007). The
  types are read from the server; nothing is taken into the document. The
  findings go to the Check tab. Command line: `uaaml check-server <endpoint>
  [--below <node>] [--limit <n>]`, exit code 1 on errors. Library:
  `ServerChecker`.
- **UAFX Descriptors** (OPC 10000-83). **More ▾ › Save as UAFX
  Descriptor…** on the Namespaces tab writes the document as an AML container for OPC UA FX
  offline engineering: the document as Root AML file, the manifest of
  Annex J (identifier, version, and the OPC UA FX version read from the
  document's FX library), the files you attach (an attached Descriptor is
  embedded as one), and an XML signature as Annex I shows it, made with a
  certificate the plugin keeps, one of the Windows store or a .pfx; **New…**
  makes a self-signed one. **Check a UAFX Descriptor…** checks one received:
  the manifest, the Root AML files, the relationships and content types, every
  signature (each file signed and unchanged, the UAFX Offline Security
  Policies of OPC 10000-84, the certificate's use, validity and chain) and
  embedded Descriptors, with the findings (DX001 to DX016) on the Check tab.
  **Trust signer…** trusts a signer after showing its fingerprint. Part 83
  leaves the manifest's relationship type empty; the plugin writes
  `http://schemas.opcfoundation.org/container/relationship/Manifest` and finds
  a manifest by its content. On the command line: `uaaml descriptor create`,
  `check` and `certificate`. Library: `OpcUaAml.Descriptors`
  (`DescriptorWriter`, `DescriptorChecker`, `PackageSignatures`). See
  [docs/descriptor.md](docs/descriptor.md).

### Changed

- The OPC UA .NET Standard stack is 1.5.378.196 (from 1.5.378.176), the
  newest fixes of the same release line, still under the MIT license.
- **The tool bars wrap, and commands used now and then are behind More ▾.** A
  narrow pane put the last commands of a tool bar behind a small arrow, which
  the editor's theme does not show to a screen reader, and a menu button there
  did not open its menu. A row now wraps into a second line. **More ▾** holds,
  on the Namespaces tab, **Cloud Library…**, **Companion specs…**, the UAFX
  Descriptor commands and **Link VDI 3682…**; on the Server tab, **Count
  nodes**, **Check server**, **Bind model…**, **Read values into document**,
  **Save values…**, **Write value…** and **Call method…**. **Show me** in the
  lessons opens it.

### Fixed

- **Bind model…** proposed the practice plant's PartsCounter, as likely and so
  ticked, for the station's RevisionCounter. The folders ParameterSet and
  MethodSet that OPC UA DI keeps a device's parameters and methods in no
  longer count as words of a variable, nor as a level between it and its
  device. Where the names stay ambiguous, the proposal is left to check.
- **Save values…** had a value once more for every variable already watched
  each time one more was added: watching it starts the watch again, and the
  server sends the current values again. Such a value is kept once now; one
  that changed meanwhile is kept.
- **A node reached by several references was listed several times** below
  its parent in the address space, and Take into document saw it as often: a
  server's notifier hierarchy puts a HasNotifier beside the HasComponent that
  holds a node, as the document server does for the alarms of the document.
  It is listed once now, by the reference that holds it.
- **Bind model…** and `uaaml bind --apply` replaced a binding by a browse
  path, an alias, a BPR DataVariable or the older aml-opcua-variable with the
  NodeId of another variable; such an element counts as bound now, and where
  the server resolves its browse path or alias, its variable is no longer
  proposed to another value. Below a
  node the server does not have, `uaaml bind` and `uaaml check-server`
  passed with nothing found; they fail now. Nodes that could not be browsed
  are named, and `--apply` then binds nothing. The count of variables without
  a value agrees with the report.
- **Check server** checked a node reached on two ways (two folders, a circle
  of Organizes) once per way; it is checked once.
- **Serve with types**: the children of an instance of a served type had the
  document's namespace in their BrowseName, not that of their declaration, so
  a client browsing by the type's names found nothing and Check server called
  them missing.
- `uaaml` refuses options it would pass over: `check-server --limit` that is
  no number, `serve --types` with `--nodeset`, `--search` without `--types`, a
  `--port` that is no port. **Find servers** keeps a port typed that is the
  scheme's default (`https://host:443` became port 4840).
- Commands of the **Server** tab that went wrong around other work:
  **Bind model…** offered and bound the models of the document open when it
  started, though another was open by then. **Write value…** read the
  variable without holding the plugin busy, so another command could start
  and lost its busy state when the write ended. **Keep document values live**
  stayed disabled when another document was opened while it started. **Check
  server** left **Trust signer…** of a Descriptor checked before beside its
  findings. With a method selected, **Bind to element…** and **Count nodes**
  were enabled and **Instances of a type…** searched below the method.
- **Stop watching** let values still on their way into the recording, so
  **Save values…** saved them; a watched value now has its unit from the first
  value on. Enter on a finding of **Check server** says that it is about a node
  of the server. Enter in the field of **Find servers** searches instead of
  taking the server found before. A report or certificate that cannot be
  written is said in its dialog.
- Screen readers: the message line of a dialog is read out when it changes,
  and the endpoint field comes before **Find servers** in Tab order.
- **UAFX Descriptor check**: a Descriptor could pass as valid and trusted
  though files had been added or replaced: as zip entries the package library
  passes over, as parts given the content type of a signature in the unsigned
  `[Content_Types].xml`, or as relationships a Relationships Transform left
  out. A Descriptor signed anew by anyone passed `uaaml descriptor check`. Now
  an entry beside the parts is an error (DX017), the signatures' scope follows
  the relationships, a signer nobody trusts is an error (OPC 10000-83 7.8.2),
  a signature is valid only when no rule finds it wrong, and trust is offered
  only for a valid one. Every certificate of the chain is held to the key
  lengths and curves of the policies, and to the hash an RSASSA-PSS signature
  names in its parameters (SHA-1 where it names none), revocation lists are read where a
  certificate names one, and a crafted file no longer ends the check with an
  exception. The plugin's signing keys are encrypted for the user's account;
  `uaaml descriptor certificate` writes a key file only with a password.
- **Write value…** and **Call method…** could send a value other than the
  one meant: a date such as 01.02.2026 went out as 2 January (only ISO 8601,
  2026-02-01, is taken now), a number beyond Float or Double as Infinity (it
  is refused now), a Byte array as a ByteString (it goes as an array of Byte,
  and the dialog shows its numbers instead of Base64). Array elements with
  spaces are typed in quotes, so a text array can be written back unchanged.
  In German, the range of a whole number no longer reads "0 to 255".
- **Save values…** saved an Uncertain value without its value. Numbers and
  the list separator now follow Windows' regional format, so a German
  spreadsheet reads 1200,5 as a number, and a text that starts like a formula
  stays text.
- **Take into document** while values are kept live: what it did ("… Press
  Ctrl+S to save") was replaced after less than two seconds by "Live: now
  also …". The status line now shows a message five seconds before live
  values say that they follow new elements.
- **Call method…**: a screen reader read "Answer of the server" instead of the
  answer, and did not announce it. It now reads the answer and announces each
  new one.
- **Settings ▾ › ModelCompiler…** chooses the ModelCompiler a ModelDesign is
  compiled with; the path was a field of the settings file only.
- **A failed download from the UA Cloud Library**, for models an import
  requires, ended as "cancelled: required models are missing". The dialog of
  the missing models now comes back and says why, as it does for the OPC
  Foundation; the download can be cancelled.
- **Call method…** could not be used: the address space showed no methods,
  filtered with what **Take into document** takes, which leaves methods out.
  It shows them now; they are still not taken.
- **Save values…** was disabled right after **Watch** until another node
  was selected; it is enabled as soon as a value is watched.
- **Cancel** now also stops counting the nodes a selection takes, reading
  the current values (the document stays as it was), and compiling a
  ModelDesign with the ModelCompiler, whose process ends; searching instances
  of a type, publishing to the UA Cloud Library, and starting the document
  server, which then frees its port.
- **Closed while working:** a watch of values, or the NodeSet read from a
  server, that came back after the plugin closed was kept or reported to the
  closed plugin; it is now ended quietly.
- **Keep document values live**, taking up new bindings, now counts the
  bound values the server lacks in the status line, as it does when it
  starts.
- **The filters above the address space** (Leave out properties, Objects
  only, Show Server object) reloaded it on a click only. Ticked through UI
  Automation, as a screen reader does, the box changed and the address space
  stayed as it was. They now reload whenever they change.
- **Keep document values live** followed only the elements bound when it
  started: a copy of a bound element, or an element bound with **Bind to
  element…** meanwhile, got no values until live was switched off and on
  again (a mirror did, as it shows its master's attributes). It now looks
  every two seconds whether the bindings changed, follows what was bound,
  copied or rebound, drops what was deleted, and names it in the status line
  (Rainer Drath). Library: `LiveValues.FollowChangesAsync`, `BindingSet`.
- **While values were kept live**, each value took the status line within a
  second, so what another command said ("The watch has received no value
  yet", a variable that can only be read) was gone before it could be read.
  Another message now stays five seconds before live values take the line
  again.

## [0.4.2] - 2026-11-16

### Fixed

- **No server could be reached when another plugin brings an OPC UA stack of
  its own,** such as MTP Control: connecting failed with "(BadDecodingError)
  'Could not process OpenSecureChannelResponse.'", for the practice plant as
  well, and the plugin's own servers could not read a client's request. The
  stack (1.5.378) takes its message types from the first Opc.Ua.Core in the
  process, also from one another plugin loaded in a load context of its own.
  Connecting and serving now put the plugin's own message types in place
  first (`OpcUaStack.UseOwnTypes`); other plugins keep theirs (Rainer Drath).

## [0.4.1] - 2026-11-16

### Added

- **Units come into the document.** Reading values once, keeping them live
  and taking nodes write the unit the server states (EngineeringUnits) as the
  CAEX Unit of the `Value` attribute where it has none; a unit the model gives
  stays. The units of all bound values are read in two requests
  (`UaClient.ReadEngineeringUnitsAsync` for a list, by TranslateBrowsePaths),
  once when values are kept live, since a unit does not move.
- The watch list has a column **Unit**: the unit the server states for the
  variable (EngineeringUnits), read once when it is added. A screen reader
  names it after the value.

### Fixed

- **A design of a model that builds on another did not compile** without
  that model's NodeSet given with `--include`: the ModelCompiler stopped with a
  stack trace on the first type of the other model (MPS 500 on DI, for
  instance). `design compile`, `design import` and the plugin now give the
  compiler the NodeSets of the models the design requires, from the bundled
  models and the folders searched (`--search`), each after the models it
  builds on; a model none of them holds is named before the compiler runs
  (`ModelCompilerTool.Includes`, `CompileOptions.Catalog`).

## [0.4.0] - 2026-11-15

### Added

- **The node details follow live values.** With document values kept live,
  the Value beside the address space showed the value read when the node was
  selected, while the document followed the plant. It now changes with the
  document. `LiveUpdate` names the node it comes from (`Address`).
- **Short videos.** The README and the package page show modeling a type of
  your own up to an instance (`docs/modeler.gif`); the manual shows Add
  missing Mandatory children after a newer type (`manual/upgrade.gif`),
  binding a plant model of your own (`manual/bind.gif`) and serving the
  document with units (`manual/serve.gif`); the ModelDesign page goes from
  the model to C# code (`manual/modeldesign.gif`).
- **Units.** A `Value` whose attribute has a CAEX Unit is served with the
  property EngineeringUnits (EUInformation, OPC 10000-8), so a client knows
  that 1450 are revolutions per minute. The unit is looked up in the OPC
  Foundation's UNECE table (`units/UNECE_to_OPCUA.csv`, embedded): by symbol
  (`°C`, `mm`), a plain-text spelling (`1/min`, `rpm`, `m2`, `Nm`), code or
  name; any other unit is served as written, with UnitId -1. The Node details
  show a variable's unit where its server states one
  (`UaClient.ReadEngineeringUnitsAsync`, `EngineeringUnit`).
- The "?" beside the server commands offers lesson 4 (binding your own
  elements) beside lesson 3; no "?" led to it before. `HelpTopic.AlsoLesson`.
- A step of a path (`uaaml read`, `UaClient.ResolveAsync`) may carry the
  namespace index of its BrowseName (`/2:Plant/2:Pump1`); it then matches
  that BrowseName only, for children that share a name.

### Changed

- The Modeler tab brings NodeSet.js 0.3.1: the tooltip of **+ machine**
  cites OPC 10000-16 for state machines instead of OPC 10000-5 Annex B.
- **Libraries carry the notice of their NodeSet.** The NodeSets of the OPC
  Foundation hold their copyright and licence (MIT) in a comment at the top;
  Opc2Aml left it behind and wrote "© OPC Foundation" into every library,
  whoever published the model. Each library of a model now carries the
  notice of its NodeSet in CAEX's Copyright, from a new conversion or the
  cache. A NodeSet without a notice keeps Opc2Aml's text; the libraries of
  Annex A's meta model are not touched. `NodeSetInfo.ReadNotice` reads it.
- **The documentation answers a second round of test readers** (an
  AutomationML engineer new to OPC UA, an OPC UA developer new to
  AutomationML), each statement checked against the code: bindings and
  another server (they move only through Copy without server addresses…),
  no bulk binding, what a class dragged from the library gives compared with
  New instance…, how a planned element gets its NodeId, where `uaaml` lies
  and how to call it, what the document server does with a NodeId used
  twice, what a client sees of properties, how values of other types are
  written, methods as InternalElements of `UaMethodNodeClass` (not
  SystemUnitClasses), the ModelCompiler package, the editor in five steps
  for OPC UA developers, one statement of the first conversion time, a new
  document saved before the first import (also in the lessons). The
  in-plugin glossary has Server, Client, Security policy, Object, Variable,
  Method, BrowseName and Subscription. The usage text gives the default port
  of `serve` and `--compiler` in the synopsis of `design`.

### Fixed

- **Libraries that did not change are kept.** Every model that requires DI
  brings the UA base model and DI along, converted anew with new IDs, and
  with Replace existing libraries on (the default) they replaced the
  document's copies although nothing in them had changed. A library that
  says the same as the document's, its IDs aside, is kept now
  (`LibraryMerger.SameContent`). Machinery imported beside the MPS 500 types
  and 188 taken nodes replaced 11 libraries in 5.3 s; it keeps them now and
  merges in 3.1 s.
- Values are written and taken elements announced to the editor with its
  automatic reference updates off (`EditorServices.WithoutUndo`,
  `EditorServices.Announce`). Neither changes a reference, and a lookup
  service that held no tables for the document reported every reference as
  updated when it built them: 153 751 times for the UA base model and DI.
- **Show me found no button in a toolbar's overflow.** With the plugin
  narrow, the last buttons of a toolbar go into its overflow, and Show me
  framed nothing: lesson 3, step 8 (Watch). It now opens the overflow.
- **Lesson 3 pointed at a speed the document does not hold.** The drives'
  speeds lie one level below the default depth 3. The lesson and the manual
  point at a cycle time now, say to click its attribute Value, and the manual
  says to set depth 5 for the speeds.
- The model documentation cited OPC 10000-5 Annex B for state machines;
  since OPC UA 1.04 they are OPC 10000-16.
- **The practice plant's libraries said "© OPC Foundation".** The MPS 500
  model carries the notice of the Helmut Schmidt University now (SPDX, MIT),
  and its libraries with it.
- **A variable taken without its type lost its value when served.** An
  element without a UA class that has a Value and children (an AnalogItem
  with its EURange, its type not in the document) was served as an Object.
  A Value makes it a Variable now, children or not.
- **Values read from a server:** a NodeId was written with the session's
  namespace index (`ns=2;i=1143`), which holds for that session only; it is
  written with its namespace URI now (`nsu=…;i=1143`). An array got the type
  of its elements (`xs:double` for "1 2 3"), which its text is not; it gets
  none now.
- **Screen readers named the rows of the lists by their class.** A row of
  the watch list was read out as "Aml.Editor.Plugin.OpcUa.OpcUaPlugin+WatchRow",
  a finding as "Aml.Editor.Plugin.OpcUa.FindingRow". The rows name what they
  show now: the node with its value and status, the finding with its severity,
  rule, element and message, the namespace with its version.
- **The log's line after an import** said "(only its types are imported)",
  the command line's words, where the status line said more; it now says what
  the status line says.

## [0.3.1] - 2026-11-14

### Added

- **A lesson on the practice plant** in the tutorial (lesson 3): start the
  plant, connect, import its types, take its stations into the document, keep
  their values live, watch one value. Each step ticks itself off; a test walks
  the whole lesson against the plant.
- **A lesson on binding your own elements** (lesson 4): add an element of
  your own, bind it to PartsProduced of the practice plant, read its value.
  The case the tutorial left out: a plant model that exists, and a PLC. The
  tutorial now has six lessons; the document server and the modeler are
  lessons 5 and 6. A test walks it against the plant, and a lesson done
  before in the same document (an instance, nodes taken) does not tick its
  steps off.
- **The manual from the plugin.** **Manual** in the status bar opens the user
  manual on GitHub, in German the new Kurzanleitung; every **?** ends with
  "More in the user manual" at its section. Who installs from the PlugIn
  Manager never saw the repository. A test checks that every section named
  exists in `docs/manual.md`.
- **CAEX terms in the glossary** of the **?** buttons, for OPC UA developers:
  CAEX, InstanceHierarchy, InternalElement, Attribute, SystemUnitClass,
  RoleClass, InterfaceClass, AttributeType, ExternalInterface, InternalLink,
  each with what an import makes of OPC UA and its nearest OPC UA concept; and
  Node for AutomationML engineers. The glossary explained OPC UA to people
  who know it and AutomationML to nobody.
- **Binding** in the glossary of the Server tab's **?**: what a bound element
  is (a NodeId and, for a variable, a Value attribute) and which commands make
  and fill such elements.
- **Companion specs… finds specifications by their published names.**
  "Device Integration" finds DI, "PROFINET Remote IO" finds PNRIO,
  "Plastics and Rubber" the plastics models; the list shows the name beside
  the folder (`PublishedModel.Title`, `uaaml opcf search` too). Before, only
  the folder and the namespace URI were searched, so the written-out name
  found nothing.
- `uaaml help` lists the **exit codes**; `roundtrip` of a NodeSet without
  `--inverse` says in a note that this chain keeps no Methods, DataTypes or
  ReferenceTypes, and the help says it too.
- **Documentation for newcomers:** [OPC UA for AutomationML
  users](docs/opcua-for-aml-users.md) and [AutomationML for OPC UA
  developers](docs/aml-for-opcua-developers.md), each term with what becomes
  of it on the other side, what an export and the document server give in
  OPC UA terms, and how the plugin relates to UaExpert and UaModeler; a
  German [Kurzanleitung](docs/kurzanleitung.md). In the manual: "Connect an
  existing plant model to a PLC" (take or bind, matching by NodeId only, a
  value as an element of its own, the certificate file for the PLC's
  administrator), a client such as UaExpert on another computer (firewall,
  endpoint, trust on both sides), which device type to take from DI, where
  the plugin and its bundled NodeSets are installed.

### Changed

- **Counters count up in a simulated plant.** The practice plant and a server
  with simulate values let every number swing on a sine, so CycleCount and
  PartsProduced counted down half the time. Whole numbers whose name ends in
  Count or Produced now count up from their value, by one about every five
  seconds. DI's RevisionCounter, which counts revisions of a device, moves as
  before.
- **The check list in the plugin's language.** Severity and finding were
  English in the German plugin, on the tab lesson 2 leads to. The core keeps
  each finding's template and names (`Finding.Format`, `Finding.Args`,
  `FindingTexts`), so the plugin translates them; the command line prints the
  same English as before.
- **Read values into document** reports in the plugin's language ("Read 3
  bound value(s) of … into the document"), names the values left out, not read
  or not on the server, and with nothing bound says how to bind, as Keep
  document values live now does too. In German it said "Momentaufnahme: 3
  value(s) read, 0 failed, 0 skipped."
- **Remove server addresses…** is now **Copy without server addresses…**: it
  always saved a copy, and the old name sounded as if it changed the open
  document.
- Messages that ended without a next step now give it: the node limit (raise
  'at most'), a CAEX 2.15 document (Save a CAEX 3.0 copy…), no model found,
  the modeler or WebView2 missing, instances of an imported model not taken
  (the modeler's Apply to document takes them).
- German texts reviewed: the names of the buttons as they are ("Knoten in",
  "Erneut prüfen", "Gemerkte Auswahl laden"), Kindelemente for AML elements,
  Endpunkt and Platzhalter in the glossary, clearer texts on the document
  server's clients, the start card and the steps of the lessons.
- Tooltips on Connect, the document server's port and Show on the Diagram
  tab; a test keeps one on every named button and every field.

- The help and the tutorial name the box **nodes into** as the Server tab
  labels it; they said 'into'.
- The start card "Get a companion specification" has the globe of
  **Companion specs…**, not the cloud of the Cloud Library, and the card "Take
  the tutorial" names the lesson on binding.
- The pictures of the manual taken anew in the editor 6.4.3.8: start,
  tutorial, namespaces, server-browse, serve.
- `uaaml help` and `docs/modeldesign.md` say what `design compile` leaves in
  its folder: with ModelCompiler 2.8.15 the C# sources for the .NET stack
  besides the NodeSet, and constants for C#, JavaScript, Python and
  TypeScript. They said nothing of the code generation was used.
- The manual and the new pages say a namespace gets up to four libraries;
  Machinery gets two.
- An animated tour at the top of the README and of the package page
  (`docs/tour.gif`, 89 s, 3 MB, with captions): a companion specification
  imported, a type as a diagram, the modeler, an instance created and checked,
  the practice plant connected, its nodes taken into the document, and the
  speed of a drill spindle kept live in the editor's attribute details.
- The glossary's **Security mode** says what the security policy is.

### Fixed

- **Nodes taken into the document did not show in the editor's tree.** Since
  0.3.0 a first Take into document builds the server's element off the
  document and hangs it in at once by XLinq, and later takes hang new nodes
  under existing ones the same way. The editor's trees follow Aml.Engine's
  change events, not the XML, so the receiving hierarchy looked empty there
  until something else made the editor load it. The core now announces each
  element it hangs in (`EditorServices.Announce`), as Aml.Engine announces an
  appended one; the AutomationML object reference library added for links to
  planned elements too. Checked in the editor 6.4.3.8.
- **Closing the editor while values were kept live** logged an
  ArgumentNullException: the editor unloads the document before the plugin
  hears of it, and a batch of values on its way met the unloaded document
  in the undo service. Values for an unloaded document are now dropped.
- **The tutorial lagged behind in the editor.** After Take into document with
  typed nodes the editor keeps the dispatcher busy for half a minute and more;
  the tutorial checked its steps at Background priority and ticked "Take into
  document" off up to a minute late. It checks at Normal priority now; a test
  keeps the dispatcher busy and expects the step to tick off.
- **Bind to element…** to a variable gives the element a Value attribute.
  Without one, Read values into document and Keep document values live passed
  the element over without a word.
- The manual against the code: the document server serves every object as
  BaseObjectType and only attributes named Value, which it did not say; the
  copy without server addresses strips NodeIds in every instance hierarchy,
  not only below the server element, reports element names and does not
  search libraries; the second export NodeSet is needed only where the
  document uses the AutomationML base libraries without holding them, and an
  export carries every imported library (about 220,000 nodes with UA and
  DI); Check does not check values; the findings follow the plugin's
  language; the manual describes 0.3, not 0.2.0. `docs/modeler.md` no longer
  says the modeler was never tried in the editor; `docs/demo.md` counts 20
  deviations and 25 modeler rules.

## [0.3.0] - 2026-11-12

### Added

- **On nuget.org** as `Aml.Editor.Plugin.OpcUa`, so the AutomationML Editor
  lists the plugin in its PlugIn Manager under PublicSource. A version tag
  publishes the package there from CI (trusted publishing, no stored key);
  CI refuses a package without the tag AMLEditorPlugin.Net, by which the
  editor finds it, or without its page for nuget.org.
- **Practice plant** beside Connect in the Server tab: starts the MPS 500
  learning factory, which the plugin now brings, as an OPC UA server on this
  computer with simulated values, and puts its address in the endpoint box.
  Connecting, taking types and nodes and keeping values live can be tried
  without a plant and without the command line. It takes the next free port
  when another server holds 4840.
- **Cancel** beside the progress bar while a long operation runs: converting a
  NodeSet, connecting, taking nodes into the document, reading a server's
  NodeSet, downloading from the OPC Foundation. Before, a server that did not
  answer or a slow network meant waiting for the stack's timeout. Connecting
  stops at once even where the stack does not listen; taking nodes stops
  after the read in progress, since what it read would still go into the
  document.
- **Settings › Language**: as Windows, English or Deutsch, from the next start
  of the editor. Before, only the environment variable `AMLOPCUA_LANGUAGE`
  chose, which it still does first.
- `uaaml`: `--user <name>` on every command that connects, the password from
  `AMLOPCUA_PASSWORD` or a prompt, never from the command line; `uaaml watch
  <endpoint> <node>…` prints value changes; `uaaml clients --nodeset` manages
  the clients of the NodeSet server; `serve --for <seconds>`; `design export
  --search` for the models a design builds on.

### Changed

- The Modeler tab brings NodeSet.js 0.3.0: it no longer breaks down when the
  open model is loaded again, keeps a panel's unapplied input with its node,
  fits a value to a changed DataType, refuses to delete a DataType in use,
  finds reference targets in every loaded model, lists instances below DeviceSet,
  and adds AccessLevel, Historizing, MinimumSamplingInterval, DisplayName,
  "Add subtype", editing a transition's ends, the inherited declarations of a
  type and SVG export. Edits made while a model is applied stay unsaved: the
  plugin answers with the modeler's change count.
- `uaaml serve` keeps serving when started with closed input (from a script);
  it stops with Ctrl+C or Enter. Before, it stopped at once.
- `uaaml snapshot <doc>` without an endpoint connects unsecured only with
  `--insecure`, even when the document describes the server as unsecured.
- `uaaml nodeset --into` converts a CAEX 2.15 document to CAEX 3.0 first, as
  `import --into` does.
- The folder of NodeSets read from a server is named by the server's new
  ApplicationUri; NodeSets read before are read again once.

### Fixed

- **PlugIns › AMLOpcUa › Terminate, then Activate, left the plugin dead and
  the editor busy.** Activate shows the same plugin again; after Terminate it
  no longer started the practice plant or connected, and its closed modeler
  view threw on every layout pass, which kept the editor at full load.
  Terminate now leaves the view ready for that: nothing connected, a new
  modeler view, the document looked up again when shown. In a host without
  MahApps, Terminate itself failed.
- The German texts say "du" throughout; two said "Sie", among them the one
  shown when the practice plant starts.
- Cancel in "Trust this server?" was logged and told as an error; it says
  "Not connected" now. A server that refuses this computer's certificate is
  named as such, with the folder of the certificate its administrator has to
  trust, instead of asking to trust the server again.
- **After an import or after taking nodes the editor did not answer for
  minutes.** The plugin let the editor's lookup service build its tables again
  the next time it was asked, and with automatic updates on, the service
  reported every reference it found as updated (153751 after importing DI);
  the editor's tree searched itself once for each. The tables are built again
  right away, while the updates are still off.
- **Keeping values live made the editor hardly answer:** each value was a call
  of its own on the editor's UI thread and passed its services one by one
  (taken from the practice plant, the MPS 500 binds 76 values, sampled once a
  second). Values are gathered, the newest per node, and written together
  with only the editor's undo paused. Held like a structural change, each batch had the lookup service
  build its tables for the whole document again: with the practice plant the
  editor wrote about twelve values a second and its UI thread hardly rested;
  now about twenty-four, and it is idle between batches.
- **Taking nodes into the document was slow in the editor:** the MPS 500 (188
  nodes) took 46 s there and 4 s on the command line, because the editor
  followed each element and attribute written (thousands of changes), its undo
  recording 1394 of them. New elements are built with all below them off the
  document and put in whole, and "Take into document" writes with the
  editor's services held, as an import does.
- **Removing vanished nodes removed more than it named.** "Take into document"
  with "remove them, after asking" removed every element marked NotOnServer
  below the server, also those an earlier run of another part had marked,
  which the dialog never listed and Ctrl+Z does not bring back. It removes
  exactly the elements this run found gone.
- The servers and the client named this computer in their ApplicationUris, so
  a document taken from a server on one computer did not recognise the same
  server on another (the booth laptop): live values and reading skipped every
  binding, and taking again added a second server element. The URIs no longer
  name the computer (`urn:AMLOpcUa:DocumentServer`, `…:NodeSetServer`,
  `…:Client`), and documents taken with 0.2.0 keep matching. A server
  certificate made with the old URI is replaced once at start, so clients that
  trusted it are asked again; the client keeps its certificate. A client
  certificate copied from another computer no longer breaks every connection.
- Own certificates of the servers and the client are made anew when they
  expire within 30 days; the stack never renewed them, and after a year every
  secured connection would have failed.
- Stopping a server while a client was connected froze the editor for five
  seconds.
- Closing the plugin, or opening another document, while Serve, Connect or
  "Keep document values live" was still starting left the port, the session
  or the subscription behind until the editor ended; a later Serve then found
  the port in use. What started is ended again.
- A port already in use (another OPC UA server, a second editor) is named as
  such, "Port N is in use …", instead of the stack's "Failed to establish tcp
  listener sockets".
- The document server read a decimal comma as a thousands separator: "3,5" as
  `xs:double` was served as 35. It is served as text now, as documented for
  values the type cannot hold.
- While simulating, edited texts and dates (a Manufacturer, say) never reached
  clients; they do at once.
- Keeping values live and watching counted bound nodes the server does not have
  as followed, and they never moved; they are named in the status and the log.
- The "as it was" export (inverse of Annex A) left out instances that Apply
  had put into the document, and their children pointed at nodes missing from
  the file; they are written below Objects, and each Apply below an element
  gets NodeIds of its own instead of merging with the one before.
- The export dropped every InternalLink of a CAEX 3.0 document (sides given as
  interface IDs); they are exported between the two interfaces they connect
  (D20).
- NodeIds with spaces came back from the "as it was" export and the state
  machine view with "+" for each space.
- The "as it was" export cut fractions of a second from date and time values,
  and wrote the fields of a structure value in the wrong order when the
  structure inherits fields.
- Exported NodeSets got invalid dates on computers with some regional settings
  (dots in the time on Finnish Windows, a year 543 too high on Thai Windows).
- What the export leaves out (D18) was collected and never shown; the plugin
  logs it and says how many notes there are, the command line prints them.
- A ModelDesign of a model built on DI or another companion specification
  named those nodes by raw NodeIds, which the ModelCompiler refuses; they are
  named as the compiler expects, and a design that cannot be named is refused
  with the node it lacks.
- Importing a NodeSet that declares the same alias twice failed after its
  libraries were already in the document; the import goes through and uses
  the last value, as Opc2Aml does. The round trip and a server's NodeSet read
  such files too.
- Filling a placeholder with a chosen subtype left out children the subtype
  inherits below a declaration it overrides (for example the state counters
  below Counters of the PubSub diagnostics types); they are there now, as in a
  new instance of that type.
- The check, "Add missing Mandatory children" and the diagram looked at a
  type's top-level declarations only, so children required below a child were
  neither checked, added nor drawn; they are now. **Existing documents may show
  new UA003 or UA004 findings**, for example a DI device whose ParameterSet is
  present but holds no parameter: fill one, or leave ParameterSet out.
- One NodeSet file in a NodeSet folder that could not be read (held by another
  program, no read rights) made the whole import fail; it is skipped with a
  warning.
- NodeSets without a Models element (valid before OPC UA 1.04) were refused
  and never counted as a required model; they stand for their first namespace
  now, as Opc2Aml reads them.
- Removing a namespace ignored interfaces, attributes and roles in instance
  hierarchies and the user's own libraries that pointed into it, and left
  their paths dangling; such uses keep the namespace and are named as reasons.
- The OPC Foundation's list of companion specifications downloaded every file
  again and failed as a whole when one file could not be read. Unchanged files
  are reused, a failing file keeps its entry from before, and without a
  connection the list and files from before are used, which the dialog and the
  log say.
- When fetching missing models from the OPC Foundation brought none (offline,
  or a model it does not publish), the import ended with "cancelled: required
  models are missing" although nobody cancelled, and the reason was gone. The
  dialog of missing models comes back with the reason, so a folder or the
  Cloud Library can be tried.
- "Edit in the modeler" found a namespace's NodeSet only in the NodeSet
  folders; one imported from anywhere else ended in "No NodeSet of … found".
  The plugin keeps a copy of every NodeSet imported from another folder
  (`%LOCALAPPDATA%\AMLOpcUa\imported`), and later imports find it there too.
  On the UA base model the command says that the modeler has it built in,
  instead of opening an empty tab.
- "Remove server addresses…" saved an .amlx document as a plain .aml file,
  without the libraries, geometry and other parts of the container; the copy of
  a container is a container again, with every other part as it was.
- "Types of the server…" with "Include the namespace's objects" ticked and
  Import types browsed the objects for nothing and reported them as not taken;
  an import fetches the types only.
- "Check again" and "Add missing Mandatory children" were enabled without a
  document, and "Export SVG…" without a diagram; a click did nothing. They are
  greyed out until they can work.
- The address space showed its top nodes twice when it was loaded twice at
  once (two filter boxes clicked quickly, or F5 twice).
- A node that could not be expanded, because the server did not answer, stayed
  empty for good and nothing was said; it folds again with the reason in the
  status, and expanding it tries again.
- Disconnecting from a server that is gone showed nothing while the
  subscriptions ended, and Disconnect could be clicked again; the plugin is
  busy now until it is done.
- The endpoint offered first is `opc.tcp://127.0.0.1:4840`: with `localhost`
  every connection to a server on 127.0.0.1 waited about two seconds for ::1.
- After one failed write (disk full, the file taken away) the log file stayed
  silent for the rest of the session; the next line opens it again.
- "Save after import" reported "Saved." when it had only asked the editor to
  save, which a cancelled "Save as" does not do; it says so now.
- One error showed at the log link as many new warnings, one per line of its
  stack trace; it counts once now, and the link says "problem(s)".
- A failed "Add missing Mandatory children" was reported half in English in
  the German interface.
- The Secure box and its help said "signed and encrypted only"; it takes the
  most secure endpoint the server offers, which may be signed only. The texts
  say so now.

- Beside the editor's trees, "Keep document values live" sat in the overflow
  of the Server tab's tool bar, behind a small arrow. "Types of the server…",
  "Take into document" and "Keep document values live" stay in view now; the
  other commands go into the overflow first.
- "Take into document" that failed (the server had stopped) left an empty
  InstanceHierarchy behind; one made for it goes again.
- While the document was served, what "Take into document" or "New
  instance…" reported was replaced about 0.3 s later by the hint to restart
  serving; the hint is added to it now.
- A modeler that could not start (WebView2 missing, the modeler's files
  missing) never tried again until the editor was restarted, and Edit then
  said "Opened …" over the reason although nothing was shown. Each visit to
  the tab tries again, and nothing is reported as opened while it does not
  run. Saving from the modeler no longer opens its dialog inside WebView2's
  message event, which WebView2 does not allow.
- Keys pressed in the Modeler tab reached the editor first: Ctrl+Z undid the
  last change of the AML document instead of the modeler's, and Ctrl+S, Ctrl+C,
  Ctrl+V and Delete acted on the document too. The modeler now keeps its keys.

- Importing failed on a computer with .NET 10 and no .NET 8, as one set up
  for the AutomationML Editor 6.4.3.8 can be: the converter did not start.
  It now runs on the next newer .NET, and so does `uaaml`.
- A selected line of the log shows its time and level in the colour of the
  selection; in grey and blue they could hardly be read on it.
- The plugin is built against Aml.Engine 4.5.2, the version it was tested
  with. It took the newest 4.x on nuget.org at build time and then needed an
  editor at least as new.
- **Installing needed a network:** the package declared Aml.Engine,
  Aml.Editor.API and Aml.Skins as dependencies, which the editor brings, so
  the PlugIn Manager downloaded them from nuget.org next to the plugin. Without
  a network the installation failed. The package declares none now.
- "Types of the server…" uses the models fetched before from the OPC
  Foundation, the Cloud Library or other servers. It fetched them again from
  the server, often rebuilt by browsing and with less in them.

## [0.2.0] - 2026-11-09

### Added

- The Modeler tab brings NodeSet.js 0.2.0: German interface, bounded undo,
  two-dimensional matrices, sub-state machines, structure fields that allow
  subtypes, and a user manual.
- A user manual, `docs/manual.md`, with pictures taken in the AutomationML
  Editor.
- The plugin speaks German when the display language of Windows is German,
  and hands the language to the embedded modeler (NodeSet.js), which speaks it
  too. `AMLOPCUA_LANGUAGE=en` or `de` overrides it. Messages that come verbatim from the OPC UA stack, the conversion or
  the core library stay English.
- **Remove server addresses…** (Server tab) and `uaaml strip-addresses` save a
  copy of a document without where its servers are reached (endpoints, server
  URIs, the ServerInstanceUri of every NodeId, EndpointURL, DiscoveryURL), to
  pass it on, and name every place a host name still appears
  (`docs/server.md`).
- Instances drawn in the modeler reach the document: after Apply a dialog asks
  where they go, into an InstanceHierarchy of their own (replaced on every
  Apply), below the element selected in the editor (with IDs of their own), or
  not at all. Before, only the types were taken (`docs/modeler.md`).
- The plugin logs how long each part of an import takes: conversion, merge,
  the editor updating its trees, saving.
- State charts and the documentation show a state that holds a machine of its
  own (HasSubStateMachine): a second outline and the machine's type below it,
  and a column in the state table, as the modeler draws it
  (`docs/diagram.md`).

### Fixed

- An import no longer adds a second, older copy of the AutomationML base
  libraries to a document that references them through an ExternalReference
  (as the AutomationML Editor does, in 2.11.0): the imported classes point at
  the referenced library instead, and the editor no longer reports libraries
  that cannot be verified. The copy is still added when the referenced file
  lacks a class the import needs, and the report says which (`docs/import.md`).
- Opening or closing a document in the AML Editor no longer raises "The PlugIn
  AMLOpcUa raised an exception!". The editor unloads a document before it
  tells the plugin, and the plugin failed on the unloaded one; it then kept
  working on the closed document instead of the new one.
- An import in the AML Editor takes about as long as on the command line
  instead of freezing the editor for half an hour and more. The plugin now
  converts in a process of its own, with the converter it brings
  (`converter\uaaml.exe convert`, a new command). Inside the editor,
  Aml.Engine recorded every change of the converter's documents in the
  editor's undo history (1.5 million for a small model), which the editor
  answered on its UI thread, and the editor's unique name service rewrote
  references on every inserted element and could rename what Annex A names
  on purpose. A crash of the converter no longer ends the editor. Opc2Aml
  patch 0011 keeps the converter's documents out of a registered undo service
  in any host. The import also logs when it starts, and its progress text is
  translated (`docs/import.md`).
- Importing a NodeSet again into a document in the AML Editor no longer
  takes the types from the instances of it. The editor keeps automatic
  reference updates on, and removing the old library before the new one
  arrived cleared every reference into it. The libraries now change hands
  with those updates held, and the merge takes seconds instead of minutes
  (UA and DI: 3 s instead of 59 s). Removing a namespace and replacing the
  modeler's instance hierarchy work the same way. The core now builds
  against Aml.Engine.Services 4.3.1, the version the editor brings
  (`docs/import.md`).
- **Remove server addresses…** sits in the band "This document as a server".
  At the end of the tool bar above it went into the overflow first, even
  with the editor at full width. The band wraps in a narrow pane, as beside
  the editor's trees, instead of cutting off its last commands.
- The endpoint URL on the Server tab keeps room to be typed in a narrow pane:
  user, password and Secure then go to a second line. Beside the editor's
  trees the box had no width at all. The connection state shows in full as
  a tooltip, and Tab moves through the band from left to right.
- Every button of the plugin has a name for screen readers and UI
  Automation: the text it shows, else its tooltip. A button of glyph and
  text had none. So do the entries of the plugin's dialog lists (the
  companion specifications, the Cloud Library, the missing models), the
  nodes of a server's address space and their check boxes; they were read
  out as "System.Windows.Controls.ListBoxItem" and the like.
- The grey detail of a list entry (namespace, version, date) and the scope
  beside a node of a server's address space ("with everything below") stay
  readable on the colour of the selection.
- A node of a server's address space ticked through UI Automation, as a
  screen reader or voice control does it, is taken. The box showed the tick
  and the selection stayed empty, since the plugin followed only clicks.
- The certificates of the document server and of `uaaml serve --nodeset`
  name AMLOpcUa as their organisation. The OPC UA stack filled in
  "O=OPC Foundation" for a subject without one, and the dialog that asks to
  trust the server showed it. The stack kept such a certificate for the new
  subject; the server now makes its certificate anew when the subject
  differs, so a client that trusted the old one asks again once.
- The dialog "Trust this server?" gives the validity as yyyy-MM-dd, like
  every date of the plugin, not in the format of Windows' regional settings
  beside English texts.
- **New instance…** no longer asks for children of a MandatoryPlaceholder
  below an Optional child that is not ticked; that placeholder is not
  created, and names given for it were dropped without a word.
- **Edit** in the Modeler tab and **Publish…** find a model fetched from the
  OPC Foundation, the Cloud Library or a server, as an import does. They
  looked only in the modeler's models and the NodeSet folders.
- An import in the plugin reports what the command line reports: how many
  instances of the model were not taken, and the children that hang off
  their type through a reference Annex A does not follow. The plugin built
  its report without them. After **Apply to document** with the instances
  taken it no longer counts them as not taken, and says in the plugin's
  language where they went.
- "Save after import" (Settings) stays on after the editor is started again.
  Setting the toggles from the saved settings saved them in between, with
  this one still off.
- In the AML Editor the plugin finds the NodeSets it brings (the base model,
  DI, the AutomationML libraries) next to itself. It looked in the editor's
  folder, so it fetched the base model from the OPC Foundation although it
  has it, and the export could not write values of base model and DI
  structures.

## [0.1.3] - 2026-09-27

### Fixed

- The Modeler tab brings NodeSet.js 0.1.2: undo keeps a bounded number of
  steps, fewer for large models, instead of a full copy of the model for
  every step without end, which could exhaust the memory of the tab on a
  large companion specification; and a check that throws no longer stops the
  modeler.

## [0.1.2] - 2026-09-26

### Fixed

- The Modeler tab went blank when a DataType without fields (a subtype of
  Int32, say) was selected after one with fields, and unapplied changes were
  gone. The plugin now brings NodeSet.js 0.1.1, which fixes that and keeps the
  model through any failure of its interface: the tab says what went wrong
  and offers Save NodeSet and Try again, and the plugin still knows the model
  is unapplied.

## [0.1.1] - 2026-09-25

### Fixed

- The package of 0.1.0 came without the graphical modeler, so its Modeler tab
  had nothing to show. CI built the plugin with `-p:SkipModeler=true` and
  published what it built. It now builds NodeSet.js (pinned to its release
  v0.1.0) beside the plugin and refuses a package that lacks the modeler,
  the plugin, Opc2Aml or the NodeSets it brings along, or that carries the
  editor's contract assembly. The shared instantiation cases of NodeSet.js
  now run in CI as well.

## [0.1.0] - 2026-09-21

The first release: OPC UA information models in AutomationML, as a plugin for
the AutomationML Editor and as the command line tool `uaaml`.

### Added

- **Import** of OPC UA NodeSets as AML libraries by OPC 10000-83 (UAFX Offline
  Engineering) Annex A, using the OPC Foundation's own Opc2Aml, vendored with
  ten documented patches (`third_party/Opc2Aml/UPSTREAM.md`). Conversions are
  cached, so a second run of the same file takes 0.7 s instead of 15 s.
- **Instances** of UA types with their Mandatory children, chosen Optional
  children and named children for placeholders, and a check of instances
  against their types.
- **Export** of AML documents (CAEX 2.15 and 3.0) as NodeSets by the rules of
  the AutomationML/OPC Foundation working group (AML-UA-XSLT), with 17
  documented deviations (`docs/export.md`), and, as a second mode that is not a
  standard, the inverse of Annex A.
- **Round trip** measurements of both directions (`uaaml roundtrip`): over 34
  companion specifications, 94.9 % of the facts come back and 0.17 % are lost
  on the way back; the rest is Annex A (`docs/roundtrip.md`).
- **Servers**: browse, take the server's types into the document (its published
  NodeSet or rebuilt by browsing), mirror nodes with their values, bind
  elements, read and watch values, and serve the document itself as an OPC UA
  server, local by default, secured and with trusted clients on the network,
  optionally with simulated values.
- **Diagrams** of UA types and instances in the notation of OPC 10000-3, in the
  plugin and as SVG.
- **Sources of models**: the NodeSets the OPC Foundation publishes on GitHub
  (no account), the UA Cloud Library (search, download, and publishing a model
  of the document), and NodeSet files dropped on the plugin.
- **Documentation** of a model as one self-contained HTML page.
- **ModelDesign** in and out (`docs/modeldesign.md`): a model written in the
  form the OPC Foundation's ModelCompiler reads, with the identifier file that
  keeps the NodeIds, and a design compiled and imported in one go. 417 of DI's
  447 own nodes come back identical through that round trip.
- **Links** from a VDI 3682 process description to OPC UA objects and methods.
- **The graphical modeler** [NodeSet.js](https://github.com/HamiedNabizada/NodeSet.js)
  in the Modeler tab, which opens a namespace of the document and imports the
  result back.
- **A guided tutorial** in the plugin, four lessons that watch the plugin's own
  state, and a "?" beside every part of the window for those who know OPC UA
  already.
- **Command line tool** `uaaml` with the same functions, so everything can be
  scripted and tested without the editor.
- A NodeSet can be served as an OPC UA server: `uaaml serve --nodeset
  <file>`. It serves the model with its types, loads the models it requires
  first, and offers each of them as the NamespaceFile of its namespace
  metadata, so a client takes the NodeSet from the server instead of a file.
  With `--simulate` the values move. `examples/mps500` is such a plant, the
  MPS 500 learning factory on DI, with stations, modules, devices and a state
  machine per station (`docs/server.md`).
- `uaaml read <endpoint> <node>...` prints the current values of nodes. A node
  is a NodeId, or a path of BrowseNames from the Objects folder
  (`/MPS500/ST30_Processing/ParameterSet/Ready`), so a value can be read
  without knowing a server's NodeIds.
- Finite state machines are read back out of a document (OPC 10000-5 Annex B,
  as Annex A leaves them: states and transitions of StateType and
  TransitionType, the ends as ExternalInterfaces) and the documentation of a
  model shows them as a table and as a state chart, the same picture the
  modeler draws.
- `uaaml design export` also reads an AML document: its model is written back
  as the nodes Annex A made of it, and that becomes the design.

### Fixed

Found after these notes were first written on 20 September and fixed before
the tag:

- No NodeSet could be imported inside the AutomationML Editor: the conversion
  wrote its result as an `.amlx` container, and
  `AutomationMLContainer.AddRoot` of the Aml.Engine the editor brings along
  has another signature, so every import died with "Method not found". The
  conversion writes a plain AML file now, which nothing about it needed a
  container for (Opc2Aml patch 0010). Reading a document from an `.amlx` is
  untouched.
- A state chart drew the way there and the way back as one line, so one arrow
  and one name covered the other. Every transition of a pair now gets a bow
  and a place of its own, in the plugin and in the modeler
  (`docs/diagram.md`).
- A state machine of a type whose name carries an underscore kept its states
  and transitions but none of their ends: the path of a declaration was joined
  with `_` and split on `_` again (Opc2Aml patch 0009). Measured on Machinery,
  where one machine had 16 transitions and no ends while its neighbour had 16
  of each; 26 NodeSets of the OPC Foundation carry such names.
- An import says what it leaves behind: the libraries are taken, the model's
  instances are not, and a model that is nothing but instances (a dictionary,
  for one) used to report success and arrive empty. It also names the children
  that hang off their type only through `Organizes` or a reference type the
  model defines itself, which Annex A does not map: they and their subtree are
  missing, and nothing used to say so (`docs/roundtrip.md`).
- The inverse export no longer hands out NodeIds that the original model uses
  for other nodes. Annex A drops the encodings and the type dictionaries, and
  the invented ids started exactly where those had been; they now start at a
  round distance above everything the model uses. An abstract structure gets
  no encodings, and no JSON encoding is invented for a model that declared
  none.
- A state machine is recognised by the NodeIds of the base types, not by their
  names, so a model with a type of its own called StateType is not mistaken
  for one; and the method that causes a transition is found wherever the model
  puts it.
- An instance keeps what an overridden declaration holds. AML replaces a
  declaration with everything below it, OPC UA replaces the node and keeps the
  hierarchy below it, so an instance of `3DFrameType` used to lose the
  `LengthUnit` that `FrameType` declares under `CartesianCoordinates`. Of 422
  overriding declarations in the released companion specifications, 191 have
  children of their own (`docs/instances.md`).
- A declaration with ExposesItsArray no longer produces exactly one child under
  a name the specification does not give it; the modeler and the plugin now
  agree (`docs/instances.md`).
- Two declarations whose BrowseNames differ only in their namespace are two
  declarations again; keyed by the bare name, one of them was dropped and the
  generated library kept a link to an element nobody wrote.
- The export writes a NodeSet the OPC Foundation's stack can read: no
  reference into an empty namespace (a supertype from a library the document
  does not hold), no alias name standing for two nodes, no library or model
  declared twice, no reference carried twice, and a class is looked for in a
  library of the matching kind (deviations D18 and D19 in `docs/export.md`).
  Found by an audit that ran the working group's stylesheet against 30
  documents and loaded every result with the stack.
- A placeholder counts as filled whatever the child is called: a method keeps
  the name its declaration gives it, so the check used to report the correct
  model and stay silent on the wrong one, and the filling refused its own
  name.
- The ModelDesign writer gives every node a symbolic path of its own (two
  BrowseNames that turned into one symbol used to share it, which made the
  identifier file map one key to two ids), keeps nodes that no parent declares
  forward instead of dropping them while references still pointed at them,
  leaves a child that two parents hold in one of them and as a reference in
  the other, names a reference target by its symbolic path, spells a matrix
  rank the way a design can, carries a string NodeId on the node, and cannot
  break the identifier file with a comma in a name.
- Compiling twice into the same folder reports the NodeSet of this run, not an
  older one beside it.
- A ModelDesign dropped on the plugin is compiled, as the documentation said
  and the file dialog promised.

### Known limits

- The automated tests drive the plugin through a probe that hosts it in a
  window of its own; inside the AutomationML Editor it was tried by hand.
- The modeler is bundled from `NodeSet.js/dist/web`; a build without it
  (`-p:SkipModeler=true`) produces a plugin whose Modeler tab has nothing to
  show. The package published with this release was built that way by
  mistake; 0.1.1 carries the modeler.
- The document must be CAEX 3.0 (AutomationML 2.10); a 2.15 document is
  converted on import.
