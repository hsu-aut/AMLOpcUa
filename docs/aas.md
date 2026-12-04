# Asset Administration Shell from the bindings

**Server › More ▾ › Asset Administration Shell…** writes the bindings of an AutomationML document
as Asset Administration Shells (AAS, IEC 63278, metamodel 3.0). The document already says which
element shows which OPC UA variable; the AAS gets that knowledge in the submodels the IDTA defines for
it, so that an AAS runtime can keep the values live without a second binding step.

## What is written

A shell per station: for the element selected in the editor, or, with **A shell for each element
below that holds bindings**, for each child that holds bindings (after one for the element itself
when it holds bindings of its own). The cut is the one of the station profile. Each shell has three
submodels.

| Submodel | Template | Content |
|----------|----------|---------|
| AssetInterfacesDescription | IDTA 02017-1-1 (AID 1.1, April 2026) | an interface per OPC UA server the bindings name; a property per binding |
| BoundValues | own (`urn:hsu-aut:AMLOpcUa:BoundValues:1:0`) | a property per binding with the value |
| AssetInterfacesMappingConfiguration | IDTA 02027, AIMC 1.0 (2024) by default, or 2.0 (May 2026) | from each AID property to its BoundValues property |

### Asset Interfaces Description

The submodel's semanticId is `…/AssetInterfacesDescription/1/1/Submodel`, every element below keeps
`…/1/0/…`: AID 1.1 (Annex F) changed the submodel's semanticId only, and the IDTA template has it so.

- Interface `InterfaceOPCUA` (`InterfaceOPCUA_2` … for further servers), semanticId
  `https://admin-shell.io/idta/AssetInterfacesDescription/1/0/Interface`, supplemental
  `http://opcfoundation.org/UA/WoT-Binding/` and `https://www.w3.org/2019/wot/td`; title = the name of
  the server connected, else its ServerUri or address.
- EndpointMetadata: `base` = the endpoint of the server connected that serves the bindings (as the
  plugin reads them: the ServerUri named, or a server whose ServerUri is unknown), else the address
  the document names for it (AID Annex C.1: `opc.tcp://<address>:<port>[/<resourcePath>]`); unknown,
  `base` has no value and the message says so. Security: `nosec_sc` when the plugin is connected to
  that server without security, which proves an endpoint without (AAS-Camel-DMP applies nothing else
  to OPC UA); `opcua_channel_sc` (AID Table 44: `uav_securityMode`, `uav_securityPolicy`, scheme
  `uav_channelsec`) with the mode and policy of a secured connection, and with a user name
  `opcua_authentication_sc` (Table 45: `uav_userIdentityToken` = UserName), both asked for in `security`;
  not connected, `auto_sc`: the client chooses the endpoint with GetEndpoints (AID 2.26). An unknown
  policy name gives `auto_sc` too. By their code, FA³ST reads `nosec_sc`, `opcua_channel_sc` and
  `opcua_authentication_sc` (not `auto_sc`), AAS-Camel-DMP (at 67d26f8) only `nosec_sc`; only `nosec_sc`
  was tried with them here. The password and a client certificate come from the runtime's own
  configuration: AID carries neither.
- A property per binding (idShort from the element's path below the shell's element): `key` = that
  path, `title`, `observable` = true, `type` from the attribute's data type (number, integer, boolean,
  string), `unit`, `min_max` from a range the document sets (CAEX constraint; xs:float for a number,
  xs:integer for an integer, AID 2.11), and `forms.href` = `/?id=<NodeId>` with the NodeId in the
  `nsu=` form and `#`, `&` escaped (AID Annex C.2). A NodeId given as an alias or a browse path
  (Annex A, indirect) has a node only once a server resolved it: with the values read now it gets
  the href of the node it led to, else it is left out and the message says so (href is required).
  A browse path from the Root node (`i=84`, as A.3.7.3 suggests) is written beside that href as
  `uav_browsePath` (AID Table 28, `/Root/Objects/2:MPS500/…`), with the namespace indexes of the server
  connected; one from another root (FxRoot `i=71`), with an inverse step, a step along a reference that is no
  hierarchical one, a BrowseName holding a character the path syntax reserves (OPC 10000-4 A.2: `/ . < > : #
  ! &`), or without a server connected keeps the href alone, as AID's path form has no room for them. The
  indexes are the session's: a server that orders its namespaces anew after a restart makes the path
  disagree with the href, which names its namespace by URI. AID 1.1 puts `uav_browsePath` on the forms
  (Tables 28 and 62) and on the property (Table 61); it is written on the forms. Older bindings
  (aml-opcua-variable) keep their `ns=` NodeId, which an AAS cannot resolve (it has no namespace
  table); the message says so. The `properties` collection has the semanticId `td#PropertyAffordance`
  (AID Table 5 and the IDTA template; AAS-Camel-DMP finds the properties by it) and Table 7's
  `td#hasPropertyAffordance` as supplemental.

