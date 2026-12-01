# Shells another AAS runtime keeps live

`station.aml` holds one station with one binding: `Plant/ProcessingStation/Drill/SpindleSpeed`
is bound by its NodeId (OPC 10000-83 Annex A) to the spindle speed of the practice plant,
`nsu=http://hsu-hh.de/UA/MPS500/;i=1167`. `uaaml aas` turns that binding into an Asset
Administration Shell with an Asset Interfaces Description, the values, and an Asset
Interfaces Mapping Configuration (docs/aas.md). Two runtimes of others read those
submodels, connect to the plant by the description alone, and keep the value live:

| Runtime | AIMC it reads | Folder |
|---|---|---|
| [FA³ST Service](https://github.com/FraunhoferIOSB/FAAAST-Service) 1.4.0-SNAPSHOT, Fraunhofer IOSB | 1.0 | `faaast/` |
| [AAS-Camel-DMP](https://github.com/AAU-AASPIRE/aas-camel-dmp) at 67d26f8, Aalborg University, on Eclipse BaSyx | 2.0 | `camel/` |

Needed: the .NET 8 SDK for `uaaml`, Docker Desktop (Windows or macOS; tried on Windows 11 with Docker
Desktop 4) with Compose, `curl`, and a shell (`sh`; Git Bash on Windows). On Linux without Docker Desktop,
see the last section.
Commands run from this folder; `uaaml` stands for `dotnet run --project ../../dotnet/OpcUaAml.Tool --`.

## 1. The plant

```bash
uaaml serve --nodeset ../mps500/MPS500.NodeSet2.xml --simulate
```

It serves at `opc.tcp://127.0.0.1:4840/AMLOpcUa`, without security, to this computer only;
`--simulate` lets the spindle speed swing.

## 2. The shells

```bash
uaaml aas opc.tcp://127.0.0.1:4840/AMLOpcUa station.aml --element Plant/ProcessingStation -o faaast/station.json --insecure --accept
uaaml aas opc.tcp://127.0.0.1:4840/AMLOpcUa station.aml --element Plant/ProcessingStation --aimc 2.0 -o camel/aas/station.json --insecure --accept
```

Each prints `1 shell(s), 1 binding(s), AIMC 1.0` (or `2.0`). The interface names the plant's
endpoint as `base` and, since `uaaml` connected without security, `nosec_sc`. The two files as
written here are in the folders already.

## 3. FA³ST

```bash
cd faaast && docker compose up -d && cd ..
sh values.sh http://127.0.0.1:8080/api/v3.1
```

After some seconds FA³ST logs `Asset connection established (endpoint: opc.tcp://127.0.0.1:4840/AMLOpcUa)`,
and the value moves between the three answers, for example:

```
{"Drill_SpindleSpeed":873.195}
{"Drill_SpindleSpeed":875.861}
{"Drill_SpindleSpeed":956.487}
```

Given the AIMC 2.0 file instead, FA³ST leaves the mapping aside and answers the document's 1450.
`docker compose down` ends it.

## 4. AAS-Camel-DMP

```bash
cd camel && docker compose up -d --build && cd ..
sh values.sh http://127.0.0.1:8081
```

The first start builds the DMP from its sources (some minutes). Its status
(`http://127.0.0.1:8082/management/status`) shows the mapping `installed`, and BaSyx answers
moving values. Given the AIMC 1.0 file, the DMP leaves it aside.

## Why the containers have a `plant` beside them

A client asks the server for its endpoints first and then connects to the address the server
names, here `opc.tcp://127.0.0.1:4840`. Inside a container that is the container itself. The
`plant` service shares the runtime's network and forwards that address to the host
(`host.docker.internal`), so the shells stay as `uaaml` wrote them. A plant in a network names an
address the containers reach, and needs no such forward.

Docker Desktop forwards `host.docker.internal` to the host's loopback, where `uaaml serve` listens. Docker
Engine on Linux (also inside WSL 2 without Docker Desktop) maps it to the bridge gateway instead, where
nothing listens, and the runtimes do not connect. There, give the runtime service `network_mode: host`, leave
out the `plant` service and the `ports` lines, and reach FA³ST at `http://127.0.0.1:8080/api/v3.1`; for
AAS-Camel-DMP, set `DMP_MANAGED_AAS_REPOSITORY_URI=http://127.0.0.1:8081`. Not tried here.
