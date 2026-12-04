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
| Pipe for assistants (AML MCP server) | **Settings ▾ › Let assistants read bound values**, off for a new installation (an earlier installation keeps what its settings hold), while a document with a file is open | named pipe, no TCP port | this computer, this Windows user only (`CurrentUserOnly`) | Programs of the same user; they can read the bound values of the open document, nothing else; each question is logged |

The two HTTP servers answer at most 64 connections at once, at most 16 from another computer and 48
from this one (a browser opens several); one more is answered "503, try again" with Retry-After. They
give each connection two seconds for its request and answer a failure with a plain "The answer
failed", in the plugin's language (the reason goes to the plugin's log). Their key keeps chance visitors out; it is not a password, and it travels
in clear text: in a network, use them only where everybody who can listen may read the values.

The graphical modeler runs in WebView2 from a virtual host name inside the editor; it opens no port.

## Connections the plugin and the tool make

| Where to | When | What travels |
|---|---|---|
| The OPC UA servers you connect (`opc.tcp://…`) | **Connect**, **Connect all**, `uaaml` commands with an endpoint | OPC UA, secured when **Secure** is ticked (default) or the server offers only that; a connection without security is asked for once; user and password only over a secured channel |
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
| `%LOCALAPPDATA%\AMLOpcUa\audit` | The write log: `writes-YYYY-MM.csv`, a row before and a row after each value written, method called and alarm acknowledged (time UTC, Windows user, OPC UA user, endpoint, server, security, node, value before and after, the server's answer). Never rolled away or deleted by the plugin or `uaaml` | The user, and whoever reviews changes to the plant. Not part of **Save diagnostics…**: it may hold plant data |
| `%PROGRAMDATA%\AMLOpcUa\policy.json` | The administrator lock (below) | Written by an administrator; users read it only |
| `%LOCALAPPDATA%\AMLOpcUa\logs` | The log: what was imported, connected, written and why something failed; endpoint URLs and node names, no passwords. Archives older than 30 days are deleted, at most ten kept | The user, and support when you give it to them (**Save diagnostics…** removes the user names from the settings it adds; the logs and folder paths still hold local paths with the Windows user name, and the names of documents and servers) |
| `%LOCALAPPDATA%\AMLOpcUa\…` (conversions, models, cloudlibrary, opcfoundation, server-nodesets, attachments, WebView2) | Caches, downloaded and applied models, the modeler's browser profile | The user |

The full list: [manual, Where the plugin keeps its files](manual.md#where-the-plugin-keeps-its-files).

## Defaults

| Setting | Default | Why |
|---|---|---|
| **Secure** when connecting | on, for each server; off only for a server you connected without security before | A server is reached over a signed and encrypted channel when it offers one; unticking it for one server never unticks it for others. It follows an address chosen (picked from the list, taken from **Find servers**, connected by **Connect all**), not one being typed; **Find servers** unticks it only for a server you connected without security before, never because of what the discovery server lists |
| A connection without security | asked for once per connection ("Connect without security?") | Nobody connects in clear text without seeing it |
| A server certificate this computer does not know | asked for, with its SHA-256 fingerprint; trusted, exactly that one is kept | Trust on first use; compare the fingerprint with the one the server's administrator gives |
| Practice plant, document server, live page, AAS server | on this computer only | Nothing reaches the network unless you tick it |
| **Receive events after connecting** | on | Alarms of the plant are shown |
| **Let assistants read bound values** | off for a new installation | The pipe only answers programs of the same Windows user; switch it on where an assistant is used |
| Writing to the plant (**Write value**, **Call method**, **Write model values**, **Acknowledge**) | available after connecting, each confirmed; a value outside its EURange, InstrumentRange or the model's limit asked about a second time; **Write model values** asks once for all, stops at the first refusal and can be stopped between values; everything goes into the write log first | Writing changes a running plant: see below |
| The password box | emptied after a connection succeeded | The password does not stay on the screen |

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
- **Assistants.** **Let assistants read bound values** is off for a new installation; an installation
  updated from 0.5.3 keeps it on. Switch it off where no AML MCP server is used.
- **Serving to the network.** The live page and the AAS server send values in clear text; use them in
  a network where that is allowed, or keep them on this computer.
- **Administrator lock.** `%ProgramData%\AMLOpcUa\policy.json` switches commands off for every
  user of the computer, for the plugin and `uaaml` alike:

  ```json
  { "allowWrite": false, "allowCall": false, "allowAcknowledge": false,
    "allowInsecure": false, "allowNetworkServe": false }
  ```

  `allowWrite` locks **Write value…** and **Write model values**, `allowCall` **Call method…**,
  `allowAcknowledge` **Acknowledge…**, `allowInsecure` connections without security (in the plugin
  **Secure** stays ticked for every server, one on this computer too, so a server without secured
  endpoints is not connected; `uaaml --insecure` and the library still reach this computer without
  security: whatever listens on `localhost`, `127.0.0.1` or `::1` is trusted, a gateway, tunnel or
  port forward on this computer included, which may carry the traffic on unsecured), `allowNetworkServe` serving to the network (document server, NodeSet server, live
  page, AAS server). A key left out is allowed; no file, everything is. The plugin reads the file
  when the editor starts, `uaaml` at each run, and the log names what it locks. Locked commands are
  greyed with "Locked by your administrator (policy.json)"; the client library refuses a locked
  write, call or acknowledgement itself, and the servers refuse to listen on the network, so no path
  around the greyed commands gets through. Comments and a trailing comma are allowed. **A file that
  cannot be read** (no JSON, no access) **locks all five**, and the log says why: whoever put the file
  there wanted restrictions, and a typing error must not open them silently. A key that is neither
  `true` nor `false` locks its action; an unknown key (`allowWrites`) locks all five as well. What
  is wrong with the file is shown on the greyed commands and in the status line, not only in the
  log. A file that cannot be opened counts as unreadable, not as absent; only a file that is not
  there is no policy. Code using the library can add locks to the machine's policy, never loosen
  it. Give users read access to the file only. The lock is a guard rail for this product, not a
  security boundary: another OPC UA client on the same computer ignores it. The policy says what this computer may do; what a user may
  change on the plant stays with the plant's user rights.
- **Write log.** Each value written, method called and alarm acknowledged leaves a row before it is
  sent and a row with the server's answer in `%LOCALAPPDATA%\AMLOpcUa\audit\writes-YYYY-MM.csv`
  (time UTC, Windows user, OPC UA user, endpoint, ServerUri, security mode and policy, NodeId, display
  name, value before, value written, status). The row before is what a crash or a lost connection
  leaves; a write whose row before cannot be written is not sent. A write whose answer was lost (a
  timeout, a closed channel or connection) is logged as `Unknown (<code>): may have reached the
  plant`, and the plugin says so and reads the value back; one that never went out as `Not sent`.
  The two rows share an `Id` and one file; processes of a session take turns through a named mutex
  (`Local\AMLOpcUa.WriteAudit.<hash of the folder>`). The plugin and `uaaml` only append;
  they never roll the file away or delete it. A file held open by a spreadsheet is continued in
  `writes-YYYY-MM.2.csv`. The file lies in the user's profile and the user can delete it: where the
  record must be kept beyond the user's reach, collect it centrally (a logon, logoff or backup
  script). It is not part of **Save diagnostics…**, since it may hold plant data; hand it over
  yourself where support needs it.

## What the plugin guards against by itself

- XML is read without DTDs (NodeSets, documents, signal lists, external libraries, Descriptors).
- Archives (`.xlsx` signal lists, the root document of `.amlx` containers, UAFX Descriptors) that would unpack to far
  more than they hold are refused.
- External libraries a document references are opened as given, as the AutomationML Editor opens
  them, on a share (`\\server\AML\Libs`) too, and read without a DTD. An address that is no file
  (`http://…`) is not fetched.
- User and password are sent only over a secured channel; the CLI refuses `--user` with an
  unsecured endpoint, and `--user` together with `--accept`, which would trust any certificate the
  server shows. `--accept=<sha256>` trusts exactly the certificate with that fingerprint, for one run,
  and only where it is unknown or its issuer missing: expired, misnamed or of unknown revocation, it
  is still refused.
- Passwords are never stored, neither in the settings nor in the log.

## Third-party components

What the package ships and under which licenses: [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md).
CI checks the dependencies against known vulnerabilities (`dotnet list package --vulnerable`).
