# Security and hardening

What AMLOpcUa (the plugin in the AutomationML Editor and the command line tool `uaaml`) opens on a
computer, where it connects to, where it keeps keys and settings, and what an administrator should
set. As of version 0.5.3 and the changes listed under Unreleased in the [changelog](../CHANGELOG.md).
How to report a vulnerability: [SECURITY.md](../SECURITY.md).

## Ports the plugin and the tool open

Nothing listens until you start it. Every server below stops when you stop it, close the document,
close the plugin or end the editor.

| What | Started by | Port | Interface | Who gets in |
|---|---|---|---|---|
| Practice plant (the MPS 500, simulated) | **Practice plant** (Server tab), lessons, booth mode | the first free of 4840 to 4849 | 127.0.0.1 only | Any program on this computer: endpoints without security and with SignAndEncrypt; client certificates are accepted without asking; anonymous |
| Document server | **Serve** (Server tab), `uaaml serve <doc.aml>` | 48400, or the port given | 127.0.0.1; with **Network** / `--network` every interface of the computer | Local: as the practice plant. Network: SignAndEncrypt endpoints only (no endpoint without security, none that only signs), only clients whose certificate was trusted (`uaaml clients --trust`, or the certificates folder); anonymous |
| NodeSet server | `uaaml serve --nodeset …` | 4840, or `--port` | as the document server | as the document server, with its own trust list (`uaaml clients --nodeset`) |
| Live values as a web page | **Live values as a web page…** | 48480 | 127.0.0.1; with **To the network** every interface (IPv4 and IPv6) | Who knows the address with its key (`?t=…`, random per start). HTTP without TLS; GET only, nothing is written |
| Asset Administration Shell, served live | **Asset Administration Shell…** › serve | 48481 | as the live page | Who knows the address with its key (first path segment). HTTP without TLS; reading only (AAS API, Part 2) |
| Pipe for assistants (AML MCP server) | on by default while a document with a file is open (**Settings ▾ › Let assistants read bound values**) | named pipe, no TCP port | this computer, this Windows user only (`CurrentUserOnly`) | Programs of the same user; they can read the bound values of the open document, nothing else; each question is logged |

The two HTTP servers answer at most 64 connections at once, at most 16 from another computer and 48
from this one (a browser opens several); one more is answered "503, try again" with Retry-After. They
give each connection two seconds for its request and answer a failure with a plain "The answer
failed", in the plugin's language (the reason goes to the plugin's log). Their key keeps chance visitors out; it is not a password, and it travels
in clear text: in a network, use them only where everybody who can listen may read the values.

The graphical modeler runs in WebView2 from a virtual host name inside the editor; it opens no port.

## Connections the plugin and the tool make

| Where to | When | What travels |
|---|---|---|
| The OPC UA servers you connect (`opc.tcp://…`) | **Connect**, **Connect all**, `uaaml` commands with an endpoint | OPC UA, secured when **Secure** is ticked (default) or the server offers only that; user and password only over a secured channel |
| A discovery server, port 4840 of a host | **Find servers** | FindServers and GetEndpoints, without security (as OPC 10000-12 defines them) |
| `https://uacloudlibrary.opcfoundation.org/` | **Cloud Library…**, `uaaml cloud …`, uploading a model | Searches and downloads; your Cloud Library user name and password, over HTTPS; the password is never stored |
| `https://api.github.com/`, `https://raw.githubusercontent.com/` (OPCFoundation/UA-Nodeset) | **Companion specs…**, `uaaml opcf …` | The list and the files of the published NodeSets; no account |
| `https://github.com/hsu-aut/AMLOpcUa` | **Manual** and the **?** buttons | Opened by your browser, not by the plugin |

Nothing else: no telemetry, no update check. Updates come through the PlugIn Manager of the
AutomationML Editor (nuget.org), which the editor runs, not the plugin. **Save diagnostics…** writes
a file; it sends nothing.

### Proxy

The HTTPS connections (Cloud Library, companion specifications) use the proxy of Windows (the
Internet Options, as Edge does) or, when set, the environment variables `HTTPS_PROXY`, `HTTP_PROXY`
and `NO_PROXY`, as .NET does by default. The plugin passes no Windows login to the proxy: a proxy
that asks for one answers 407 and the download fails with that status. Give the credentials in the
variable then (`HTTPS_PROXY=http://user:password@proxy:8080`) or exempt the two hosts in the proxy.
OPC UA connections (`opc.tcp`) never go through an HTTP proxy.

## Files, keys and settings

