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

Window-targeting commands accept **`hwnd`** (a non-zero window handle as a JSON
number) or **`pid`** (a positive int). `pid` resolves to the process's best
window: the canvas-tracked one with the highest Z-order, else its first
manageable window. Unresolvable targets answer `not_found`; malformed handles
answer `bad_request`. Commands marked *tracked-only* answer `not_found` for
pinned, minimized or untracked windows.

| Command | Args | Status | Result |
|---|---|---|---|
| `ping` | — | implemented | `{"ok":true}` — answered even while the UI is busy |
| `state` | — | implemented | `data`: `camX`, `camY`, `zoom`, `windows` (count) |
| `pan` | `dx`, `dy` (ints, screen px) | implemented | moves the canvas and lands the real windows once |
| `bookmark.get` | `slot` | implemented | `data`: `name`, `x`, `y`, `zoom`; or `not_found` |
| `bookmark.set` | `slot`, optional `name`/`x`/`y`/`zoom` | implemented | saves the bookmark; omitted coordinates default to the **current camera**, omitted name to `Bookmark <slot>` |
| `bookmark.jump` | `slot` | implemented | moves the camera to the bookmark (`not_found` if missing) |
| `bookmark.move` | `slot`, optional `x`/`y`/`zoom` | implemented | relocates an **existing** bookmark, keeping its name; omitted coordinates default to the current camera; `not_found` when the bookmark does not exist |
| `focus` | optional `hwnd`/`pid` | implemented | brings the window to the foreground; a target is required (`bad_request` without one) |
| `move` | `hwnd`/`pid` (required), optional `x`, `y` (world coords) | implemented | tracked-only; relocates the window — omitted coordinates keep the current value |
| `resize` | `hwnd`/`pid` (required), optional `w`, `h` | implemented | tracked-only; sizes are clamped to the canvas minimum (200×100); omitted dimensions keep the current value |
| `fit` | optional `hwnd`/`pid` | implemented | the Alt+M toggle aimed at a window: snaps it to its monitor's working area; repeating the command restores the prior rectangle. Without a target: the front-most tracked window |
| `fill` | optional `hwnd`/`pid` | implemented | the Shift+Alt+middle-click toggle: stretches the window into the largest free rect on its monitor (or teleports it beside the nearest neighbour); repeating restores. Without a target: the front-most tracked window |
| `fullscreen` | optional `hwnd`/`pid` | **retired** | alias of `fit` — the pseudo-fullscreen feature was removed from the app; the command stays on the wire for old scripts and behaves exactly like `fit` |
| `nudge` | `direction` (`left`/`right`/`up`/`down`, case-insensitive), optional `hwnd`/`pid` | implemented | tracked-only; shifts the window 40 screen pixels; without a target the front-most tracked window is nudged (like the hotkey) |
| `zoom` | `level` (double) | implemented | absolute zoom clamped to 0.05–1.0, anchored so the viewport centre stays fixed; a level within the zoom epsilon of the current one is a no-op |
| `camera.set` | `x`, `y`, optional `zoom` | implemented | snaps the camera; `zoom` defaults to the current level; `x`/`y` are required (`bad_request` without them) |
| `rules.reload` | — | implemented | re-reads `window_rules.json` through the live hook — no app restart; with the automation service wired it re-reads `automation_rules.json` too (step 23) |
| `suspend` | — | implemented | suspends the **front-most tracked window**: snapshot PNG, `session.json` entry, polite `WM_CLOSE`; `not_found` when no tracked window is in the foreground |
| `restore` | optional `pid` (int) | implemented | relaunches the suspended exe(s) and re-keys the entry to the new process; `data`: `restored` (count launched). With `pid`: `not_found` when no entry carries it; an entry whose exe is gone is dropped. Without `pid`: every entry |
| `portal.add` | `pid` (int, required) | implemented | opens a live DWM PiP portal for that process's window — the canvas-tracked one with the highest Z-order, else its first manageable window. Idempotent: a portal already mirroring the chosen window answers `ok`. `bad_request` for a missing/non-positive/non-int `pid`; `not_found` when the process has no usable window |
| `portal.remove` | optional `pid` (int) | implemented | removes every portal mirroring that process; without `pid`, all portals. `data`: `removed` (count actually removed). `not_found` when nothing was removed; `bad_request` for a malformed `pid` |
| `screenshot` | optional `hwnd`/`pid` | implemented | captures the window's pixels (PNG) into the snapshots directory (`%APPDATA%\CanvasWindowComposer\snapshots\`); `data`: `path`. `not_found` when the target does not resolve or the capture is refused (minimized, protected or cloaked window) |
| `eco.status` | — | implemented | EcoQoS state; `data`: `enabled`, `delaySec`, `lowerPriority`, `throttled` (array of process ids currently throttled) |
| `eco.toggle` | — | implemented | flips `EnableEcoQos` (same path as the tray/launcher toggle) and re-applies the service; `data`: `enabled` (the new value) |
| `scene.save` | `name` (string, required) | implemented | captures the current camera + every tracked window rect into `scenes.json`; a scene with the same (case-folded) name is overwritten; `bad_request` for a missing/blank/non-string `name` |
| `scene.load` | `name` (string, required) | implemented | replays a scene: launch list, soft-suspend list, window rects, camera; `not_found` when no scene carries the name |
| `scene.list` | — | implemented | `data`: array of `{ name, cameraX, cameraY, zoom, windows, launch, suspend }` summary rows |
| `scene.delete` | `name` (string, required) | implemented | removes a scene from `scenes.json`; `not_found` on a miss |

