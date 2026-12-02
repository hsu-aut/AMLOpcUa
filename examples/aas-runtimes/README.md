# Shells another AAS runtime keeps live

`model.aml` is a plant model of one's own for the processing station of the practice plant:
`Plant/ProcessingStation` with 37 values (nameplate, state, counters, and the modules with their
drives, cylinders, sensors and controllers), each with a data type, no OPC UA in it. `uaaml bind`
binds it to the station `ST30_Processing` of the plant by the words of both paths and writes
`station.aml`: each value gets the NodeId of its variable (OPC 10000-83 Annex A). `uaaml aas` turns
those bindings into an Asset Administration Shell with an Asset Interfaces Description, the values,
and an Asset Interfaces Mapping Configuration (docs/aas.md). Two runtimes of others read those
submodels, connect to the plant by the description alone, and keep the values live:

| Runtime | AIMC it reads | Folder | Values live (of 37) |
|---|---|---|---|
| [FA³ST Service](https://github.com/FraunhoferIOSB/FAAAST-Service) 1.4.0-SNAPSHOT, Fraunhofer IOSB | 1.0 | `faaast/` | 37 written, 32 moving; 3 texts in Java's form |
| [AAS-Camel-DMP](https://github.com/AAU-AASPIRE/aas-camel-dmp) at 67d26f8, Aalborg University, on Eclipse BaSyx | 2.0 | `camel/` | 37 written, 32 moving |

Needed: the .NET 8 SDK for `uaaml`, Docker Desktop (Windows or macOS; tried on Windows 11 with Docker
Desktop 4) with Compose, `curl`, and a shell (`sh`; Git Bash on Windows). On Linux without Docker Desktop,
see the last section.
Commands run from this folder; `uaaml` stands for `dotnet run --project ../../dotnet/OpcUaAml.Tool --`.

## 1. The plant

```bash
uaaml serve --nodeset ../mps500/MPS500.NodeSet2.xml --simulate
```

It serves at `opc.tcp://127.0.0.1:4840/AMLOpcUa`, without security, to this computer only;
`--simulate` lets numbers swing (a new value about twice a second), counters count and booleans toggle.

## 2. The binding

```bash
uaaml bind opc.tcp://127.0.0.1:4840/AMLOpcUa model.aml --model Plant/ProcessingStation --apply -o station.aml --insecure --accept
```

It searches the whole server (five stations and the transfer system, 194 variables) and finds the
processing station by the words: all 37 values `sure` (21) or `likely` (16), each the variable meant,
for example `Drill/Spindle/SpindleSpeed -> MPS500/ST30_Processing/MD_Drilling_unit/DV_Drill_spindle/Speed`
and `State -> StationState/CurrentState`. It ends with `Bound 37 value(s)`. `station.aml` as written
here is in the folder already. Without `--apply` it only proposes; `--report` writes the proposals
as CSV.

Of the station's 43 variables six are not in the model: the DI revisions, `DeviceManual`,
`RevisionCounter` and `CurrentState/Id` hold no value in the plant (the server answers
`BadWaitingForInitialData`).

## 3. The shells

```bash
uaaml aas opc.tcp://127.0.0.1:4840/AMLOpcUa station.aml --element Plant/ProcessingStation -o faaast/station.json --insecure --accept
uaaml aas opc.tcp://127.0.0.1:4840/AMLOpcUa station.aml --element Plant/ProcessingStation --aimc 2.0 -o camel/aas/station.json --insecure --accept
```

Each prints `1 shell(s), 37 binding(s), AIMC 1.0` (or `2.0`). The interface names the plant's
endpoint as `base` and, since `uaaml` connected without security, `nosec_sc`; the values are 18
xs:boolean, 12 xs:double, 5 xs:string and 2 xs:unsignedInt, as the model types them. The two files
as written here are in the folders already.

## 4. FA³ST

```bash
cd faaast && docker compose up -d && cd ..
sh values.sh http://127.0.0.1:8080/api/v3.1
```

After some seconds FA³ST logs `Asset connection established (endpoint: opc.tcp://127.0.0.1:4840/AMLOpcUa)`
and the values move between the three answers. Measured with the values removed from a copy of the
shell first, so that whatever stands there came from the plant: FA³ST writes all 37; the 32 the plant
changes move, the counters a few counts behind the plant (on a busy computer FA³ST took a new value
of each about every ten seconds, with one binding within two); `SerialNumber` and `StationNumber`
read as the plant has them. `Manufacturer`, `Model` and `State` are LocalizedText in the plant, and
FA³ST writes them into the string property in Java's form, `LocalizedText[locale=null, text=Festo Didactic]`.

Given the AIMC 2.0 file instead, FA³ST leaves the mapping aside and answers the values the document had.
`docker compose down` ends it.

## 5. AAS-Camel-DMP

```bash
cd camel && docker compose up -d --build && cd ..
sh values.sh http://127.0.0.1:8081
```

The first start builds the DMP from its sources (some minutes). Its status
(`http://127.0.0.1:8082/management/status`) shows 37 mappings `installed`, and BaSyx answers moving
values. Measured as for FA³ST: all 37 written, the 32 the plant changes move with each poll (17 or 18
different values of a double in 20 reads two seconds apart), the five texts read as the plant has
them, LocalizedText as its text. Given the AIMC 1.0 file, the DMP leaves it aside.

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
