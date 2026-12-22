# QuickLook SDK

Let your file manager, launcher or search tool open the [QuickLook](https://github.com/QL-Win/QuickLook) preview window. The SDKs implement the [QuickLook interop protocol 2](protocol/PROTOCOL.md) and fall back to the older pipe of QuickLook versions that predate it.

Everything under `sdk/` is licensed under [0BSD](LICENSE), independently of QuickLook itself.

| Language | Location | Form | Requirements |
| --- | --- | --- | --- |
| C | [`c/include/quicklook.h`](c/include/quicklook.h) | Single header; static library or `QuickLookSDK.dll` via CMake | C99, Windows Vista or later |
| C++ | [`cpp/include/quicklook.hpp`](cpp/include/quicklook.hpp) | Header-only wrapper of the C library | C++17 |
| C# | [`dotnet/QuickLook.Sdk`](dotnet/QuickLook.Sdk) | NuGet package `QuickLook.Sdk`, no dependencies, AOT compatible | .NET Standard 2.0 or .NET 8 |
| Rust | [`rust`](rust) | Crate `quicklook-win`, no dependencies | Rust 1.70 |
| Command line | [`quicklook-cli`](rust/src/cli.rs) | Standalone Windows executable built from the Rust crate | Rust 1.70 to build |

Other languages can load `QuickLookSDK.dll`, or talk to the pipe directly: it is line-delimited JSON over a named pipe, and the [protocol appendix](protocol/PROTOCOL.md#appendix-examples) has PowerShell and Python examples.

## Command line

Build from the repository root with `cargo build --release --manifest-path SDK/rust/Cargo.toml --bin quicklook-cli`. The executable is in `SDK/rust/target/release/` when using the default Cargo target directory.

```powershell
quicklook-cli.exe toggle "C:\Photos\cat.jpg" --launch
quicklook-cli.exe switch "C:\Photos\dog.jpg" --from "C:\Photos\cat.jpg"
quicklook-cli.exe state
quicklook-cli.exe close
```

Pass absolute paths as separate arguments. Each invocation creates its own connection and exits after receiving the result.

| Command | Effect |
| --- | --- |
| `toggle PATH [--launch [EXE]]` | Toggle the preview. Only `--launch` allows starting QuickLook. An optional absolute `QuickLook.exe` path overrides registry and common installation paths when starting it. |
| `open PATH` | Show the item even if it is already visible. |
| `switch PATH [--from PREVIOUS_PATH]` | Change an open preview. On protocol 2, `--from` checks the previous path first and returns `ignored` on mismatch. This check and the switch are separate requests. |
| `close`, `reload`, `fullscreen`, `pin` | Act on the current preview. |
| `state` | Print JSON with `visible`, `owned` and `path` on protocol 2. A new connection does not own an earlier invocation's preview. |

On success the exit code is 0. Commands other than `state` print one result word such as `opened`, `unchanged`, `closed`, `ignored`, or `launched`. A launch confirms process creation only. Protocol 1 reports `sent` and cannot check `--from` or provide state. Use a persistent SDK client if you need ownership and close events.

Errors go to stderr. Exit code 2 means invalid arguments, 3 means QuickLook is unavailable, and 1 covers other failures. Use `quicklook-cli --help` for syntax.

## Wiring it into a file manager

| In your application | Call |
| --- | --- |
| Space on the focused item | toggle |
| Selection changed | switch (ignored unless a preview is open) |
| Esc while a preview is open | close |

All SDKs behave the same way:

- QuickLook does not have to be running when you create a client. It connects on the first call and reconnects after QuickLook restarts.
- While QuickLook is not running, switch, close, reload, fullscreen and pin succeed with the result `ignored`, so you can send switch on every selection change without handling errors. Toggle and open report `not_running`.
- With a QuickLook version older than protocol 2, requests still work but report the result `sent`, and state and events are unavailable.
- Events (`connected`, `disconnected`, `preview closed`) arrive on an SDK thread. Post them to your UI thread.
- If QuickLook supports your file manager natively (Explorer, Everything, Directory Opus, Multi Commander, File Pilot, DeskBox), enable *keyboard host* so that QuickLook stops handling Space in your windows. Otherwise both would react to one key press. See [protocol section 8](protocol/PROTOCOL.md#8-keyboard-handling).
- Starting QuickLook is never automatic. Call launch only when the user asks for it.

## C

```c
#define QUICKLOOK_IMPLEMENTATION /* in exactly one source file */
#include "quicklook.h"

ql_client_options options = { sizeof options, "MyFileManager", "1.0", 0, 0 };
ql_client* client;
ql_result result;

ql_client_open(&options, &client);
ql_preview_toggle_w(client, L"C:\\Photos\\cat.jpg", 0, &result);               /* Space */
ql_preview_switch_w(client, L"C:\\Photos\\dog.jpg", QL_PREVIEW_NO_WAIT, NULL); /* selection changed */
ql_client_close(client);
```

Every call returns a `ql_status`; `ql_client_last_error` has QuickLook's message for the last error. Events go to a callback (`ql_set_event_callback`) or to a queue that you can wait for with `ql_event_handle` and read with `ql_poll_event`.

## C++

```cpp
#include <quicklook.hpp>

ql::ClientOptions options;
options.appName = "MyFileManager";
ql::Client client(options);

client.onEvent([](const ql::Event& event) { /* SDK thread: post to your UI thread */ });

if (auto result = client.toggle(L"C:\\Photos\\cat.jpg"); !result)
    log(ql::toString(result.status()), client.lastError());

ql::PreviewOptions noWait;
noWait.noWait = true;
client.switchTo(L"C:\\Photos\\dog.jpg", noWait);
```

## C#

```csharp
using QuickLook.Sdk;

using var quickLook = new QuickLookClient(new QuickLookClientOptions { AppName = "MyFileManager" });
quickLook.PreviewClosed += (_, e) => dispatcherQueue.TryEnqueue(UpdatePreviewButton);

await quickLook.ToggleAsync(@"C:\Photos\cat.jpg"); // Space
await quickLook.SwitchAsync(@"C:\Photos\dog.jpg"); // selection changed
```

Failures throw `QuickLookException`, whose `Error` property holds the shared error code.

## Rust

```rust
use quicklook_win::{Client, ClientOptions, Request};

let client = Client::new(ClientOptions::new("MyFileManager"));
client.toggle(r"C:\Photos\cat.jpg")?;                                  // Space
client.send(&Request::switch(r"C:\Photos\dog.jpg").no_wait())?;        // selection changed

for event in client.events() {
    // Receiver on any thread
}
```

On platforms other than Windows the crate compiles, and every call returns `ErrorKind::Unsupported`, so cross-platform file managers can depend on it unconditionally.

## Building and the smoke examples

Each SDK has a smoke example that runs the same scenario against a running QuickLook and prints the same lines, which makes the SDKs easy to compare.

| SDK | Build | Run |
| --- | --- | --- |
| C and C++ | `cmake -S sdk -B sdk/out -G Ninja` then `cmake --build sdk/out`, in a Visual Studio developer prompt | `sdk/out/quicklook_smoke_c.exe`, `sdk/out/quicklook_smoke_cpp.exe` |
| C# | `dotnet build sdk/dotnet/examples/Smoke` | `dotnet run --project sdk/dotnet/examples/Smoke` |
| Rust | `cargo build --manifest-path sdk/rust/Cargo.toml --examples` | `cargo run --manifest-path sdk/rust/Cargo.toml --example smoke` |

`cargo test` runs the Rust unit tests. `sdk/rust/examples/keyboard_host.rs` shows a keyboard host that registers as soon as QuickLook starts.
