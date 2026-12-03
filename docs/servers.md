# Servers: what was tested, and known limits

Which OPC UA servers and AAS runtimes AMLOpcUa (plugin and `uaaml`) was tried against, how, and
what it does not do yet. As of version 0.5.3 and the changes listed under Unreleased in the
[changelog](../CHANGELOG.md). If you connect it to a server not listed here, a short note of what
worked and what did not (with **Settings ▾ › Save diagnostics…** attached) helps everyone.

## Tested

| Server | How | What was tried |
|---|---|---|
| The practice plant (MPS 500 learning factory, served by the plugin or `uaaml serve --nodeset … --simulate`, OPC UA .NET Standard stack 1.5.378) | The automated tests of every build (about 2 000 tests, many of them against the running plant), and by hand in the AutomationML Editor 6.4.3.8 | Connect secured and unsecured, trust prompt, browse, import types, take nodes, bind, live values, watch, check bindings, limits, history, events and alarms (acknowledge, comment, confirm), write values, call methods, write model values, several servers at once, disconnect and reconnect by hand |
| The practice plant with the profile `--like s7` (limits and behaviour after a Siemens S7-1500: at most 10 sessions, 1000 monitored items, few browse continuation points, small messages, operation limits, structures, sensor faults) | Automated tests | Limits of the server (live values, check and limits of 600 bound values under 1000 monitored items), values with bad or uncertain status, structures (UDT, DTL) decoded, a namespace added at runtime, two plants with the same ApplicationUri, the line cut through a relay, certificates expired or signed by a CA whose certificate or revocation list is missing |
| The document server (`uaaml serve <doc.aml>`, **Serve**) | Automated tests; UaExpert by hand | Served instances, types, simulation, network mode with trusted clients only |
| FA³ST Service 1.4.0-SNAPSHOT (AAS runtime) | By hand with Docker Desktop, against the practice plant (2026-11-30) | Shells exported with AIMC 1.0: connected by the Asset Interfaces Description alone and kept the value live |
| AAS-Camel-DMP (Aalborg University, commit 67d26f8, on Eclipse BaSyx) | By hand with Docker Desktop, against the practice plant (2026-11-30) | Shells exported with AIMC 2.0, endpoint without security |
| `uaaml` on Linux (Debian 12 container, .NET SDK 8.0) | By hand (2026-12-01) and the Linux job of CI | Build, `uaaml roundtrip` on the DI NodeSet, `uaaml serve --nodeset` with the practice plant, `uaaml aas` with AIMC 1.0 and 2.0 |

Details of the AAS runs: [aas.md](aas.md).

## Not tested yet

- **A real PLC.** No Siemens S7-1500, Beckhoff, B&R, CODESYS or other controller has been connected
  in a test so far. The profile `--like s7` of the practice plant imitates the limits Siemens
  documents for the S7-1500 server; it is not the real thing.
- Other server stacks (open62541, Unified Automation, Prosys, Softing, KEPServerEX and the like).
- Historians that keep the history of a PLC's values under NodeIds of their own.
- The plugin in another AutomationML Editor than 6.4.x on .NET 8 or 10, and `uaaml` on ARM or macOS.

## Known limits

- **Structures.** Values of a structured DataType (an UDT or the DTL of an S7) are shown field by
  field, JSON-like (`{"Running":true,"Mode":1,"LastCycleEnd":{"YEAR":2026,…}}`), once the server's
  types are loaded: the first time a structure arrives, from its DataTypeDefinitions or type
  dictionaries. A structure whose type the server does not describe shows "(structure not decoded)".
  A structure is not written as a whole; write its fields where the server has them as variables of
  their own.
- **Server limits.** Live values, the binding check, the limits and the watch share one monitored item
  per node, so 600 bound values with limits take 600 of an S7-1500's 1000, not 1800. Items the server
  still refuses are named with the reason ("the server allows no more monitored items", "not on this
  server", "no right to read") and asked for again every 30 seconds.
- **Same ApplicationUri.** Two machines of a series that give their servers the same ApplicationUri
  are both connected, but the bindings, which name a server by its ApplicationUri, cannot tell them
  apart: they go to the one connected first, and the plugin says so. When that one is disconnected,
  the plugin asks before the other takes them. Give the PLCs different
  application names (in TIA Portal, the name of the OPC UA server of each CPU).
- **Namespaces added while connected.** An online change that adds a namespace is taken up when a
  binding names it (the server's namespaces are read once more, at most every five seconds). A
  namespace table that changed otherwise (indexes moved, a program downloaded anew) is taken as a
  lost connection when that read notices it: nothing is read or written until the table is read
  again and the subscriptions are made anew with it, which happens by itself. A move that brings no
  namespace the session lacks is not looked for while connected; a lost connection reads the table
  anew in any case.
- **Browsing.** A server that drops a continuation point while a large folder is read has the browse
  made again once; dropped again, the folder says so instead of showing a shorter list. A client
  browses at most three nodes at once, and a browse the server refuses for want of continuation
  points (BadNoContinuationPoints) is asked again once a moment later.
- **Certificates for another host.** The OPC UA stack's client does not refuse a server certificate
  that names another host than the one connected to. AMLOpcUa checks it itself on secured
  connections: such a certificate is never accepted unasked (`--accept`; pin it with
  `--accept=<sha256>`), the trust question names the hosts it was made for, and a certificate trusted
  before, or signed by a trusted CA, is used with a warning at every connect. A certificate with IP
  addresses only fits a name that resolves to one of them; a short name fits its full name.
- **HTTP.** The live page and the AAS server speak HTTP without TLS.

What is planned for these is listed in the changelog when it is done.
