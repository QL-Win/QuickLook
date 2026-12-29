# QuickLook Interop Protocol, version 2

This document specifies how other applications (file managers, launchers, search tools) drive the QuickLook preview window on Windows. It is the source of truth for every official QuickLook SDK, and any language that can open a Windows named pipe can implement it directly; see the [examples](#appendix-examples) at the end.

The protocol and everything else under `sdk/` are licensed under [0BSD](../LICENSE), independently of the GPL license of QuickLook itself, so that applications under any license can implement or embed it.

## Contents

1. [Transport](#1-transport)
2. [Framing](#2-framing)
3. [Message kinds](#3-message-kinds)
4. [Handshake](#4-handshake)
5. [Operations](#5-operations)
6. [Events](#6-events)
7. [Preview ownership](#7-preview-ownership)
8. [Keyboard handling](#8-keyboard-handling)
9. [Errors](#9-errors)
10. [Compatibility with the v1 pipe](#10-compatibility-with-the-v1-pipe)
11. [Discovering and launching QuickLook](#11-discovering-and-launching-quicklook)
12. [Client guidelines](#12-client-guidelines)
13. [Security](#13-security)
14. [Reserved for future versions](#14-reserved-for-future-versions)

## 1. Transport

| Property | Value |
| --- | --- |
| Pipe name | `\\.\pipe\QuickLook.App.Pipe.v2.<SID>` |
| `<SID>` | String SID of the current user, for example `S-1-5-21-1004336348-1177238915-682003330-1001` |
| Direction | Duplex |
| Mode | Byte stream |
| Connections | Up to 64 concurrent clients |
| Access | Current user only |

Obtaining the SID:

- C#: `WindowsIdentity.GetCurrent().User.Value`
- Win32: `OpenProcessToken` + `GetTokenInformation(TokenUser)` + `ConvertSidToStringSidW`
- Anything else: the second column of `whoami /user /fo csv /nh`

Opening the pipe with `CreateFileW` (or the language's file API):

- `ERROR_FILE_NOT_FOUND`: QuickLook is not running, or it is older than protocol 2. Try the [v1 pipe](#10-compatibility-with-the-v1-pipe).
- `ERROR_PIPE_BUSY`: QuickLook is between two connections. Call `WaitNamedPipeW` with a timeout and retry.

## 2. Framing

- A message is one JSON object, encoded as UTF-8 without BOM, followed by a line feed (`\n`).
- A carriage return before the line feed is ignored, and so are empty lines.
- Compact JSON serialization never contains a raw line feed, because line feeds inside strings are escaped as `\n`. Do not pretty-print.
- The maximum message size is 1 MiB. QuickLook answers a larger message with `invalid_request` and closes the connection.
- Both sides must ignore fields they do not know. New fields can appear in any future release.

## 3. Message kinds

**Request**, client to QuickLook:

```json
{"id": 7, "op": "preview.toggle", "path": "C:\\Photos\\cat.jpg"}
```

- `op` names the operation. Parameters are top-level fields next to it.
- `id` is an integer or a string chosen by the client. It is copied into the response.
- If `id` is omitted, the request is a notification. QuickLook executes it but sends no response, not even an error.

**Response**, QuickLook to client:

```json
{"id": 7, "ok": true, "result": "opened"}
{"id": 7, "ok": false, "error": {"code": "not_found", "message": "Path does not exist"}}
```

- Requests on one connection are executed in the order they were sent, and their responses are sent in the same order.
- If a message cannot be parsed, the response has `"id": null`.

**Event**, QuickLook to client, only after the client [asked for events](#4-handshake):

```json
{"event": "preview.closed", "reason": "replaced"}
```

Events carry no `id` and can arrive at any time, including between a request and its response.

## 4. Handshake

`hello` should be the first message on a connection and may be sent at most once. A connection that never sends `hello` still works with the default settings below. This allows one-off notifications from shell scripts.

| Field | Type | Default | Meaning |
| --- | --- | --- | --- |
| `protocol` | integer | required | Protocol version the client implements. Send `2`. |
| `client` | object | | `{"name": "...", "version": "..."}`. Informational, used in QuickLook's logs. |
| `keyboard` | string | `"quicklook"` | `"host"` makes QuickLook ignore its own hotkeys in the client's windows. See [§8](#8-keyboard-handling). |
| `events` | boolean | `false` | Receive [events](#6-events) on this connection. |

```json
{"id": 1, "op": "hello", "protocol": 2, "client": {"name": "MyFM", "version": "1.0"}, "keyboard": "host", "events": true}
{"id": 1, "ok": true, "protocol": 2, "server": {"name": "QuickLook", "version": "4.6.0", "pid": 5120}, "capabilities": ["preview", "state", "events", "keyboard.host"]}
```

- `protocol` in the response is the version QuickLook speaks. Any change that breaks compatibility gets a new pipe name, so on this pipe it is always 2.
- `capabilities` lists optional features. Additive features in later releases only add strings here, so check for a capability before relying on a newer feature.

## 5. Operations

| `op` | Parameters | `result` |
| --- | --- | --- |
| `ping` | | `"pong"` |
| `preview.toggle` | `path`, `topmost`, `pin` | `"opened"`, `"closed"` |
| `preview.open` | `path`, `topmost`, `pin` | `"opened"`, `"unchanged"`, `"superseded"` |
| `preview.switch` | `path` | `"opened"`, `"unchanged"`, `"ignored"`, `"superseded"` |
| `preview.close` | | `"closed"`, `"ignored"` |
| `preview.reload` | | `"done"`, `"ignored"` |
| `preview.fullscreen` | | `"done"`, `"ignored"` |
| `preview.pin` | | `"done"`, `"ignored"` |
| `state.get` | | see below |

**`path`** must be one of:

- An absolute path to an existing file or directory, either with a drive letter (`C:\...`) or UNC (`\\server\share\...`). The `\\?\` prefix and forward slashes are accepted, and QuickLook normalizes the path before using it.
- A shell namespace path starting with `::`, for example `::{645FF040-5081-101B-9F08-00AA002F954E}` for the Recycle Bin.

**`preview.toggle`** closes the preview if it is visible and showing `path`. Otherwise it behaves like `preview.open`. Bind it to the Space key.

**`preview.open`** shows `path`, opening the window if needed. If the window is already showing `path`, the result is `"unchanged"`.

**`preview.switch`** behaves like `preview.open`, but only while the preview is visible. Otherwise the result is `"ignored"`. Send it whenever the selection changes; the host does not need to track whether a preview is open.

**`"superseded"`**: while a `preview.open` or `preview.switch` is waiting to run, a later `preview.open`, `preview.switch` or `preview.toggle` on the same connection replaces it. The earlier request is skipped and answered with `"superseded"`. Holding an arrow key therefore loads only the file the user stops on.

**`topmost: true`** keeps the window above other windows. Omitting it or sending `false` leaves the user's setting unchanged.

**`pin: true`** opens the preview and immediately detaches the window, as if the user had clicked "prevent closing". A detached window stays open on its own: `toggle`, `switch` and `close` no longer affect it, and the next preview opens in a new window. **`preview.pin`** detaches the window that is currently open.

**`preview.close`** closes the preview window. It does not close detached windows.

**`preview.reload`** reloads the current file. **`preview.fullscreen`** switches fullscreen on or off.

**`state.get`**:

```json
{"id": 3, "ok": true, "visible": true, "path": "C:\\Photos\\cat.jpg", "owned": true}
```

| Field | Meaning |
| --- | --- |
| `visible` | Whether the preview window is open. Detached windows do not count. |
| `path` | File being previewed, or `null` when `visible` is `false` |
| `owned` | Whether this connection [owns](#7-preview-ownership) the preview |

## 6. Events

Events are sent only on connections that sent `"events": true`, and only to the connection that currently [owns](#7-preview-ownership) the preview.

**`preview.closed`**: this connection no longer owns the preview.

| `reason` | Meaning |
| --- | --- |
| `"closed"` | The window was closed, by the user, by Esc, by a `preview.close` from any client, or because it lost focus |
| `"replaced"` | Another source made the window show a different file: Explorer, the desktop, another client or the v1 pipe |
| `"detached"` | The window was detached ("prevent closing" or `pin`). It stays open but is no longer controlled. |

## 7. Preview ownership

A connection becomes the owner when one of its `preview.toggle`, `preview.open` or `preview.switch` requests results in `"opened"` or `"unchanged"`. Ownership ends with exactly one `preview.closed` event. It also ends, without an event, when the owner disconnects.

While a preview is open, QuickLook follows the selection of Explorer, the desktop and the other file managers it supports natively whenever one of them is in the foreground. If the user switches from your application to Explorer, the preview can therefore change to Explorer's selection, and you receive `preview.closed` with reason `"replaced"`.

## 8. Keyboard handling

QuickLook's global keyboard hook reacts to Space, Enter, the arrow keys, Esc, F5 and F11 only when the foreground window belongs to a file manager it supports natively. These include Explorer, the desktop, file dialogs, Everything, Directory Opus, Multi Commander, Internet Download Manager, Mister Download Manager, File Pilot and DeskBox. In every other application the keys go to the application unchanged. The host handles them and sends the corresponding requests.

| Key in the host | Request |
| --- | --- |
| Space | `preview.toggle` with the focused item |
| Selection changed | `preview.switch` with the focused item |
| Esc | `preview.close` |

If your application is one of the natively supported file managers, both QuickLook and your own integration would react to the same key press, so one press of Space would open and immediately close the preview. Send `"keyboard": "host"` in `hello` to prevent this. While any window of your process is in the foreground, QuickLook then ignores its hotkeys and stops reading the selection from that window.

- "Your process" is the process on the other end of the pipe, as reported by `GetNamedPipeClientProcessId`. QuickLook does not trust a process ID sent by the client.
- The setting lasts until the connection closes, so keep the connection open for as long as the host runs.
- Do not send `"keyboard": "host"` from code running inside `explorer.exe`, such as a shell extension. It would turn off QuickLook's Explorer integration for as long as the connection is open.

## 9. Errors

| `code` | Meaning |
| --- | --- |
| `invalid_request` | The message is not a JSON object, `op` is missing, `hello` was sent twice, or the message is too large |
| `unknown_op` | QuickLook does not implement this `op` |
| `invalid_arg` | A parameter is missing, has the wrong type, or is not allowed, for example a relative path |
| `not_found` | The path does not exist |
| `filtered` | The file type is excluded by the extension filter in the user's QuickLook settings |
| `internal` | Unexpected failure inside QuickLook |

`message` is English text for logs. Do not parse it.

SDKs should report the following client-side conditions with these names as well, so that all languages agree:

| Name | Meaning |
| --- | --- |
| `not_running` | Neither the v2 nor the v1 pipe exists |
| `busy` | The pipe stayed busy for the whole timeout |
| `timeout` | No response arrived in time |
| `disconnected` | QuickLook closed the connection, for example because it exited |
| `unsupported` | The operation needs a capability QuickLook does not have, including everything except the operations in §10 when using the v1 pipe |
| `not_installed` | Launching was requested but no usable `ExePath` was found ([§11](#11-discovering-and-launching-quicklook)) |

When QuickLook is not running, SDKs report `preview.switch`, `preview.close`, `preview.reload`, `preview.fullscreen` and `preview.pin` as `ignored` instead of `not_running`, because no preview can be open. Hosts can then send `preview.switch` on every selection change without handling errors.

## 10. Compatibility with the v1 pipe

Every QuickLook release, including those that implement protocol 2, also listens on the v1 pipe `\\.\pipe\QuickLook.App.Pipe.<SID>`. Its name has no `.v2`. The v1 pipe will remain available.

The v1 pipe is one-way and serves one client at a time. For each command, connect, write one UTF-8 line `<message>|<path>|<options>` followed by a line feed, and close the connection. Wait with `WaitNamedPipeW` if the pipe is busy.

When the v2 pipe does not exist but the v1 pipe does, an SDK should fall back as follows:

| v2 request | v1 line |
| --- | --- |
| `preview.toggle` | `QuickLook.App.PipeMessages.Toggle\|<path>\|` |
| `preview.toggle` or `preview.open` with `topmost` or `pin` | `QuickLook.App.PipeMessages.Toggle\|<path>\|/top,/pin`, listing only the options that are set |
| `preview.open` | `QuickLook.App.PipeMessages.Invoke\|<path>\|` |
| `preview.switch` | `QuickLook.App.PipeMessages.Switch\|<path>\|` |
| `preview.close` | `QuickLook.App.PipeMessages.Close\|\|` |
| `preview.reload` | `QuickLook.App.PipeMessages.Reload\|\|` |
| `preview.fullscreen` | `QuickLook.App.PipeMessages.Fullscreen\|\|` |
| `preview.pin` | `QuickLook.App.PipeMessages.Forget\|\|` |

Notes on the fallback:

- In v1, `Toggle` with options always opens and never closes, so `preview.toggle` with `topmost` or `pin` behaves like `preview.open`.
- v1 has no responses, errors, events or state. An SDK should report fallback requests as sent, with no result, and return `unsupported` for `state.get` and for events.
- Never send `QuickLook.App.PipeMessages.Quit`, which stops the v1 listener, or `QuickLook.App.PipeMessages.RunAndClose`.
- Only open the v1 pipe to write a complete line. Versions before protocol 2 stop the v1 listener for good when a client connects and disconnects without writing one. To check whether the pipe exists, call `WaitNamedPipeW` with a short timeout: it reports `ERROR_FILE_NOT_FOUND` for a missing pipe without connecting to it.

## 11. Discovering and launching QuickLook

Installed and portable builds of QuickLook write the following values on every start:

`HKEY_CURRENT_USER\Software\QuickLook`

| Value | Type | Content |
| --- | --- | --- |
| `ExePath` | `REG_SZ` | Full path of the `QuickLook.exe` that started last |
| `Version` | `REG_SZ` | QuickLook version, for example `4.6.0` |
| `ProtocolVersion` | `REG_DWORD` | Highest interop protocol version that build supports (`2`) |

The Microsoft Store build does not write these values, because registry writes from packaged apps are not visible to other applications.

`ExePath` can be stale: the user may have uninstalled QuickLook or moved a portable copy. Check that the file exists before using it.

Starting QuickLook must be opt-in. An SDK must never start QuickLook unless the host asks for it. To start QuickLook and preview a file in one step, run:

```
"<ExePath>" "<path>" /autorun
```

`/autorun` suppresses the startup notification. If QuickLook is already running, the new process forwards the path to the running instance and exits. Afterwards, wait for the v2 pipe to appear (`WaitNamedPipeW`, up to about 5 seconds) before sending further requests. Do not start QuickLook without a path: if an instance is already running, the second one shows a "QuickLook is already running" message box.

## 12. Client guidelines

- Never block the UI thread on the pipe. Connect with a timeout of about 1 second and read on a background thread or with overlapped I/O.
- Open the pipe for overlapped I/O, or use separate reader and writer threads, so that events can be read while requests are written.
- Keep one connection open for the lifetime of the host. After a disconnect, for example when QuickLook restarts, reconnect on the next request and send `hello` again.
- Keep reading responses and, with events enabled, events. QuickLook closes connections that stop reading once more than 64 outgoing messages are queued.
- Requests may be pipelined, but QuickLook closes a connection that has more than 256 requests waiting to run.

## 13. Security

- The pipe's access control list admits only the user who runs QuickLook. Other users and other sessions cannot connect. Clients running in an AppContainer or at low integrity are not supported in protocol 2.
- The protocol can only preview. It cannot start programs or open files in other applications. The v1 `RunAndClose` command has no v2 equivalent.
- QuickLook validates every path before previewing it.

## 14. Reserved for future versions

The following names are reserved. They are not implemented in protocol 2 and will be announced through `capabilities`.

| Name | Purpose |
| --- | --- |
| `provider.register`, `selection.get` | QuickLook keeps handling the keyboard and asks the host for its selection, so the host does not have to handle keys. |
| `preview.navigate` event | Forward arrow keys pressed in a focused preview window to the owner. |
| `paths` and `index` on `preview.open` | Preview a list of files and navigate inside QuickLook. |
| `preview.query` | Ask whether a path can be previewed, and by which plugin. |
| `hwnd` in `hello` | Owner window, used to position the preview next to the host. |

## Appendix: examples

PowerShell:

```powershell
$sid  = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$pipe = [IO.Pipes.NamedPipeClientStream]::new('.', "QuickLook.App.Pipe.v2.$sid", 'InOut')
$pipe.Connect(1000)

$utf8   = [Text.UTF8Encoding]::new($false)
$writer = [IO.StreamWriter]::new($pipe, $utf8)
$writer.AutoFlush = $true
$writer.NewLine = "`n"
$reader = [IO.StreamReader]::new($pipe, $utf8)

$writer.WriteLine('{"id":1,"op":"hello","protocol":2,"client":{"name":"demo"}}')
$reader.ReadLine()
$writer.WriteLine('{"id":2,"op":"preview.toggle","path":"C:\\Windows\\win.ini"}')
$reader.ReadLine()

$pipe.Dispose()
```

Python, standard library only:

```python
import json
import subprocess

sid = subprocess.check_output(['whoami', '/user', '/fo', 'csv', '/nh'], text=True).strip().split(',')[1].strip('"')

with open(rf'\\.\pipe\QuickLook.App.Pipe.v2.{sid}', 'r+b', buffering=0) as pipe:
    def call(message):
        pipe.write((json.dumps(message) + '\n').encode('utf-8'))
        return json.loads(pipe.readline())

    print(call({'id': 1, 'op': 'hello', 'protocol': 2, 'client': {'name': 'demo'}}))
    print(call({'id': 2, 'op': 'preview.toggle', 'path': r'C:\Windows\win.ini'}))
```

Shell one-liner, a notification without `hello` and without a response:

```powershell
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$p = [IO.Pipes.NamedPipeClientStream]::new('.', "QuickLook.App.Pipe.v2.$sid", 'Out'); $p.Connect(1000)
$b = [Text.Encoding]::UTF8.GetBytes("{`"op`":`"preview.toggle`",`"path`":`"C:\\Windows\\win.ini`"}`n"); $p.Write($b, 0, $b.Length); $p.Dispose()
```
