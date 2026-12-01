# Opc2Aml, vendored

| | |
|---|---|
| Upstream | https://github.com/OPCF-Members/Opc2Aml |
| Commit | `9d8fa9617f41bf76dd4036f4da369826a9d214ac` (2026-01-13, "139 invalid parent node (#149)") |
| License | MIT, see [LICENSE](LICENSE) |
| Included | The library project only: `*.cs`, `Opc2Aml.csproj`, `Properties/`, `UANodeSet.xsd`, `app.config.json`, `README.md`, `LICENSE`. Not the console (`Opc2AmlConsole/`) or the tests (`SystemTest/`). |

Opc2Aml is not published on NuGet and is used here as a library, so the source
is part of this repository. Every change to it is a numbered patch in
[`../patches/`](../patches), marked `AMLOpcUa patch NNNN` in the code, so it
can be reported upstream and reapplied after an update.

| Patch | Why |
|---|---|
| 0001 skip unresolvable non-hierarchical references | A non-hierarchical reference whose source or target has no AML element made Opc2Aml throw a `NullReferenceException`. Two causes were found. The first: DI 1.05.0 made `ConnectsTo` non-hierarchical, and the placeholders `<CPIdentifier>` (under `NetworkType`) and `<NetworkIdentifier>` (under `ConnectionPointType`) hang off their type only through it, so every NodeSet that depends on DI 1.05.0 failed. The second, found later and fixed by patch 0009: a BrowseName containing an underscore. The patch skips such a reference and reports it in a new `NodeSetToAML.Warnings` list; what it now skips is the first case only. |
| 0002 OPC UA stack 1.5.378 under MIT | Opc2Aml references OPC UA .NET Standard 1.5.375.443, published under the OPC Foundation's dual license (RCL/GPL 2.0). 1.5.378 is the first release under MIT. It seals `ExpandedNodeId`, from which `AmlExpandedNodeId` derived; the class now wraps one. IDs are unchanged: the test `Class_IDs_are_identical_to_the_published_library` compares them with the libraries the OPC Foundation generated with 1.5.375. |
| 0003 model order without cycles | `OrderModelInfo.AddCompiled` collected the requirements of every model in a NodeSet file for each of them and recursed without a visited check. A NodeSet that declares several models requiring each other (an AML document exported by the AML-UA-XSLT rules declares one per library) sent it into endless recursion and a stack overflow. Now only the model's own entry counts, and a model already collected is not entered again. |
| 0004 instances only below Objects | `CreateInstances` follows every hierarchical reference below the Objects folder and treats each target as an instance. The AutomationML file view of OPC 30040 and of the AML-UA-XSLT rules organizes the AML classes, which are ObjectTypes, in folders below Objects; an ObjectType has no type definition, so the conversion failed with a NullReferenceException. Type nodes are now skipped there as children; the type libraries cover them. A non hierarchical reference to a type node, such as `HasCondition` to a ConditionType, is kept (the first version of the patch skipped those too). |
| 0005 ordinal string comparison | `IsolateNodeId` and `GetNodeIdPrefix` run for every link and interface ID and compared with the culture aware `StartsWith` and `IndexOf`, which in .NET 8 go through ICU: about 1.5 s of a 17 s DI conversion. IDs are URL encoded ASCII, so an ordinal comparison gives the same result. |
| 0006 structures containing themselves | `RecurseStructures` expands the fields of a structure into nested attributes, field by field, and calls itself for a field whose type is a structure. A structure that contains itself, directly or through other structures, recursed until the stack overflowed, which ends the process (in the plugin: the AutomationML Editor). Glass v2 has such a structure. A structure met inside its own expansion now keeps its type reference without fields. |
| 0007 references to nodes no model defines | A reference whose target no loaded model defines (an IRDI dictionary entry, which lives in the external dictionary, or a node of a model not required) stopped the conversion: `UpdateDerived` threw "Can't find node" (MetalForming), `AddNonHierarchicalReferences` a NullReferenceException (MachineVision). `UpdateDerived` only looks for Variables among the targets and now skips unknown ones; a non hierarchical reference with an unknown end is skipped and reported like in patch 0001. |
| 0008 symmetric non hierarchical references | `AddNonHierarchicalReferences` names the target's interface class after the reference type and its InverseName. A symmetric reference type has none, and reading it threw a NullReferenceException (MachineVision). The other end of a symmetric reference now uses the reference type's own class. |
| 0009 path segments instead of splitting on "_" | The path of a declaration below its type is built by joining the BrowseNames with `_`, and `FindNonHierarchicalReference` split that name on `_` again to find the element. A BrowseName that contains an underscore broke the split, no element was found, and patch 0001 then skipped the reference: the states and transitions of such a type arrived, but none of their `FromState`, `ToState` or `HasCause` references, so the machine had no edges and nothing said so. Measured on Machinery: `MachineryItemState_StateMachineType` had 16 transitions and 0 ends, `MachineryOperationModeStateMachineType` beside it had 16 and 16. 26 NodeSets of the OPC Foundation's repository carry such names. The path is now kept as its segments.
| 0010 a plain AML file instead of an .amlx container | `CreateAML` wrote its result as an `.amlx` container through `AutomationMLContainer.AddRoot(Stream, Uri)`. That class lives in `Aml.Engine`, which the AutomationML Editor brings along in a version of its own, and there the signature differs: inside the editor every conversion failed with "Method not found: `System.IO.Packaging.PackagePart Aml.Engine.AmlObjects.AutomationMLContainer.AddRoot(...)`", so no NodeSet could be imported from the plugin at all. Nothing in this repository needs the packaging; the converter now writes `<name>.aml` with `CAEXDocument.SaveToFile`, and the importer and the conversion cache read that file. Reading a user's `.amlx` is untouched. |
| 0011 no undo for the converter's own documents | Aml.Engine records a change for undo through whatever `UndoRedoService` is registered with its `ServiceLocator`, for every document. The AutomationML Editor registers one for the whole process and answers each recorded change with a synchronous call on its UI thread, where WPF then queries its commands and waits for a lock the conversion holds. Converting a small model with the UA base model recorded 1.5 million changes; an import that takes 20 s on the command line ran for many minutes in the editor and froze it. `CreateAML` now pauses recording for the two documents it creates (`Pause(document)`, which leaves the editor's own documents alone). The test `UndoServiceTests` registers a service and counts. |

## Updating

1. Copy the library files of the new upstream commit over this folder.
2. Apply the patches in order (`git apply ../patches/NNNN-*.patch` from this
   folder); drop a patch that upstream has made unnecessary.
   Patch 0010 is no longer needed for its reason: since the plugin converts
   in a process of its own (`converter\uaaml.exe`, AMLOpcUa 0.2.0), Opc2Aml
   runs with the Aml.Engine it was built against, where `AddRoot` exists. It
   stays because the plain file is what the importer and the conversion cache
   read and needs no unzipping; on the next update it can go, together with
   reading the container back in `NodeSetImporter`.
3. Run `dotnet test dotnet/OpcUaAml.Tests`, update the commit above.