### BoundValues

A property per binding, with the same idShort as its AID property; `valueType` from the attribute's
data type (xs:double, xs:float, xs:decimal, the integer types, xs:boolean; anything else xs:string);
`value` = the value read now (with **With the values read now**, a server connected; a binding
not read then has no value, and the message counts them), else the value the document holds; a value
that does not fit its type is left out. The description is the element's path.

### Asset Interfaces Mapping Configuration

**Mapping (AIMC)** in the window chooses the version; 1.0 unless 2.0 is chosen. A runtime that reads the
other version passes the mapping over without a message, which the window says below the choice. As of November 2026 the
programs that act on AID and AIMC read 1.0 only: FA³ST Service (its AIMC processor, with OPC UA from
1.4.0), the AASX Package Explorer (plugin AasxPluginAssetInterfaceDesc) and nodered-dmp (RWTH Aachen).
Checked with the practice plant running (2026-11-30, with shells the export wrote, AIMC 1.0 and 2.0): FA³ST 1.4.0-SNAPSHOT with AIMC 1.0 connected by the AID alone and kept the
value live, with 2.0 it left the mapping aside; AAS-Camel-DMP (AAU, commit 67d26f8, on Eclipse BaSyx)
with AIMC 2.0 kept it live (once the properties carried the template's semanticId and the security was
`nosec_sc`, as the export now writes them); with 1.0 it left the mapping aside. With a whole station (`examples/aas-runtimes`, 2026-12-02: the processing
station's 37 values bound by `uaaml bind`) both wrote all 37 values and kept the 32 the plant changes moving;
FA³ST writes a LocalizedText into a string property in Java's form (`LocalizedText[locale=null, text=…]`). The shells served live keep the version they were started with until stopped.

**1.0** (IDTA 02027-1-0): `MappingConfigurations` holds one configuration per interface: an
`InterfaceReference` to the AID interface and `MappingSourceSinkRelations`, a list of RelationshipElements,
one per binding, `first` the AID property, `second` the BoundValues property. Semantic IDs
`…/AssetInterfacesMappingConfiguration/1/0/…`.

**2.0** (IDTA 02027, May 2026):
`MappingConfigurations` holds one configuration per binding: `DefaultPollingInterval` 1 s, one
Source (a reference to the AID property, `SourceId` = its idShort) and one Sink (a reference to the
BoundValues property, `SinkId` the same). No transformation.

An interface whose `base` has no value gets no mapping in either version: a runtime would connect to
nothing. Its AID interface stays, and the message says it has no address.

Both carry the same pairs, so the one converts into the other without loss for what the plugin writes:
each 1.0 relation becomes a 2.0 configuration with one source and one sink, and back (2.0's polling
interval aside). A 2.0 configuration with several sources or a transformation has no 1.0 form.

## Identifiers

Taken from the element's ID, so an export repeated gives the same identifiers:
`urn:aml:<ID>` (the ID percent-encoded; an element without ID by its path, `urn:aml:path:<path>`),
`…/aas`, `…/sm/AssetInterfacesDescription`, `…/sm/BoundValues`, `…/sm/AssetInterfacesMappingConfiguration`.

The asset's `globalAssetId` is what the element says: its `GlobalAssetId`, else its
`ProductInstanceUri` (OPC 10000-100 DI), each an attribute or a child element with a `Value`, as DI
comes into a document taken from a server; else `urn:aml:<ID>` as above. A `SerialNumber` the element
says goes beside it as a `specificAssetId` named `SerialNumber`. The window shows the asset ID of the
element selected. `assetKind` is always `Instance`. A shell is written only for an element with bindings; with
none below the element selected, nothing is saved. idShorts are made valid: every run of characters that
are no letter, digit or underscore one underscore, `B_` before a name that does not start with a
letter, unique by `_2`, `_3`.

## Command line

`uaaml aas` writes the same shells without the editor:

```
uaaml aas [<endpoint>] <doc.aml> --element <path> [--per-station] [--aimc 1.0|2.0] [--insecure] [--accept[=<sha256>]] [--user <name>] -o <out.aasx|out.json>
```

With an endpoint, the values are read from that server now and the interface names it (its address as
`base`, its security as above); without one, the document's values are written and `base` is the address
the document names for the server, if any (the notes on standard error say so). `--insecure`, `--accept`
and `--user` need an endpoint. The file is written beside the output first and moved there when complete. `--per-station` is the window's
**A shell for each element below that holds bindings**. Exit code 1 when nothing below the element is bound.

## Files

- **.aasx**: AASX package (IDTA 01005, Part 5): `/_rels/.rels` → `aasx/aasx-origin`
  (`http://admin-shell.io/aasx/relationships/aasx-origin`) → `aasx/data.json` (`…/aas-spec`).
- **.json**: the AAS environment as JSON.

The tests read every environment with the reference library AasCore.Aas3_0 and check it against the
metamodel's constraints.

## Served live

**Serve live** in the same window serves the shells as an AAS repository and a Submodel repository
for reading (IDTA 01002, Part 2, HTTP/REST), at `http://127.0.0.1:48481/<key>` (with **Also for other
computers in the network** also at this computer's addresses and name). An AAS client takes that
as its base address. Every request builds the shells from the document as it is then, with the
values read then (requests within a second share one reading). It runs until **Stop serving** or
the editor closes; it needs a server connected.

Served (GET only; other methods 405):

| Path | Answer |
|------|--------|
| `/shells` | the shells, as a page (`paging_metadata`, `result`); `idShort`, `assetIds` (a SpecificAssetId as base64url JSON, `globalAssetId` among them), `limit`, `cursor` |
| `/shells/{id}` | a shell |
| `/shells/{id}/asset-information` | its asset information |
| `/shells/{id}/submodel-refs` | its references to submodels, as a page |
| `/shells/{id}/submodels/{sm}…` | a submodel of the shell, and below it as under `/submodels/{sm}` |
| `/submodels` | the submodels, as a page; `idShort`, `semanticId`, `limit`, `cursor` |
| `/submodels/{sm}` | a submodel |
| `/submodels/{sm}/$value` | its values in the value-only form (`{"Speed": 1450.5}`) |
| `/submodels/{sm}/submodel-elements` | its elements, as a page |
| `/submodels/{sm}/submodel-elements/$value` | its elements in the value-only form, as a page |
| `/submodels/{sm}/submodel-elements/{idShortPath}` | an element (`A.B`, `List[0]`) |
| `…/{idShortPath}/$value` | its value in the value-only form (`null` for one without a value) |
| `/description` | `{"profiles": []}`: no profile claimed (Part 2 wants one at least; claiming the read profile would claim what is not served) |

Ids and the semanticId filter are base64url without padding. Errors come as
`{"messages":[{"code","messageType","text","timestamp"}]}`: 400 (no base64url, no idShortPath, an index
into what is no list, an `assetIds` that is no SpecificAssetId, a `level` or `extent` Part 2 does not know),
403 (no key), 404, 405, 503 (the element is gone, no server connected, a command running),
504 (the values took longer than six seconds). The read profiles of Part 2 (SSP-002) are not claimed:
`$metadata`, `$reference` and `$path` are not served, `level` and `extent` are taken as `deep` and
without blob values. Numbers come as JSON numbers in the value-only form (integers of any size in
their digits, xs:decimal without going through a double), booleans as `true`/`false`. A web viewer's
preflight (`OPTIONS`) is answered for reading; answers carry `Access-Control-Allow-Origin: *` (the
key in the address still decides who reads).

Checked with the IDTA's own test tool, [aas-test-engines](https://github.com/admin-shell-io/aas-test-engines)
1.0.3 (2026-12-01), suites AssetAdministrationShellRepositoryServiceSpecification/SSP-002 and
SubmodelRepositoryServiceSpecification/SSP-002 against the shells of `examples/aas-runtimes`: what is
served passes (all shells and submodels with paging and filters, a shell, its asset information and
submodel references, a submodel, its elements, the values of a submodel); it fails where `$metadata`,
`$reference`, `$path`, `/submodels/$value` and `/serialization` are asked for, which are not served. One
check expects a single element's value as an object; Part 1 3.2 (value-only, "MaxRotationSpeed" example)
gives a Property's value bare, as served here. The same tool finds the files of `uaaml aas` valid
against the metamodel and its constraints; it checks no AID or AIMC template (it knows the Nameplate's
only).

## Not yet

- Writing (AID 1.1 covers reading and observing only), methods, events.
- A secured connection tried with a runtime: the export writes `opcua_channel_sc` and
  `opcua_authentication_sc` (see Security above), but only `nosec_sc` was run against FA³ST and
  AAS-Camel-DMP so far.