| Where | What | Who should read it |
|---|---|---|
| `%LOCALAPPDATA%\AMLOpcUa\pki` | The client certificate of the plugin and `uaaml` (`own`), its private key, the server certificates you trusted (`trusted`) or that were refused (`rejected`) | The Windows user only (the folder inherits the profile's rights). Protect the private key like a password |
| `%LOCALAPPDATA%\AMLOpcUa\pki-server`, `pki-nodeset-server` | Certificate and key of the document server and of the NodeSet server, and the clients they trust | as above |
| `%LOCALAPPDATA%\AMLOpcUa\descriptors` | The keys you sign UAFX Descriptors with, and the certificates you trust for them | as above |
| `%APPDATA%\AMLOpcUa\settings.json` | The settings: folders, recent endpoints, the servers connected before with their address, security and user name, the Cloud Library user name. Never a password | The user; it roams with a roaming profile |
| `%LOCALAPPDATA%\AMLOpcUa\logs` | The log: what was imported, connected, written and why something failed; endpoint URLs and node names, no passwords. Archives older than 30 days are deleted, at most ten kept | The user, and support when you give it to them (**Save diagnostics…** removes the user names from the settings it adds; the logs and folder paths still hold local paths with the Windows user name, and the names of documents and servers) |
| `%LOCALAPPDATA%\AMLOpcUa\…` (conversions, models, cloudlibrary, opcfoundation, server-nodesets, attachments, WebView2) | Caches, downloaded and applied models, the modeler's browser profile | The user |

The full list: [manual, Where the plugin keeps its files](manual.md#where-the-plugin-keeps-its-files).

## Defaults

| Setting | Default | Why |
|---|---|---|
| **Secure** when connecting | on | A server is reached over a signed and encrypted channel when it offers one |
| A server certificate this computer does not know | asked for, with its SHA-256 fingerprint; trusted, exactly that one is kept | Trust on first use; compare the fingerprint with the one the server's administrator gives |
| Practice plant, document server, live page, AAS server | on this computer only | Nothing reaches the network unless you tick it |
| **Receive events after connecting** | on | Alarms of the plant are shown |
| **Let assistants read bound values** | on | The pipe only answers programs of the same Windows user; switch it off where no assistant is used |
| Writing to the plant (**Write value**, **Call method**, **Write model values**) | available after connecting, each write confirmed | Writing changes a running plant: see below |

## What an administrator should set

- **Firewall.** Inbound: keep 4840 to 4849, 48400, 48480 and 48481 closed unless someone serves to
  the network on purpose; open them for the computers that need them only. Outbound: allow
  `opc.tcp` to the plant networks the engineers work with, and HTTPS to the two hosts above only if
  Cloud Library and companion specifications are wanted.
- **Trust.** Give the client certificate (`pki\own\certs\AMLOpcUa [<thumbprint>].der`, exported with
  **Settings ▾ › Certificates…**) to the administrator of each server and have it trusted there; do
  not run servers that accept every client. Remove certificates no longer needed in
  **Certificates…**.
- **Users on the plant.** Connect with an OPC UA user that may only read where reading is enough;
  the plant decides what a user may write, not the plugin.
- **Assistants.** Switch **Let assistants read bound values** off where no AML MCP server is used.
- **Serving to the network.** The live page and the AAS server send values in clear text; use them in
  a network where that is allowed, or keep them on this computer.
- **Administrator lock (planned, package P4 of the industry round; not in this version).** A machine-wide
  policy (`%ProgramData%\AMLOpcUa\policy.json`) is planned that switches writing, method calls and
  connections without security off for every user, the commands greyed with "locked by your
  administrator". Until it exists, rely on the plant's user rights.
- **Write log (planned, package P4; not in this version).** A permanent, append-only record of every
  write, method call and acknowledgement (time, Windows user, OPC UA user, endpoint, node, old and new
  value, result) under `%LOCALAPPDATA%\AMLOpcUa\audit` is planned. Until it exists, writes are in the
  plugin's log only, which is rolled over and cleaned up after 30 days.

## What the plugin guards against by itself

- XML is read without DTDs (NodeSets, documents, signal lists, external libraries, Descriptors).
- Archives (`.xlsx` signal lists, the root document of `.amlx` containers, UAFX Descriptors) that would unpack to far
  more than they hold are refused.
- External libraries a document references are opened as given, as the AutomationML Editor opens
  them, on a share (`\\server\AML\Libs`) too, and read without a DTD. An address that is no file
  (`http://…`) is not fetched.
- User and password are sent only over a secured channel; the CLI refuses `--user` with an
  unsecured endpoint.
- Passwords are never stored, neither in the settings nor in the log.

## Third-party components

What the package ships and under which licenses: [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md).
CI checks the dependencies against known vulnerabilities (`dotnet list package --vulnerable`).
