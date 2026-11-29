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
| AssetInterfacesMappingConfiguration | IDTA 02027 (AIMC 2.0, June 2026) | a configuration per binding from its AID property to its BoundValues property |

### Asset Interfaces Description

- Interface `InterfaceOPCUA` (`InterfaceOPCUA_2` … for further servers), semanticId
  `https://admin-shell.io/idta/AssetInterfacesDescription/1/0/Interface`, supplemental
  `http://opcfoundation.org/UA/WoT-Binding/` and `https://www.w3.org/2019/wot/td`; title = the name of
  the server connected, else its ServerUri or address.
- EndpointMetadata: `base` = the endpoint of the server connected that serves the bindings, else the
  address the document names for it (AID Annex C.1: `opc.tcp://<address>:<port>[/<resourcePath>]`).
  Security: `nosec_sc` when the connection has no security, else `auto_sc` (the client chooses the
  endpoint with GetEndpoints, AID 2.26). The schemes' semanticIds are WoT's
  (`https://www.w3.org/2019/wot/security#NoSecurityScheme`, `…#AutoSecurityScheme`); AID leaves them open.
- A property per binding (idShort from the element's path below the shell's element): `key` = that
  path, `title`, `observable` = true, `type` from the attribute's data type (number, integer, boolean,
  string), `unit`, `min_max` from a range the document sets (CAEX constraint), and `forms.href` =
  `/?id=<NodeId>` with the NodeId in the `nsu=` form and `#`, `&` escaped (AID Annex C.2). A NodeId
  given as a browse path (Annex A, indirect) gives `uav_browsePath`, and, when the values were read,
  the href of the node it led to. Older bindings (aml-opcua-variable) keep their `ns=` NodeId and name
  their server by address.

### BoundValues

A property per binding, with the same idShort as its AID property; `valueType` from the attribute's
data type (xs:double, xs:float, xs:decimal, the integer types, xs:boolean; anything else xs:string);
`value` = the value read now (with **With the values read now**, a server connected), else the
value the document holds; a value that does not fit its type is left out. The description is the
element's path.

### Asset Interfaces Mapping Configuration

`MappingConfigurations` holds one configuration per binding: `DefaultPollingInterval` 1 s, one
Source (a reference to the AID property, `SourceId` = its idShort) and one Sink (a reference to the
BoundValues property, `SinkId` the same). No transformation.

## Identifiers

Taken from the element's ID, so an export repeated gives the same identifiers:
`urn:aml:<ID>` (globalAssetId), `…/aas`, `…/sm/AssetInterfacesDescription`, `…/sm/BoundValues`,
`…/sm/AssetInterfacesMappingConfiguration`. idShorts are made valid: every run of characters that
are no letter, digit or underscore one underscore, `B_` before a name that does not start with a
letter, unique by `_2`, `_3`.

## Files

- **.aasx**: AASX package (IDTA 01005, Part 5): `/_rels/.rels` → `aasx/aasx-origin`
  (`http://admin-shell.io/aasx/relationships/aasx-origin`) → `aasx/data.json` (`…/aas-spec`).
- **.json**: the AAS environment as JSON.

The tests read every environment with the reference library AasCore.Aas3_0 and check it against the
metamodel's constraints.

## Not yet

- Serving the shells live (AAS HTTP API) from the plugin: stage B.
- Writing (AID 1.1 covers reading and observing only), methods, events.
- The security of an OPC UA server in detail (`opcua_channel_sc`, `opcua_authentication_sc`).