Every command above answers `not_implemented` when the running build does not
carry its wiring (e.g. an `EnableIpc=false` restart never reaches the server at
all). The `scene.*` commands arrived with roadmap step 22; window shade (roadmap
step 21) shipped without IPC commands of its own — there is no `shade.*` in
this protocol revision.

## Examples

### cmd.exe

Double quotes inside the argument must be escaped with backslashes:

```bat
CanvasDesktop.exe --msg ping
CanvasDesktop.exe --msg state
CanvasDesktop.exe --msg pan "{\"dx\":100,\"dy\":0}"
CanvasDesktop.exe --msg bookmark.set "{\"slot\":1,\"name\":\"Docs\",\"x\":800,\"y\":600,\"zoom\":1}"
CanvasDesktop.exe --msg bookmark.jump "{\"slot\":1}"
CanvasDesktop.exe --msg bookmark.move "{\"slot\":1,\"x\":1200,\"y\":800}"
CanvasDesktop.exe --msg focus "{\"pid\":1234}"
CanvasDesktop.exe --msg move "{\"hwnd\":131284,\"x\":800,\"y\":600}"
CanvasDesktop.exe --msg resize "{\"pid\":1234,\"w\":1280,\"h\":720}"
CanvasDesktop.exe --msg fit "{\"pid\":1234}"
CanvasDesktop.exe --msg fill
CanvasDesktop.exe --msg nudge "{\"direction\":\"right\"}"
CanvasDesktop.exe --msg zoom "{\"level\":0.5}"
CanvasDesktop.exe --msg camera.set "{\"x\":800,\"y\":600,\"zoom\":1}"
CanvasDesktop.exe --msg rules.reload
CanvasDesktop.exe --msg screenshot "{\"pid\":1234}"
CanvasDesktop.exe --msg suspend
CanvasDesktop.exe --msg restore "{\"pid\":1234}"
CanvasDesktop.exe --msg portal.add "{\"pid\":1234}"
CanvasDesktop.exe --msg portal.remove "{\"pid\":1234}"
CanvasDesktop.exe --msg eco.status
CanvasDesktop.exe --msg eco.toggle
CanvasDesktop.exe --msg scene.save "{\"name\":\"Work\"}"
CanvasDesktop.exe --msg scene.load "{\"name\":\"Work\"}"
CanvasDesktop.exe --msg scene.list
CanvasDesktop.exe --msg scene.delete "{\"name\":\"Work\"}"
echo %ERRORLEVEL%
```

### PowerShell

Windows PowerShell 5.1 mangles bare inner double quotes when calling native
executables — keep the backslash escapes inside single quotes:

```powershell
.\CanvasDesktop.exe --msg ping
.\CanvasDesktop.exe --msg pan '{\"dx\":100,\"dy\":0}'
.\CanvasDesktop.exe --msg bookmark.jump '{\"slot\":1}'
.\CanvasDesktop.exe --msg screenshot '{\"pid\":1234}'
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
- `focus` calls `SetForegroundWindow`, so Windows may refuse it (or flash the
  taskbar) depending on the foreground lock — the command still answers `ok`
  once the target resolved.
- `move`/`resize`/`nudge` land the change on the real window immediately, the
  same way the in-app gestures do; reconcile is suspended for the duration, so
  a window the user drags at the same moment is not fought over.
- `fit`/`fill` share their toggle state with the Alt+M and Shift+Alt+MMB
  gestures: pressing the gesture after the command (or vice versa) restores
  the same saved rectangle.
- `scene.load` never closes a window unless the scene's explicit suspend list
  names its process (the list is the flag): launch misses are logged and
  skipped, and saved rects whose window no longer exists are skipped calmly.
  Scenes live in their own `scenes.json` — `window_positions.json` and
  `session.json` are untouched.
- Everything the CLI can send is also testable headlessly: see
  `Tests\IpcServerTests.cs` (pipe end-to-end), `Tests\MsgClientTests.cs`
  (CLI runs) and `Tests\IpcProtocolTests.cs` (pure protocol).