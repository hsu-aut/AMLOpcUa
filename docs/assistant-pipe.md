# Bound values for an assistant: the pipe

How the [AML MCP server](https://github.com/hsu-aut/AMLMcp) asks the plugin for the bound
values of a document. Both sides implement this page; the golden values below are pinned by
tests on both sides (`BoundValueQueryTests` here, `BoundValuesTests` in AMLMcp).

## The pipe

A Windows named pipe, open only to the user who runs the editor (`PipeOptions.CurrentUserOnly`).
Its name is

    AMLOpcUa.BoundValues.<16 hex digits>

where the digits are the first 16 of the SHA-256 (lower case hex) of the UTF-8 bytes of the
document's full path, with `/` turned into `\`, no `\` at the end, in upper case.

| Path | Pipe |
|---|---|
| `C:\Models\Plant.aml` | `AMLOpcUa.BoundValues.00a18e28d8a231f4` |

The plugin creates the pipe itself (`FirstPipeInstance`): a pipe of that name that exists already,
made by another program or by a second editor with the same file, is not joined, and the plugin
logs it. The plugin opens the pipe while the editor shows a document that has a file, the setting
**Let assistants read bound values** is on, and the plugin is not closed. It moves the pipe
when the document is saved under another name. No pipe means no editor answers for that file.
A pipe that closes while it is reached is the same as none.

## Question and answer

The client connects, writes one line of JSON (UTF-8, `\n` at the end, at most 64 KB), and reads
one line back. Then both close. One question per connection; several connections are answered side
by side. The plugin waits 5 s for the question and answers within 8 s: a server not done by then
is named in `problems` ("... did not answer in time.") and the rest is answered. A client should
wait about 10 s.

Question:

```json
{"version":1,"element":{"id":"a1","path":"Plant/ST10"},"limit":200}
```

`element` is optional: without it, every bound value of the document. The plugin looks for the
ID first, then for the path (instance hierarchy, then elements, separated by `/`); a path of one
part is the instance hierarchy of that name. An element outside the instance hierarchies (in a
class library) is refused with `element`. `limit` is
optional, 200 by default, at most 1000.

Answer:

```json
{"version":1,"refused":null,"readAt":"2026-11-28T10:42:07+01:00",
 "servers":[{"name":"AMLOpcUa ST10","url":"opc.tcp://localhost:4840"}],
 "values":[{"id":"id1","path":"Plant/ST10/Speed","attribute":"Value","server":"AMLOpcUa ST10",
            "node":"nsu=http://hsu-hh.de/UA/MPS500/;i=1074","value":"1183","unit":"rpm","status":"Good"}],
 "notRead":2,"problems":["Gone: no such node"],"truncated":false}
```

(on one line). `refused` is null when values were read, else one of

| `refused` | Meaning |
|---|---|
| `off` | The setting is off (the pipe closes with it; this is only seen in between) |
| `not connected` | No server is connected |
| `busy` | A command of the plugin is running; ask again shortly |
| `element` | The element asked for is not in the document the editor shows |
| `error` | The question was not understood |

`value` is null when the server did not give one; `status` is the server's status code
(`Good`, `BadNodeIdUnknown`, ...). `notRead` counts the bindings in reach that have no row: bound
to no server connected, or not resolvable (named in `problems`). `truncated` says that rows past
`limit` were left out. Values come in the order of the document's tree; their text is the one AML
stores (invariant culture, arrays separated by spaces).

The answer comes from the document as the editor holds it, which may differ from the saved file.
