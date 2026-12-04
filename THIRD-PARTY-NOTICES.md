# Third-party notices

This project includes or redistributes the following components. The license
of this project (MIT, see [LICENSE](LICENSE)) does not apply to them; each is
used under its own license, referenced below.

## Source code included in this repository

| Component | Version | License | Copyright |
|---|---|---|---|
| [Opc2Aml](https://github.com/OPCF-Members/Opc2Aml), in `third_party/Opc2Aml/` | commit 9d8fa96 (2026-01-13), with patches 0001 to 0013 in `third_party/patches/` (this project's, MIT; `third_party/Opc2Aml/UPSTREAM.md` lists them) | MIT | 2021 OPC Foundation |

## Data files included in this repository and in the plugin package

| Component | Version | License | Copyright |
|---|---|---|---|
| OPC UA base NodeSet `Opc.Ua.NodeSet2.xml`, from [UA-Nodeset](https://github.com/OPCFoundation/UA-Nodeset) | 1.05.07 (2026-05-01) | OPC Foundation MIT License 1.00 | 2005-2026 The OPC Foundation, Inc. |
| OPC UA for Devices NodeSet `Opc.Ua.Di.NodeSet2.xml`, from UA-Nodeset | 1.05.0 (2025-11-15) | OPC Foundation MIT License 1.00 | 2005-2024 The OPC Foundation, Inc. |
| AML base types NodeSet `Opc.Ua.AMLBaseTypes.NodeSet2.xml`, from the unit tests of [AML-UA-XSLT](https://github.com/AutomationML/AML-UA-XSLT) (commit a144dcc) | 1.00 (2016-02-22) | OPC Foundation MIT License 1.00 (file header); repository MIT | 2005-2021 The OPC Foundation, Inc.; 2021 AutomationML e.V. |
| AML standard libraries NodeSet `Opc.Ua.AMLStandardLibraries.NodeSet2.xml`, generated from `1_AMLBaseLibraries.aml` of AML-UA-XSLT | 2.2.0 (2026-01-01) | MIT | 2021 AutomationML e.V. (libraries) |
| UANodeSet schema `schema/UANodeSet.xsd`, from UA-Nodeset (`Schema`, commit 4b79bcf), for the load check of the round trip | 1.05.04 (2024-12-01) | OPC Foundation MIT License (SPDX header) | 2026 OPC Foundation |
| UNECE units for EngineeringUnits `units/UNECE_to_OPCUA.csv`, from UA-Nodeset (`Schema`, branch `latest`, taken 2026-11-15), embedded unchanged into `OpcUaAml.Core.dll` | 1827 units | OPC Foundation MIT License 1.00 | The OPC Foundation, Inc.; codes and symbols after UNECE Recommendation 20 |

| AutomationML object reference attribute types, `libraries/AutomationML_ObjectReferences_AttributeTypeLib_AMLEd2_1.1.1-beta.aml` | 1.1.1-beta | AutomationML e.V. (object reference attribute types by Rainer Drath) | Embedded unmodified into `OpcUaAml.Core.dll` and copied into documents that get a VDI 3682 link, because the AutomationML Editor does not load libraries through a file reference. The same file is available through the library manager of the AutomationML Editor. |

Test fixtures in `dotnet/OpcUaAml.Tests/Fixtures/` are further NodeSets and
AML libraries from UA-Nodeset (tags `UA-1.05.05-2025-06-30`,
`DI-1.04.0-2022-11-03`, `UAFX-1.00.04-2026-07-22`), under the same license.
`Fixtures/aml-ua-xslt/` holds the unit tests of
[AML-UA-XSLT](https://github.com/AutomationML/AML-UA-XSLT) (commit a144dcc),
MIT, Copyright 2021 AutomationML e.V. They are not part of the plugin package.

## Redistributed in the plugin package

Each row names the files it covers; the plugin's tests check that every
assembly in the package is named here (`PackageTests`).

| Component | Files | Version | License | Copyright |
|---|---|---|---|---|
| This project (plugin, core, converter `uaaml`) | `Aml.Editor.Plugin.OpcUa.dll`, `OpcUaAml.Core.dll`, `uaaml.dll`, `uaaml.exe` | see the package | MIT, see [LICENSE](LICENSE) | 2026 Hamied Nabizada and contributors |
| [Opc2Aml](https://github.com/OPCF-Members/Opc2Aml), built from `third_party/Opc2Aml/` | `Opc2Aml.dll` | commit 9d8fa96 with patches 0001 to 0013 | MIT | 2021 OPC Foundation |
| [OPC UA .NET Standard](https://github.com/OPCFoundation/UA-.NETStandard) (Opc.Ua.Core, .Types, .Client, .Client.ComplexTypes, .Server, .Configuration, .Security.Certificates, .Gds.Client.Common, .Gds.Server.Common) | `Opc.Ua.*.dll` | 1.5.378.196 | OPC Foundation MIT License 1.00 | 2005-2025 OPC Foundation, Inc. |
| [Aml.Engine](https://github.com/AutomationML/AMLEngine2.1), Aml.Engine.Resources, Aml.Engine.Services; only in `converter/`, the converter's own copy (the plugin itself uses the editor's) | `Aml.Engine.dll`, `Aml.Engine.Resources.dll`, `Aml.Engine.Services.dll` | 4.5.2, 4.2.1, 4.3.1 | MIT | AutomationML e.V. |
| [Octokit](https://github.com/octokit/octokit.net), a dependency of Aml.Engine.Services; only in `converter/`, not called by this project | `Octokit.dll` | 14.0.0 | MIT | 2017 GitHub, Inc. |
| [Microsoft Edge WebView2 SDK](https://www.nuget.org/packages/Microsoft.Web.WebView2) (hosts the modeler; the WebView2 Runtime itself comes with Windows and is not shipped) | `Microsoft.Web.WebView2.Core.dll`, `Microsoft.Web.WebView2.Wpf.dll`, `Microsoft.Web.WebView2.WinForms.dll`, `WebView2Loader.dll` | 1.0.4191.47 | BSD-3-Clause style license of the package (`LICENSE.txt` in the NuGet package) | Microsoft Corporation |
| [BitFaster.Caching](https://github.com/bitfaster/BitFaster.Caching) | `BitFaster.Caching.dll` | 2.6.0 | MIT | 2020 Alex Peck |
| [Newtonsoft.Json](https://github.com/JamesNK/Newtonsoft.Json) | `Newtonsoft.Json.dll` | 13.0.4 | MIT | 2007 James Newton-King |
| Microsoft.Extensions.Configuration, .Binder, .Json, .FileExtensions, .Abstractions, FileProviders, FileSystemGlobbing, Primitives, Logging, Options, DependencyInjection | `Microsoft.Extensions.*.dll` | 9.0.1 and 10.0.8 | MIT | .NET Foundation and Contributors |
| System.Security.Cryptography.Xml, System.Security.Cryptography.Pkcs (signing and checking UAFX Descriptors) | `System.Security.Cryptography.Xml.dll`, `System.Security.Cryptography.Pkcs.dll` | 8.0.5 and 8.0.2 | MIT | .NET Foundation and Contributors |
| System.Text.Json, System.Text.Encodings.Web, System.IO.Pipelines, System.IO.Packaging, System.Collections.Immutable, System.Diagnostics.DiagnosticSource, System.Formats.Asn1 | `System.Text.Json.dll`, `System.Text.Encodings.Web.dll`, `System.IO.Pipelines.dll`, `System.IO.Packaging.dll`, `System.Collections.Immutable.dll`, `System.Diagnostics.DiagnosticSource.dll`, `System.Formats.Asn1.dll` | 10.0.x | MIT | .NET Foundation and Contributors |

### The graphical modeler, in `modeler-assets/`

The web build of [NodeSet.js](https://github.com/HamiedNabizada/NodeSet.js)
(release pinned in `.github/workflows/ci.yml`), MIT, Copyright 2026 Hamied
Nabizada and contributors. Its script bundles these libraries; the license
comments the bundler keeps are in `modeler-assets/main.*.js.LICENSE.txt`.

| Library | License | Copyright |
|---|---|---|
| React, React DOM, scheduler | MIT | Facebook, Inc. and its affiliates |
| diagram-js, @bpmn-io/diagram-js-ui, didi, min-dash, min-dom, tiny-svg, object-refs, path-intersection, inherits-browser (ISC) | MIT, ISC | Camunda Services GmbH and the bpmn.io contributors |
| Preact | MIT | Jason Miller |
| htm | Apache-2.0 | Google LLC |
| clsx, domify, loose-envify, js-tokens | MIT | their authors |
| [@xmldom/xmldom](https://github.com/xmldom/xmldom) | MIT | 2019-present Christopher J. Brody and other contributors |

The bundles `nodeset-ua.*.js` and `nodeset-di.*.js` carry the OPC UA base and
DI NodeSets listed above, under the OPC Foundation MIT License 1.00.

Version 1.5.378 is the first release of the OPC UA .NET Standard stack under
the MIT license. Opc2Aml itself references 1.5.375, which was published under
the OPC Foundation's dual license (RCL for members, GPL 2.0 otherwise); patch
0002 moves it to 1.5.378.

## Used at build time or provided by the AutomationML Editor, not redistributed

| Component | License |
|---|---|
| Aml.Editor.Plugin.Contract, Aml.Editor.API, Aml.Skins, MahApps.Metro, ControlzEx (the editor brings them) | MIT |
| xunit, Microsoft.NET.Test.Sdk (tests only) | Apache-2.0, MIT |
| NodeSet.js build tools (webpack, TypeScript and others) | MIT and others |
