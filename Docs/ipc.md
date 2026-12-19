# IPC — named pipe protocol and `--msg` CLI

Canvas Desktop listens on a local named pipe (`\\.\pipe\CanvasDesktop`,
current-user only) while it runs, so external tools — batch scripts, AutoHotkey,
window managers — can command the canvas programmatically.

- Gate: `EnableIpc=true` in `%APPDATA%\CanvasWindowComposer\config.ini` (default
  on). Changing it needs an app restart; the server is created at startup only.
- Transport: NDJSON. One request per line, exactly one response per request.
  A connection may carry several requests in a row until the client closes it.
- Only one client is served at a time (`maxNumberOfServerInstances=1`); a
  second concurrent client waits for the pipe and times out (CLI exit code 2).

## CLI client mode

```
CanvasDesktop.exe --msg <command> [jsonArgs]
```

`--msg` must be the first argument. It runs **before** the UI/mutex/tray setup:
the client never opens a window and never competes with the running instance.

| Exit code | Meaning |
|---|---|
| `0` | The server answered with `"ok":true` |
| `1` | The server answered with `"ok":false` (the error JSON is on stdout) |
| `2` | Connection or argument error (nothing to print; the reason is on stderr) |

`jsonArgs` is optional and must be a JSON **object**. The command string itself
is passed through untouched — an unknown command gets the server's
`unknown_command` answer (exit 1), malformed `jsonArgs` never leaves the client
(exit 2).

## Wire format

Request:

```json
{"command":"pan","args":{"dx":100,"dy":0}}
```

Response — success:

```json
{"ok":true,"data":{ ... }}
```

Response — failure (`data` omitted):

```json
{"ok":false,"error":"bad_request"}
```

Error codes:

| `error` | When |
|---|---|
| `bad_request` | Malformed line, missing/non-string `command`, non-object `args`, invalid command arguments |
| `unknown_command` | The command is not in the table below |
| `not_implemented` | The command is valid protocol but has no wiring yet |
| `not_found` | A referenced bookmark does not exist |
| `ui_unavailable` | The UI thread did not answer within 2 s (busy, hung, or shutting down) |
| `internal_error` | A command handler failed despite validation |
| `serialization_failed` | The response payload could not be serialized |

Request property names (`command`, `args`, and arg names like `dx`) are
matched case-insensitively; **command values are exact, lowercase**.

## Commands

Bookmark `slot` is an integer from 1 to 9. Coordinates are canvas world
coordinates, the same space as `window_positions.json` — bookmarks are stored
in that same file; there is no separate `bookmarks.json`.

| Command | Args | Status | Result |
|---|---|---|---|
| `ping` | — | implemented | `{"ok":true}` — answered even while the UI is busy |
| `state` | — | implemented | `data`: `camX`, `camY`, `zoom`, `windows` (count) |
| `pan` | `dx`, `dy` (ints, screen px) | implemented | moves the canvas and lands the real windows once |
| `bookmark.get` | `slot` | implemented | `data`: `name`, `x`, `y`, `zoom`; or `not_found` |
| `bookmark.set` | `slot`, optional `name`/`x`/`y`/`zoom` | implemented | saves the bookmark; omitted coordinates default to the **current camera**, omitted name to `Bookmark <slot>` |
| `bookmark.jump` | `slot` | implemented | moves the camera to the bookmark (`not_found` if missing) |
| `focus` | — | `not_implemented` | planned |
| `move` | — | `not_implemented` | planned |
| `resize` | — | `not_implemented` | planned |
| `fit` | — | `not_implemented` | planned |
| `fill` | — | `not_implemented` | planned |
| `fullscreen` | — | `not_implemented` | planned |
| `nudge` | — | `not_implemented` | planned |
| `zoom` | — | `not_implemented` | planned |
| `camera.set` | — | `not_implemented` | planned |
| `bookmark.move` | — | `not_implemented` | planned |
| `rules.reload` | — | `not_implemented` | planned |
| `suspend` | — | implemented | suspends the **front-most tracked window**: snapshot PNG, `session.json` entry, polite `WM_CLOSE`; `not_found` when no tracked window is in the foreground |
| `restore` | optional `pid` (int) | implemented | relaunches the suspended exe(s) and re-keys the entry to the new process; `data`: `restored` (count launched). With `pid`: `not_found` when no entry carries it; an entry whose exe is gone is dropped. Without `pid`: every entry |
| `portal.add` | `pid` (int, required) | implemented | opens a live DWM PiP portal for that process's window — the canvas-tracked one with the highest Z-order, else its first manageable window. Idempotent: a portal already mirroring the chosen window answers `ok`. `bad_request` for a missing/non-positive/non-int `pid`; `not_found` when the process has no usable window |
| `portal.remove` | optional `pid` (int) | implemented | removes every portal mirroring that process; without `pid`, all portals. `data`: `removed` (count actually removed). `not_found` when nothing was removed; `bad_request` for a malformed `pid` |
| `screenshot` | — | `not_implemented` | planned |

## Examples

### cmd.exe

Double quotes inside the argument must be escaped with backslashes:

```bat
CanvasDesktop.exe --msg ping
CanvasDesktop.exe --msg state
CanvasDesktop.exe --msg pan "{\"dx\":100,\"dy\":0}"
CanvasDesktop.exe --msg bookmark.set "{\"slot\":1,\"name\":\"Docs\",\"x\":800,\"y\":600,\"zoom\":1}"
CanvasDesktop.exe --msg bookmark.jump "{\"slot\":1}"
CanvasDesktop.exe --msg suspend
CanvasDesktop.exe --msg restore "{\"pid\":1234}"
CanvasDesktop.exe --msg portal.add "{\"pid\":1234}"
CanvasDesktop.exe --msg portal.remove "{\"pid\":1234}"
echo %ERRORLEVEL%
```

### PowerShell

Windows PowerShell 5.1 mangles bare inner double quotes when calling native
executables — keep the backslash escapes inside single quotes:

```powershell
.\CanvasDesktop.exe --msg ping
.\CanvasDesktop.exe --msg pan '{\"dx\":100,\"dy\":0}'
.\CanvasDesktop.exe --msg bookmark.jump '{\"slot\":1}'
$LASTEXITCODE
```

PowerShell 7.3+ passes arguments verbatim, so plain single-quoted JSON works:

```powershell
.\CanvasDesktop.exe --msg pan '{"dx":100,"dy":0}'
```

### AutoHotkey v2

`WScript.Shell` gives the exit code and lets you read the JSON answer:

```ahk
shell := ComObject("WScript.Shell")
exe := "C:\Program Files\CanvasWindowComposer\CanvasDesktop.exe"

; Exit code only:
code := shell.Run(exe ' --msg ping', , 1)   ; 1 = wait, hidden window
MsgBox(code = 0 ? "pan ok" : "failed: " code)

; Read the response JSON:
exec := shell.Exec(exe ' --msg state')
out := exec.StdOut.ReadAll()                ; {"ok":true,"data":{...}}
```

For commands with arguments, AHK passes the whole command line through the C
runtime parser, so escape inner quotes the same way cmd.exe does:

```ahk
shell.Run(exe ' --msg pan {\"dx\":100,\"dy\":0}', , 1)
```

## Notes

- The pipe is `CurrentUserOnly`: another user's process (or an elevated
  process, depending on the integrity level) cannot connect.
- A `pan`/`bookmark.jump` command moves the camera like any other navigation;
  it does not fight an in-flight camera animation and does not resize windows.
- Everything the CLI can send is also testable headlessly: see
  `Tests\IpcServerTests.cs` (pipe end-to-end) and `Tests\IpcProtocolTests.cs`
  (pure protocol).