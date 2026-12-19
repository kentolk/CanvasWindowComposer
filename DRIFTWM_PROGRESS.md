# DRIFTWM Progress Tracker

Branch: `feat/driftwm-parity` | Base commit: `ed41128` | Started: 2026-12-17

## Checklist
- [x] 0.2 — Architecture map + progress tracker (`chore(plan): add architecture map and driftwm progress tracker`)
- [x] 1.1 — Pure WindowRule/WindowRuleMatcher/WindowRulesStore + xUnit tests (`feat(rules): add pure WindowRule model, matcher, and JSON store`)
- [x] 1.2 — InputPassPolicy + hook pass-through (WH_MOUSE_LL/WH_KEYBOARD_LL), ReloadWindowRules(), IAppConfig.WindowPlacement + xUnit tests (`feat(input): enforce window rule pass_mouse and pass_keys`)
- [x] 1.3 — WindowPlacementSolver (placement='auto', 12px gap), WidgetMode/ExcludeFromNavigation metadata, IWindowApi.SetWindowOpacity (+GWl_EXSTYLE save/restore), rule application in DiscoverNewWindows, OverviewWindowList Fixed-widget handling, xUnit tests (`feat(rules): apply placement, pinned, widget, geometry, and opacity rules`)
- [x] 2.1 — WindowGestureController (pure) + Alt+LMB drag / Alt+RMB resize via WH_MOUSE_LL, WindowGestureCoordinator (SuspendReconcile, Esc/focus-loss/window-removed cancel, pass_mouse combos, Fixed/pinned/non-resizable gates), xUnit tests (`feat(gestures): add global Alt+LMB drag and Alt+RMB resize`) — COMMIT: 3901bbf
- [x] 2.2 — WindowLayoutActions (pure): ToggleFit (Alt+M, front-most tracked window → monitor working area, zoom 1:1, camera centred, toggle restores) + ToggleFillFreeSpace (Shift+Alt+MMB, largest free rect on the monitor, gap 12px, min 200x100, toggle restores); config flags DisableFitHotkey/DisableFillFreeSpace; MouseEventRingBuffer.FillFreeSpaceRequest; RawMouseInput Shift+Alt+MMB branch; IInputRouter/Win32InputRouter/FakeInputRouter events; CanvasNavigator consumer (metadata ctor param, SuspendReconcile + ApplyLayout); xUnit tests (`feat(layout): add FitWindow and FillFreeSpace toggle actions`) — COMMIT: 6154f9e
- [x] 2.3 — WindowLayoutActions extended (no separate controller): TogglePseudoFullscreen (Ctrl+Alt+F, front-most tracked window → FULL monitor Bounds incl. taskbar strip, world rect = camera-inverse projection so it covers the monitor at any zoom, camera untouched, single-window invariant, ignores Minimized/Pinned/Fixed-widget) with auto-exit on ANY canvas.CameraChanged (pan/zoom/jump) restoring the saved WorldRect + Commit; static NudgeWindow(canvas, hWnd, direction, stepPx=40) shifting stepPx/Zoom world px; MessageWindow ids 25 (Ctrl+Alt+F) + 26-29 (Shift+Ctrl+Alt+Arrows); IInputRouter/Win32InputRouter/FakeInputRouter events; CanvasNavigator consumer; xUnit tests (`feat(layout): add pseudo-fullscreen with auto-exit and nudge-window`) — COMMIT: f9dff4c
- [x] AD-HOC 2026-12-18 (user request batch): Alt+LMB live snap (WindowSnap: neighbour edges 5px gap, threshold 20px, screen-edge flush, top-edge poke maximizes to the working area; whole-rect shift, applied on every move AND on release); Alt+RMB edge-zone delta resize (grab the side, not the corner; delta from grab point, no jump to cursor); Alt+M retargeted to the OS-focused window (IWindowApi.GetForegroundWindow) with the camera/zoom never touched; Shift+Alt+MMB retargeted to ShrinkToMinimumSpace (400x300 in place, else teleport to the nearest neighbour-adjacent free spot at that neighbour's size); xUnit tests — COMMIT: f6529d1 (gestures) + 97654b9 (layout/hotkeys)
- [x] AD-HOC 2026-12-18 (batch 2, user request): cursor-driven top poke (#11), AltSnap percentage resize zones (#12), Alt+RMB resize snap (#14), all remaining 12px gaps → 5px — COMMIT: fd5d236; MMB stretch/teleport rework (#13) + workspace spread (#15) — COMMIT: a31ba44; position persistence (#16) + exit-to-monitors (#17, verified the existing Reset() solution instead of recreating) — COMMIT: d7669ea.

- [x] **3.1** — Bookmarks, anchors, Home toggle, and drag-along jump (`feat(nav): add bookmarks, anchors, Home toggle, and drag-along jump`) — COMMIT: 8eeb458
  - Extended the existing `WindowPositionStore` JSON persistence (backward-compatible with its original window-position dictionary): `Home` point `(X, Y, Zoom)` + previous-before-home toggle, `Bookmarks` dict (`"1"`..`"9"`), and `Anchors` list `(Id, Name, X, Y)`. No second persistence store.
  - Methods: `SaveBookmark`, `GetBookmark`, `RemoveBookmark`, `ToggleHome`, `ComputeMoveWindowToBookmark`; tolerate missing/malformed JSON without crashing.
  - Drag-along: if jumping to a bookmark/Home while dragging a window, shift the dragged window by the same camera delta.
  - Non-conflicting hotkeys preserve all existing Workspace bindings; exact bindings are recorded below.
  - Tests extend `WindowPositionStoreTests`, `WorkspaceManagerTests`, and `WindowGestureCoordinatorTests`.
  - Bindings: `Alt+1..9` jumps, `Alt+Shift+F1..F9` saves, `Alt+A` toggles Home. The save family avoids existing `Shift+Alt+1..5` Working Space teleport bindings.

- [x] **3.2** — Directional cone search across windows and anchors (`feat(nav): add directional cone search across windows and anchors`) — COMMIT: a32d91b
  - Extended the existing pure `CanvasNavigation`/`FindNeighbour` path with `NavTarget` and `FindNextInDirection`; no parallel `SpatialNavigation` implementation or duplicate key route.
  - Skip self, `Minimized`, `PinnedToScreen`, and `Widget` (`Fixed`/`Movable`).
  - Cone rule: vector from origin center to candidate center has `main > 0` and `|perp| <= main * 1.5` (fallback to half-plane `main > 0` when cone is empty); score = `main + perp * 2.0`.
  - Existing `Ctrl+Alt+Arrow` keys now use cone search; added `Ctrl+Alt+W/A/S/D` with the same directions. `OverviewManager` arrows and `Shift+Ctrl+Alt+Arrow` nudge remain untouched.
  - Tests added to `Tests\CanvasNavigationTests.cs` (4 directions, alignment, fallback half-plane, exclusions, anchors, empty result).
  - Bindings: `Ctrl+Alt+Left/Right/Up/Down` and `Ctrl+Alt+A/D/W/S` (left/right/up/down).

- [x] **3.3** — Hold-to-commit MRU switcher and minimal-scroll hook (`feat(nav): add hold-to-commit MRU switcher and minimal-scroll hook`) — COMMIT: 0435a29
  - Extended the existing `Canvas` Z-order/WindowRemoved tracking with MRU cycle operations; no parallel tracker. Candidates skip minimized, pinned, widgets, and navigation-excluded windows.
  - Optional `EnableMruSwitcher=false` config registers `Ctrl+Alt+Space`: hold to cycle every 100ms, release Space to activate. OS `Alt+Tab` is not intercepted or changed.
  - Removed automatic cluster-aware camera movement on focus. `FollowFocusedWindows` is now opt-in and defaults to false; when explicitly enabled it only brings fully off-screen windows into view.
  - Follow-up focus regression: seed the foreground at startup, retain the last tracked HWND across untracked shell flyouts, and ignore duplicate foreground events when Win+Space returns to the same app.
  - Tests added to `CanvasTests`, `AppConfigTests`, and `ForegroundCoordinatorTests`. Build succeeds; **572 passed**, 0 failed/skipped (baseline before Phase 3: 551).

#### Phase 4 — Snap Clusters

- [x] **4.1** — Pure `SnapCluster` solver with magnetic snap and guides (`feat(clusters): add pure SnapCluster solver with magnetic snap and guides`) — COMMIT: f533772
  - Zero Win32/WinForms; reuse existing `WindowSnap` constants/conventions where applicable and use **`gap = 5`** (NOT `12`).
  - `FindCluster(windows, rootHwnd, gap=5, epsilon=4)`: BFS where parallel edges are within `gap ± epsilon` and perpendicular overlap `> 0` (skip `Minimized`, `PinnedToScreen`, `Widget.Fixed`).
  - `ComputeSnap(movingRect, movingHwnds, neighbors, gap=5, snapThreshold=20)`: independent X/Y snap to neighbor edges+gap, aligned edges, and centers; returns snapped coords + `SnapGuide(bool IsVertical, double Position, double Start, double End)` list.
  - `ResizeClusterProportional(clusterRects, resizedHwnd, newW, newH, gap=5, minW, minH)`.
  - `FindNextSnapStop(windows, movingHwnd, direction, gap=5)`.
  - Tests: `Tests\SnapClusterTests.cs` (single, pair, L-shape, disjoint islands, epsilon, X/Y snap, proportional resize clamp, negative coords, snap stops).
  - Implemented as pure `Source\Core\SnapCluster.cs`; build succeeds; **583 passed**, 0 failed/skipped.

- [x] **4.2** — Integrate snap clusters into drag, resize, overview, and focus (`feat(clusters): integrate snap clusters into drag, resize, and focus`) — COMMIT: 125ecfc
  - Keep existing `Alt+LMB` live snap (`#11` top-edge poke), `Alt+RMB` percentage edge-zone delta resize (`#12`), resize snap (`#14`), and `Shift+Alt+MMB` (`#13`) intact.
  - Global `Alt+LMB`: holding Shift moves the connected cluster; ordinary single-window drag uses `SnapCluster.ComputeSnap` guides and retains `WindowSnap` top-poke/screen-edge behavior.
  - Global `Alt+RMB`: holding Shift applies proportional cluster resize while preserving the existing edge-zone controller and `WindowSnap` resize snapping.
  - `OverviewManager`: Shift-drag/Shift-resize connected windows; `C` toggles a cluster-only list rooted at the selected (or topmost) window. Existing overview arrows are unchanged.
  - Snap stops: `Ctrl+Shift+Arrow` moves the front-most window to the next adjacent stop with a 5px gap; distinct from `Ctrl+Alt+Arrow` navigation and `Shift+Ctrl+Alt+Arrow` nudge.
  - Cluster membership remains in gesture/navigation behavior, but focus no longer centers or minimally scrolls the camera based on cluster membership.
  - Integration tests cover cluster move, proportional resize, camera-jump drag-along, snap-stop, overview cluster filtering and list transforms. Build succeeds; **590 passed**, 0 failed/skipped.

- [x] **4.3** — Render snap guide lines and cluster highlight (`feat(overlay): render snap guide lines and cluster highlight`) — COMMIT: eafc2d6
  - Reuse the project's existing overlay renderer (D3D11 or GDI+ from `DRIFTWM_ARCHITECTURE.md` — do NOT add a second renderer).
  - Existing D3D11 `GridRenderer` renders active `SnapGuide` lines and cluster bounds from `Canvas` state; capped structured buffers are synchronized with the render thread, clear safely for null/empty state, and are released on disposal.
  - Shader compilation failures now surface compiler diagnostics instead of silently disabling the overlay.
  - Build succeeds; **591 passed**, 0 failed/skipped. Manual GPU/display validation remains listed below.

#### Phase 5 — Edge Pan

- [x] **5.1** — Pure `EdgePanController` with inter-monitor dwell delay (`feat(edgepan): add pure EdgePanController with inter-monitor dwell delay`) — COMMIT: 9d21c43
  - Config: `Enabled`, `EdgeThicknessPx=4`, `SpeedPxPerSec=900`, `InterMonitorDelayMs=200`.
  - `Tick(cursorX, cursorY, monitors, nowMs, isDraggingWindow)` returns `(int dx, int dy)` with sub-pixel accumulators; clamp `dt` to `50ms`.
  - Edges touching another monitor (seam) require dwelling `InterMonitorDelayMs` before panning and reset on leave.
  - Tests: `Tests\EdgePanControllerTests.cs` (outer edges, seams, corners, sub-pixel accumulator, huge `dt`, disabled state).
  - Dragging continues to pan with the cursor even when the optional cursor-pan mode is disabled; camera deltas use the same screen-space sign convention as `Canvas.Pan`.

- [x] **5.2** — Wire edge pan and drag-past-edge scrolling (`feat(edgepan): wire edge pan and drag-past-edge scrolling`) — COMMIT: 0337cc1
  - UI timer (~120 Hz) running ONLY when cursor-pan is enabled OR a window is being dragged.
  - Manage `SuspendReconcile` around active edge panning, pan `Canvas`, and reproject windows.
  - Ensure edge pan does NOT break cursor-driven top-edge poke (`#11`) during `Alt+LMB` drag.
  - Add `IAppConfig` flag + `ToggleCursorPan` action/hotkey (update all implementations and fakes).
  - Implementation: new `EdgePanService` (Application) reuses the 5.1 `EdgePanController` — no duplicate controller. 8 ms WinForms timer with balanced winmm `timeBeginPeriod(1)`/`timeEndPeriod(1)` (hand-declared DllImport — not in the CsWin32 set); runs only while `EnableCursorPan` is on or a gesture is active, and stops when input is disabled from the tray.
  - Drag-along reuses `WindowGestureCoordinator.MoveDraggedWindowWithCamera`: during an Alt+LMB drag every pan tick shifts the cluster by the camera delta, so the window stays glued to the cursor and the real window does not move. Resizes never pan (`IsDragGesture`, not `IsGestureActive`).
  - `SuspendReconcile`: the service suspends only for pans it initiates without an active gesture; at pan end one `Canvas.Commit()` lands windows exactly, then only the service-owned suspension is released. The gesture's own suspension is never touched.
  - Hotkey `Ctrl+Alt+E` (MessageWindow id 59, registered unconditionally) toggles `EnableCursorPan` via `TrayApp` → `AppConfig.SetEnableCursorPan` (persisted in config.ini, default false); config hot-reload via `IAppConfig.Changed`.
  - Tests: +8 `Tests\EdgePanServiceTests.cs`; build succeeds; **611 passed**, 0 failed/skipped.

#### Phase 6 — IPC (Named Pipe) & CLI

- [x] **6.1** — Pure JSON line protocol and validation (`feat(ipc): add pure JSON line protocol and validation`) — COMMIT: 0f856b9
  - Pure `IpcProtocol` (`Source\Core\IpcProtocol.cs`, System.Text.Json, NDJSON): `IpcRequest(Command, Args)` record — `Args` is a cloned `JsonElement?` that outlives the parse document; `IpcResponse(Ok, Data, Error)` record.
  - Command validation: the 20 specified commands (`ping`, `state`, `focus`, `move`, `resize`, `fit`, `fill`, `fullscreen`, `nudge`, `pan`, `zoom`, `camera.set`, `bookmark.get/set/jump/move`, `rules.reload`, `suspend`, `restore`, `screenshot`) exposed as `IpcProtocol.Commands` + `IsKnownCommand`; `suspend`/`restore` answer `"not_implemented"` from the 6.2 dispatcher until 7.2 (constant `IpcProtocol.NotImplemented`).
  - `TryParse`/`ParseRequest`: property names matched case-insensitively (DTO + `PropertyNameCaseInsensitive`), command values exact lowercase; error taxonomy `bad_request` (malformed/non-object/missing-or-non-string command/non-object args) vs `unknown_command`. `SerializeResponse`: one line, no trailing newline, `data`/`error` omitted when null; an unserializable payload degrades to `{"ok":false,"error":"serialization_failed"}`. Neither direction ever throws.
  - Tests: `Tests\IpcProtocolTests.cs`, +33; build succeeds; **644 passed**, 0 failed/skipped.

- [x] **6.2** — `NamedPipeServerStream` IPC server and dispatcher (`feat(ipc): add NamedPipeServerStream IPC server and dispatcher`) — COMMIT: fdcda5b
  - `IpcServer : IDisposable` (configurable pipe name, default `"CanvasDesktop"`, `PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly`).
  - `IpcDispatcher` marshalling mutations to the UI thread with timeout and disposed-form safety.
  - Gate startup by `IAppConfig.EnableIpc` (default `true`; update all implementations and fakes).
  - Tests: xUnit integration test using a unique pipe name (`ping`, `state`, `pan`, `bookmark.set`/`jump`, unknown command).
  - Implementation: new `Source\Application\IpcServer.cs` — single-instance pipe, background accept loop, per connection one response line per request line (UTF-8 no BOM); a client vanishing mid-line is not an error; a handler bug answers `internal_error` without taking the loop down; `Dispose` cancels and waits ≤2s.
  - `Source\Application\IpcDispatcher.cs` — marshals every shared-state-touching command to the UI thread via the `SynchronizationContext` captured at construction (Program installs the WinForms one; same pattern as RawMouseInput), `ManualResetEventSlim` wait ≤2000ms; timeout/post failure → `ui_unavailable`, handler exception → `internal_error`; headless (no context, tests) executes inline. Wired: `ping` (answered straight from the pipe thread — liveness even when the UI is busy), `state` (camX/camY/zoom/window count), `pan` (`Canvas.Pan`+`Commit`), `bookmark.get`/`set`/`jump` (shared `WindowPositionStore` + `WorkspaceManager.JumpToBookmark`; omitted coordinates default to the current camera). Every other protocol command answers `not_implemented`.
  - New wire error codes on `IpcProtocol`: `not_found`, `ui_unavailable`, `internal_error`. Gotcha found by tests: `JsonElement.TryGetInt32/TryGetDouble` THROW on a non-number kind — arg validation checks `ValueKind` first.
  - `EnableIpc` (default true) gates server STARTUP ONLY — flipping config.ini needs an app restart; updated `AppConfig` (property, parse, ini template), `FakeAppConfig`, `AppConfigTests`. `TrayApp` creates the server after `WorkspaceManager` and disposes it first on exit.
  - Tests: +18 `Tests\IpcServerTests.cs` (end-to-end over a unique real pipe per test: ping, state, pan, bookmark set/get/jump/defaults, bad slots/coords, unknown, malformed, not-implemented, ordered multi-request connection, sequential connections); build succeeds; **662 passed**, 0 failed/skipped.

- [x] **6.3** — `--msg` CLI client mode and IPC docs (`feat(ipc): add --msg CLI client mode and IPC docs`) — COMMIT: fa831a4
  - Handle `--msg <command> [jsonArgs]` at start of `Program.cs` BEFORE creating UI/mutex/tray (`NamedPipeClientStream`, 2s timeout, 1 NDJSON line, print JSON to `stdout`, exit `0` if `Ok`, `1` if `!Ok`, `2` on connection/arg error).
  - Create `docs\ipc.md` documenting all commands with `cmd.exe`, PowerShell, and AutoHotkey examples.
  - Implementation: `MsgClient` — `TryRun(args)` fires only on `--msg` and sets `Environment.ExitCode`; `Run` builds the request line (`TryBuildRequestLine`: command quoted via `JsonSerializer.Serialize`; optional `jsonArgs` validated as a JSON object, malformed args never leave the client → exit 2; unknown commands are NOT validated client-side — the server answers `unknown_command` → exit 1). Connect timeout 2000ms; response printed to stdout; exit code from the parsed `ok` field (unparseable response → exit 2).
  - Gotchas found by tests: `NamedPipeClientStream.ReadTimeout` throws (`Timeouts are not supported on this stream`) — no read timeout; the server answers every line anyway. `StreamWriter`/`StreamReader` over the pipe must be `leaveOpen: true` — otherwise the reader's disposal closes the pipe and the writer's disposal throws "Cannot access a closed pipe" AFTER the answer was already printed.
  - `docs\ipc.md` (English): `EnableIpc` gate + restart note, NDJSON transport, single-instance caveat, CLI usage + exit-code table, wire format, error-code table, per-command status table (honest: implemented vs `not_implemented`), shell examples for cmd.exe (backslash-escaped quotes), PowerShell 5.1 vs 7.3+ quoting, AutoHotkey v2 via `WScript.Shell`.
  - Tests: +15 `Tests\MsgClientTests.cs` (TryRun gating, request-line building incl. malformed/non-object args and wrong counts, e2e over a real pipe: ping, unknown command, unwired command, pan, bookmark.set+jump, no-server exit 2, argument errors never connect); build succeeds; **677 passed**, 0 failed/skipped.

#### Phase 7 — Suspend & Session Restore

- [x] **7.1** — Pure `SessionStore` for suspended window entries (`feat(session): add pure SessionStore for suspended window entries`) — COMMIT: 34641ff
  - Keep separate from existing AD-HOC position persistence (`#16`) — do NOT overwrite `#16`.
  - Pure `SuspendedWindowEntry` and `SessionStore` (`System.Text.Json`, atomic temp-file write + `File.Move(..., overwrite: true)`, `session.json` next to `config.ini`).
  - Add `IAppConfig.RestoreWindowsMode` (`"off"` | `"placeholders"` | `"relaunch"`, default `"off"`) and `SuspendOnClose` (`bool`, default `false`); update all implementations and fakes.
  - `TryMatchDiscovered(pid, exePath, title)` prioritizing expected PID → exe+title → exe.
  - Tests: `Tests\SessionStoreTests.cs`.
  - Implementation: `Source\Core\SessionStore.cs` — `SuspendedWindowEntry(Pid, ExePath, Title, Rect, SnapshotPath = null)` positional record (nested `WindowRect` round-trips through STJ); `SessionStore(string? directory = null)` defaults to `session.json` in `AppConfig.ConfigDir`; `Load` filters exe-path-less entries and keeps the last valid ones on malformed JSON; `Save` writes `session.json.tmp` then `File.Move(..., overwrite: true)` (crash mid-write leaves the previous session intact); `Add` replaces a same-PID entry, `Remove(pid)` drops one — both save immediately. Separate file from `window_positions.json` (#16 untouched).
  - `TryMatchDiscovered` tiers: recorded PID (pid > 0 only) → exe+title (exe path OrdinalIgnoreCase, title Ordinal) → exe alone for a drifted title; empty exe path skips the exe tiers.
  - `IAppConfig.RestoreWindowsMode` (case-insensitive `off`/`placeholders`/`relaunch`, unrecognised → `off`, mirrors `WindowPlacement` parsing) + `SuspendOnClose` (default false) added to `IAppConfig`, `AppConfig` (property, `ParseRestoreWindowsMode`, ini template), `FakeAppConfig`, `AppConfigTests` (defaults, OverridesEveryFlag, +7-case theory).
  - Tests: +18 `Tests\SessionStoreTests.cs` (round-trip incl. nested rect and snapshot path, malformed JSON, lowercase property names, atomic save leaves no temp file, directory creation, same-PID replace, insertion order, remove, all match tiers) + 7 `AppConfigTests` RestoreWindowsMode cases; build succeeds; **702 passed**, 0 failed/skipped.

- [x] **7.2** — Window snapshot capture, suspend, and restore service (`feat(session): add window snapshot capture, suspend, and restore service`) — COMMIT: this commit
  - `WindowSnapshotCapture` (`PrintWindow` with `PW_RENDERFULLCONTENT = 2`; safe `null` fallback; PNGs under `snapshots\` next to `session.json`; delete PNG on delete/restore).
  - `SuspendService`: `SuspendWindow` (safe against `AccessDenied` on elevated processes, polite `WM_CLOSE`), restore matching in `DiscoverNewWindows`, relaunch mode at startup (only if exe exists and non-widget), wire IPC `suspend` and `restore`.
  - Tests: xUnit tests with fake snapshot/process-launch abstractions (do NOT spawn real processes).
  - Implementation: `Source\System\WindowSnapshotCapture.cs` (`ISnapshotCapture` + `PrintWindow(PW_RENDERFULLCONTENT=2)` into a 32bpp bitmap → PNG bytes, any failure → null) and `Source\System\ProcessLauncher.cs` (`IProcessLauncher`, `UseShellExecute=true`, catch → null) — both injectable so tests never spawn real processes or touch real windows.
  - `IWindowApi.GetProcessExePath(uint pid)` added (full `Process.MainModule.FileName`, catch → null): `GetProcessInfo`'s exe is a bare filename, relaunch needs the full path; `Win32WindowApi` + `FakeWindowApi` (`ExePaths` dict) updated.
  - `SessionStore.ReplacePid(oldPid, newPid)` re-keys an entry to the process the service spawned (PID-tier precision in relaunch mode).
  - `Source\Application\SuspendService.cs`: `SuspendWindow` captures the PNG **before** the polite close and records nothing if the close throws (UIPI denial → no ghost entry, no orphan PNG); PNGs land in `snapshots\{pid}_{unixms}.png`. `SuspendTrackedWindows` skips `PinnedToScreen` and Fixed-widget windows. `ConsumeMatch` is gated by `RestoreWindowsMode != "off"` and deletes entry+PNG on match. `RestoreStartup` (relaunch only) skips missing exes but LEAVES their entries in place, skips Fixed widgets, re-keys spawned PIDs, and leaves unlaunchable entries untouched (no data destruction on transient failure). Explicit `Restore`/`RestoreAll` are not mode- or widget-gated and drop entry+PNG when the exe is unlaunchable. `SuspendFrontWindow` targets the foreground window and returns false when it is not tracked.
  - `WindowManager` gained an optional ctor hook `Func<IntPtr, WindowRect?>? sessionRestore`: `DiscoverNewWindows` lands a matched window on its saved screen rect (and keeps `_lastScreen` consistent) BEFORE the #16 `RestoreSavedPosition` fallback — matched windows only, #16 otherwise untouched.
  - `IpcDispatcher` now takes a required 4th param `SuspendService`; `suspend` answers the front-most tracked window (`not_found` when none), `restore` takes an optional int `pid` (`bad_request` on non-int, `not_found` on unknown pid, `data.restored` = launched count; without pid restores every entry). `TrayApp` wires `RestoreStartup()` before the first discovery and, with `SuspendOnClose=true`, suspends tracked windows on exit BEFORE `Reset` hands windows back to their monitors.
  - `Docs\ipc.md`: `suspend`/`restore` rows → implemented with real args/results; CLI examples added.
  - Tests: +19 `Tests\SuspendServiceTests.cs` (record+close+PNG, capture null/throws, close denied, tracked-suspend skip rules, ConsumeMatch gating/tiers, real `DiscoverNewWindows` landing rect, RestoreStartup relaunch/rekey/widget/missing-exe, Restore/RestoreAll/Delete semantics, SuspendFrontWindow) + 7 `IpcServerTests` (suspend/restore wiring incl. pid variants) + 2 `SessionStoreTests` (ReplacePid) + `Tests\FakeSessionServices.cs` (fake capture/launcher). Retargeted: `IpcServerTests.UnwiredCommands` — `suspend`/`restore` removed from it because both are wired now (legitimate spec change, listed per rules).
  - Build succeeds; **730 passed**, 0 failed/skipped.

- [ ] **7.3** — Interactive ghost placeholders on overlay (`feat(overlay): render interactive ghost placeholders for suspended windows`)
  - Render suspended placeholders in `OverviewOverlay`/`OverviewThumbnails` (translucent card with cached PNG or fallback rect, title, restore hint).
  - Left-click restores entry; right/middle-click deletes entry and PNG. Dispose cached images/textures cleanly on removal and `Dispose()`.
  - Add Manual Check entry below.

#### Phase 8 — Overlays, Live Wallpaper & Smooth Zoom

- [ ] **8.1** — Monitor outlines, bookmark pins, and Home marker on overlay (`feat(overlay): draw monitor outlines, bookmark pins, and Home marker`)
  - Pure overlay coordinate projection helper for monitor outlines (all screens, including negative coordinates), bookmark pins, and `Home` crosshair.
  - Draw them in `OverviewOverlay` using the existing renderer.
  - Tests: xUnit tests (multi-monitor, negative coords, zoom scaling).

- [ ] **8.2** — Optional `WorkerW` infinite canvas background host (`feat(wallpaper): add optional WorkerW infinite canvas background host`)
  - `DesktopWallpaperHost : IDisposable` gated by `IAppConfig.EnableInfiniteWallpaper` (default `false`; update all implementations and fakes).
  - Send `0x052C` to `Progman`, handling BOTH classic sibling `WorkerW` and Windows 11 24H2+ child `WorkerW` layouts; log and disable safely if not found.
  - `SetParent` background window reusing existing D3D11 grid renderer; support `WallpaperMode` (`"dot_grid"` | `"tile"` | `"shader"`), `WallpaperImagePath`, `WallpaperMirrorTile`, `WallpaperShaderPath`; sync to `Canvas.CameraChanged`; clean up completely in `Dispose()`.
  - Add Manual Check entry below (verify desktop icons and normal wallpaper stay intact on exit).

- [ ] **8.3** — Smooth cursor-anchored zoom and click-through threshold (`feat(zoom): add smooth cursor-anchored zoom and click-through threshold`)
  - Pure `ZoomAnimationAnchor` helper interpolating zoom toward target while keeping the same world point pinned under cursor, clamped to min/max zoom.
  - Add `IAppConfig.ZoomClickThreshold` (default `0.5`; update all implementations and fakes): below threshold, left-click on overview window focuses/zooms to `1.0` or drags cleanly.
  - Keep `OverviewMode.Hidden`/`Panning`/`Zooming` and existing tests intact.
  - Tests: xUnit tests for `ZoomAnimationAnchor`.

#### Phase 9 — Opt-In Polish & Minimap

- [ ] **9.1** — Opt-in `unfocused_opacity` and `focus_follows_mouse` (`feat(polish): add opt-in unfocused_opacity and focus_follows_mouse`)
  - Add `IAppConfig.UnfocusedOpacity` (default `1.0` = off) and `FocusFollowsMouse` (default `false`); update all implementations and fakes.
  - Apply unfocused alpha skipping `PinnedToScreen`, fullscreen, and explicit per-window `Opacity` rules; ALWAYS restore original style/alpha on `Dispose`/`Reset`/removal.
  - `FocusFollowsMouse` with `100ms` dwell delay respecting `OverviewMode == Hidden`, `pass_mouse`, and `Fixed` widgets; recheck after pan/zoom finishes.

- [ ] **9.2** — Opt-in minimal border mode with style restoration (`feat(polish): add opt-in minimal border mode with style restoration`)
  - Pure `BorderModeHelper` bit math + Win32 application ONLY for windows with explicit rule `BorderMode == "minimal"` (never global).
  - Save original `GWL_STYLE` per HWND, strip `WS_CAPTION` (keeping `WS_THICKFRAME` when present), call `SWP_FRAMECHANGED`, ALWAYS restore original style on `Dispose`/`Reset`/rule change/window removal.
  - Tests: xUnit tests for style bit math and restoration.

- [ ] **9.3** — Enhanced interactive minimap (`feat(minimap): show monitors, bookmarks, clusters, and add interactive mode`)
  - Enhance existing minimap (`MinimapRenderer` / or compact opt-in `MinimapOverlay`) to draw windows, active cluster, monitor outlines, bookmarks, `Home` marker, and suspended placeholders.
  - Support click-through vs interactive toggle (drag moves window via `Canvas`/reproject; middle-click sends `WM_CLOSE`).
  - Add Manual Check entry below.

#### Phase 10 — Release Verification & Docs

- [ ] **10.1** — Verify Release build and `smoke_test.ahk` compatibility (`chore(release): verify Release build and smoke_test compatibility`)
  - Run `dotnet build -c Release --nologo -v q` and `dotnet test --nologo -v m`.
  - Verify `Tests\smoke_test.ahk` exe path and `Results:` format remain intact (do NOT break `smoke_test.ahk`).
  - Fix only genuine build/regression issues; record results below.

- [ ] **10.2** — Feature reference docs (`docs: add driftwm feature reference, configs, and manual test checklist`)
  - Create `DRIFTWM_FEATURES.md` documenting ONLY features that actually exist and passed in this branch: `config.ini` keys, `window_rules.json` schema (with Photoshop/Blender example), `bookmarks.json`, `session.json`, hotkey table (including AD-HOC behavior), link to `docs\ipc.md`, honest Windows limitations (live `zoom != 1.0` requires DWM thumbnails, `±32767` coords, single window position across 2 monitors, admin/UIAccess for elevated windows, UWP/WinUI3/Electron minimal borders), and consolidated Manual Checks.

## Hotkeys Assigned (Update as Steps Complete)

- `Alt+LMB` — Drag window (live `WindowSnap`, `5px` gap, cursor-driven top poke `#11`)
- `Alt+RMB` — Edge-zone delta resize (`#12`) + resize snap (`#14`)
- `Alt+M` — Fit toggle on OS-focused window (camera/zoom untouched)
- `Shift+Alt+MMB` — Shrink/stretch/teleport rework (`#13`)
- `Alt+1..9` — jump to bookmark slot 1–9 (`MessageWindow` ids `30–38`); `Alt+Shift+F1..F9` — save bookmark (ids `39–47`); `Alt+A` — Home toggle (id `48`).
- `Ctrl+Alt+A/D/W/S` — directional-navigation aliases (W=up, A=left, S=down, D=right; ids `55–58`), same cone search as `Ctrl+Alt+Arrows` (ids `4–7`).
- `Ctrl+Alt+F` — RETIRED 2026-12-19: pseudo-fullscreen removed as a duplicate of Alt+M; `MessageWindow` id `25` stays unassigned — do not reuse it.
- `Ctrl+Alt+E` — Toggle edge pan (`EnableCursorPan`, id `59`, registered unconditionally). Drag-past-edge scrolling works even while the mode is off.
- `Shift+Ctrl+Alt+Arrows` — `NudgeWindow` `40px` (`MessageWindow` ids `26–29`)
- `Ctrl+Alt+Space` — optional MRU cycle (hold; release Space to activate; `EnableMruSwitcher=true`). The system `Alt+Tab` remains unchanged.
- `Ctrl+Shift+Arrow` — move the front-most tracked window to the next snap stop (5px gap; distinct from navigation/nudge).
- `C` in Overview — toggle cluster-only filter for the selected (or topmost) window; Shift+LMB/Shift+RMB move/resize that cluster.

## Notes / limitations for next steps
- Step 2.1: Esc-cancel works only while the global Esc hotkey is registered (OverviewInputs enables it in Zooming mode). Gesture cancel on focus-loss fires for ANY focus change away from the target (including Alt+Tab mid-drag). Gesture works inside the overview too (Alt+RMB does not clash with overview's plain-RMB resize). Shift+Alt+LMB is NOT intercepted yet — reserved for cluster drag in step 4.2.
- Step 2.2: FillFreeSpace gesture is Shift+Alt+MMB, NOT plain Alt+MMB — Alt+MMB is already bound to pan (spec suggested Alt+MMB; Shift is what separates the two, and the branch is checked before the pan test). FitWindow target = front-most tracked window by canvas ZOrder stamp (not OS focus). FillFreeSpace neighbour filter ignores Minimized/PinnedToScreen/WidgetMode.Fixed; the 200x100 minimum clamp can overlap neighbours when they leave no free space (documented in ComputeFreeRect). ToggleFit moves the camera (centres the monitor's working area), so every other window shifts on screen — inherent to the canvas model, same as ArrangeGrid.
- Audit fix: `HOTKEY_CLOSE_F15` now uses ID 54, outside all existing registrations (IDs 1–53); `MessageWindowHotkeyTests` checks that all individual IDs and assigned ranges remain disjoint.
- Step 2.3 hotkeys: pseudo-fullscreen = Ctrl+Alt+F (NOT Alt+F — Alt+F is the File-menu mnemonic in most Windows apps and a global registration would steal it everywhere); nudge = Shift+Ctrl+Alt+Arrow (Ctrl+Alt+Arrow already belongs to window navigation; the save family owns Shift+Ctrl+Alt+digits, arrows were free). Ids 25-29, no new collisions.
- Step 2.3: TogglePseudoFullscreen does NOT move the camera (unlike Alt+M) — the window's world rect is the camera-inverse projection of the monitor's full Bounds, so it covers that monitor at any zoom. The spec's "auto-exit on any camera change but NOT by Toggle itself" is satisfied structurally: Toggle never calls SetView, so it cannot trigger the reset. The reset handler restores the saved rect and calls canvas.Commit() so the real windows reproject synchronously.
- Step 2.3: single-window invariant — pressing the hotkey on a second window rolls back the first. Pinned targets are also ignored (consistent with fit/fill; pinned windows don't move with the camera). Nudge targets the front-most tracked window by ZOrder stamp (same signal as Alt+M), not OS focus; nudging a pseudo-fullscreen window moves its world rect but keeps the flag — the next camera change restores the PRE-pfs rect (the nudge is lost). No config flags for these hotkeys (spec did not require any).
- Removal (2026-12-19, user-confirmed): pseudo-fullscreen (Ctrl+Alt+F, step 2.3) was removed as a duplicate of Alt+M. Gone: `TogglePseudoFullscreen`/`OnCameraChanged`/`RestorePseudoFullscreen`/`BoundsFor` from `WindowLayoutActions`, `PseudoFullscreenHotkey` from `IInputRouter`/`Win32InputRouter`/`FakeInputRouter`, and `Tests\PseudoFullscreenTests.cs` (18 tests) together with the feature. `MessageWindow` id 25 is retired (unassigned, not reused — Ctrl+Alt+E ToggleCursorPan took id 59); nudge ids 26–29 unchanged. Baseline 621 → 603.
- AD-HOC batch (2026-12-18, user request): Alt+LMB live snap is a whole-rect shift — the triggered edge lands on the neighbour edge ± 5px gap (threshold 20px), the window keeps its size; screen edges snap flush and a top-edge poke maximizes to the working area; the snap is re-applied on release so it survives the gesture end. Alt+RMB resize hit-tests the grab point into an edge/corner zone (12px threshold; interior grab takes the nearest edge) and resizes by the cursor's DELTA from the grab point, so the grabbed edge follows the mouse direction instead of jumping to it. Alt+M now targets the OS foreground window (IWindowApi.GetForegroundWindow) and never touches the camera/zoom — repeated presses only toggle the focused window's rect; no focus = no-op. Shift+Alt+MMB (ShrinkToMinimumSpace) shrinks the window under the cursor to 400x300 in place when the space around it can hold it, else teleports to the nearest neighbour-adjacent free spot (5px gap) and takes that neighbour's size. ToggleFillFreeSpace remains as a tested model method but the hotkey no longer calls it (kept per the never-delete-tests rule).
- AD-HOC batch 2, part 2 (2026-12-18, user request): Shift+Alt+MMB is now StretchOrTeleport — it stretches the window into the largest free rect on its monitor (working area minus neighbours, 5px gap) when that rect is at least 400x300, else teleports it to the nearest neighbour-adjacent spot in space (5px gap, possibly off-screen) and copies that neighbour's size; the old shrink-to-400x300-in-place behaviour is gone. Ctrl+Alt+1-5 (MoveFocusedWindow) spreads the moved window to the right of the windows already in the target zone (5px gap, zone top edge); the row keeps extending right past the zone edge when the zone fills up, so windows never stack at the zone origin.
- AD-HOC batch 2, part 3 (2026-12-18, user request): #16 position persistence — WindowPositionStore (window_positions.json in the config dir; two key tiers: "process|title" primary, bare "process" fallback; Set writes both tiers, TryGet checks primary then fallback). WindowManager.SavePositions() runs in TrayApp.OnExit BEFORE _wm.Reset() — Reset would otherwise overwrite the saved arrangement with post-clamp monitor positions. RestoreSavedPosition runs in DiscoverNewWindows between RegisterWindow and ApplyWindowRules, so an explicit rule still wins over a saved position. Saved in world coords; at startup the camera is identity so world==screen. #17 exit-to-monitors: the EXISTING WindowManager.Reset() already implements it (off-screen tracked windows clamped into the nearest monitor by centre distance, size unchanged, minimized/pinned/hidden skipped; TrayApp.OnExit calls it) — verified, not recreated; added a size-preservation assertion to Reset_BringsOffScreenWindowsBackWhereTheUserCanReachThem. Known limitation: Reset skips minimized windows (IsWindowActive), so a minimized off-screen window stays off-screen until restored — still reachable via taskbar/Alt-Tab.
- AD-HOC batch 2 (2026-12-18, user request): top-poke maximize is now MOUSE-driven — the cursor within ThresholdPx (20) of a monitor's top edge maximizes the dragged window to that monitor's working area (the old window-edge trigger is gone; a window whose top edge sits at the monitor top stays put while the cursor is elsewhere). Alt+RMB resize zones are AltSnap's percentage bands (CenterFraction=24 → 38% side bands per axis; corner grab = intersection of both axes → both resize; dead-centre grab resizes from centre), replacing the old 12px pixel threshold that made corner grabs nearly impossible. Alt+RMB resize now snaps like Alt+LMB drag: the moving edge snaps to the facing neighbour edge ± 5px gap and to monitor edges flush, gated by perpendicular-range overlap (AltSnap IsInRangeT semantics); Centre axes never snap. All remaining 12px gaps → 5px (WindowLayoutActions.DefaultGapPx, WindowPlacementSolver.DefaultGapPx); gap-derived test expectations retargeted (WindowPlacementSolverTests ×5, WindowLayoutActionsTests ×4, WindowManagerRuleTests ×2).
- Step 6.1: pure `IpcProtocol` in `Source\Core` (no pipe, no UI). Wire decisions the 6.2 server / 6.3 CLI must follow: one JSON object per line with NO trailing newline from `SerializeResponse` (framing is the caller's job); request property names are case-insensitive but command VALUES are exact lowercase; error taxonomy `bad_request` / `unknown_command` / `not_implemented` / `serialization_failed` (all constants on `IpcProtocol`); `suspend` and `restore` are already valid protocol commands but must answer `not_implemented` from the 6.2 dispatcher until 7.2; per-command argument schemas are dispatcher (6.2) work — 6.1 only enforces that `args`, when present, is a JSON object.
- Step 6.2: `EnableIpc` gates startup only (no hot toggle, no tray item — flipping it in config.ini needs a restart). Wired dispatcher commands so far: ping, state, pan, bookmark.get/set/jump; focus/move/resize/fit/fill/fullscreen/nudge/zoom/camera.set/bookmark.move/rules.reload/suspend/restore/screenshot answer `not_implemented` — the 6.3 `docs\ipc.md` must state this honestly per command. `pan` does Pan+Commit (lands the real windows once, like the end of an edge-pan burst). `bookmark.set` with omitted x/y/zoom saves the CURRENT camera (mirrors the in-app Alt+Shift+F1..F9 semantics) and defaults the name to "Bookmark {slot}". Dispatcher UI-marshalling reuses the RawMouseInput pattern (capture `SynchronizationContext.Current` at construction); timeout 2000ms.
- Step 6.3: the CLI client mirrors the server's pipe options (`NamedPipeClientStream(".", name, InOut)`, `CurrentUserOnly` server side means same-user only). Exit codes: 0 `ok:true`, 1 `ok:false` (any server error), 2 connection/argument/parse failure. Argument errors are caught client-side before connecting; unknown commands intentionally reach the server. `docs\ipc.md` documents per-command status honestly and gives shell quoting for cmd.exe / PowerShell 5.1 / PS 7.3+ / AHK v2 (`WScript.Shell.Run` for the exit code, `.Exec` + `StdOut.ReadAll()` for the JSON).
- Step 7.1: `SessionStore` is PURE storage only — no snapshot capture, no WM_CLOSE, no process launching (all 7.2). It writes `session.json` next to `config.ini` atomically (`session.json.tmp` + `File.Move(overwrite: true)`), completely separate from `window_positions.json` (#16 AD-HOC persistence is untouched and must stay untouched). Entry schema: `Pid`, `ExePath`, `Title`, screen `Rect` (WindowRect), optional `SnapshotPath`. `Add` keys on PID (re-suspending one process replaces its entry); `Remove(pid)` is what 7.2 pairs with PNG deletion. `TryMatchDiscovered`'s PID tier exists for relaunch mode (the service records the NEW process id it spawned); exe-tier matching is case-insensitive on path, exact on title. 7.2 must wire: `SuspendOnClose` gates suspension on exit, `RestoreWindowsMode` selects placeholders vs relaunch handling, and the IPC `suspend`/`restore` commands stop answering `not_implemented`.
- Step 7.2: snapshot capture and process launching sit behind injectable interfaces (`ISnapshotCapture` / `IProcessLauncher`) so tests never spawn real processes or touch real windows. Decisions: capture the PNG BEFORE the polite close, and a UIPI-denied close records nothing (no ghost entry, no orphan PNG). `RestoreStartup` re-keys entries to the PIDs it spawned via `ReplacePid` and leaves unlaunchable entries in place (transient failure must not destroy data); explicit `restore`/delete DO drop entry+PNG when unlaunchable, and an explicit `restore {"pid":…}` is neither mode- nor widget-gated. `ConsumeMatch` tries the full exe path first, then the bare filename (`GetProcessInfo`'s exe is a filename only — hence the new `GetProcessExePath`). In `DiscoverNewWindows` the session rect takes precedence over #16's `RestoreSavedPosition` for matched windows only. `IpcDispatcher`'s new 4th param is required — every test harness constructs a `SuspendService` with fakes. 7.3 (ghost placeholders) consumes `SuspendService.Entries` + `SnapshotPath` and must not re-implement matching.

## Baseline
- xUnit tests (pre-step-0.2): 346 expected per QWEN.md; actual: 346 passed, 0 failed, 0 skipped (2026-12-17).
- xUnit tests (post-step-1.1): 371 passed, 0 failed, 0 skipped (+25 WindowRulesTests) (2026-12-17).
- xUnit tests (post-step-1.2): 402 passed, 0 failed, 0 skipped (+24 InputPassPolicyTests, +7 AppConfigTests WindowPlacement) (2026-12-17).
- xUnit tests (post-step-1.3): 439 passed, 0 failed, 0 skipped (+22 WindowPlacementSolverTests, +15 WindowManagerRuleTests) (2026-12-18).
- xUnit tests (post-step-2.1): 468 passed, 0 failed, 0 skipped (+16 WindowGestureControllerTests, +13 WindowGestureCoordinatorTests) (2026-12-18).
- xUnit tests (post-step-2.2): 491 passed, 0 failed, 0 skipped (+23 WindowLayoutActionsTests) (2026-12-18).
- xUnit tests (post-step-2.3): 509 passed, 0 failed, 0 skipped (+18 PseudoFullscreenTests) (2026-12-18).
- xUnit tests (post-ad-hoc-batch): 527 passed, 0 failed, 0 skipped (+5 WindowSnapTests, +5 WindowGestureCoordinatorTests, +3 CanvasNavigatorTests, +4 WindowLayoutActionsTests; retargeted: WindowGestureControllerTests resize-quadrant section → edge-zone section, ToggleFit_ResetsZoomToOne → ToggleFit_DoesNotTouchCameraOrZoom, AltRightResize_ResizesWindow → delta semantics, PseudoFullscreen auto-reset test → Pan as the camera mover) (2026-12-18).
- xUnit tests (post-ad-hoc-batch-2 gestures+gaps): 537 passed, 0 failed, 0 skipped (+7 WindowSnapTests net: mouse-poke ×2, resize-snap ×6, one old top-poke test retargeted; +2 WindowGestureControllerTests corner/centre-band; +1 WindowGestureCoordinatorTests resize-snap; retargeted for the 5px gap: WindowPlacementSolverTests ×5, WindowLayoutActionsTests ×4, WindowManagerRuleTests ×2) (2026-12-18).
- xUnit tests (post-ad-hoc-batch-2 MMB+workspace): 540 passed, 0 failed, 0 skipped (+1 WindowLayoutActionsTests StretchOrTeleport_NeighbourAbove, +2 WorkspaceManagerTests spread tests; retargeted: 4 ShrinkToMinimumSpace tests → StretchOrTeleport semantics) (2026-12-18).
- xUnit tests (post-ad-hoc-batch-2 persistence): 551 passed, 0 failed, 0 skipped (+7 WindowPositionStoreTests store tests, +4 WM integration tests in the same file; +2 size assertions in Reset_BringsOffScreenWindowsBackWhereTheUserCanReachThem for #17 no-resize) (2026-12-18).
- xUnit tests (post-pseudo-fullscreen-removal, 2026-12-19): 603 passed, 0 failed, 0 skipped — phases 3–5.1, the audit, and the focus/resize/top-gap fixes grew the suite 551 → 621 (per-step counts above and in `changes.md`); `Tests\PseudoFullscreenTests.cs` (18 tests) was then deleted together with the removed pseudo-fullscreen feature (621 → 603; removal user-confirmed 2026-12-19).
- xUnit tests (post-step-5.2, 2026-12-19): 611 passed, 0 failed, 0 skipped (+8 EdgePanServiceTests; `AppConfigTests` flag assertions extended with `EnableCursorPan` default/override).
- xUnit tests (post-step-6.1, 2026-12-19): 644 passed, 0 failed, 0 skipped (+33 IpcProtocolTests).
- xUnit tests (post-step-6.2, 2026-12-19): 662 passed, 0 failed, 0 skipped (+18 IpcServerTests; AppConfigTests EnableIpc default/override assertions).
- xUnit tests (post-step-6.3, 2026-12-19): 677 passed, 0 failed, 0 skipped (+15 MsgClientTests).
- xUnit tests (post-step-7.1, 2026-12-19): 702 passed, 0 failed, 0 skipped (+18 SessionStoreTests, +7 AppConfigTests RestoreWindowsMode theory cases).
- xUnit tests (post-step-7.2, 2026-12-19): 730 passed, 0 failed, 0 skipped (+19 SuspendServiceTests, +7 IpcServerTests suspend/restore wiring, +2 SessionStoreTests ReplacePid; retargeted: IpcServerTests UnwiredCommands — suspend/restore removed, both wired in 7.2).
- Build: `dotnet build --nologo -v q` succeeded, 0 warnings, 0 errors.

## Whole-codebase audit
- Fixed the idle raw-input polling spin: `GetQueueStatus`'s current-state high word is now checked instead of its change-notification low word, so the thread blocks when no mouse input is queued.
- Fixed overlapping `WM_HOTKEY` IDs (F15-close now uses 54, outside existing ranges) and added a regression test that checks all registered IDs/ranges.
- Fixed render lifecycle races: a timed-out overview resize resumes the old swap chain; the minimap renderer now serializes Start/Stop/Dispose, cannot lose a wake during a fade-out/re-show race, and uses a bounded resize wait.
- Fixed shutdown/resource ownership: do not dispose/release virtual-desktop synchronization/COM state while its poller is still running; detach disposed window-manager, foreground, desktop-cache, search, and minimap objects from their event sources; explicitly dispose both overlays at exit and guard the minimap's render-thread UI post against handle teardown.
- Added focused tests for raw-input queue status, hotkey ID ranges, and event detachment. Current test suite: **596 passed**, 0 failed/skipped. D3D/Win32 UI behavior still requires the manual checks below.

## Rules reminder
- One step = one atomic commit; commit only after green `dotnet build --nologo -v q` + `dotnet test --nologo -v m`.
- No new NuGet packages. Never skip/weaken existing tests. No `git add -A`, no push.
- Anti-loop: max 3 fix attempts per step, then revert step's uncommitted edits and stop.

## Manual Checks
- [x] Phase 4.3: drag/resize a snapped window and confirm the active guide line appears; Shift-drag/resize a cluster and confirm the bounding outline tracks it across monitors; clear the gesture/filter and confirm the visuals disappear. Repeat with the grid hidden and after a display/DPI change. ✅ 2026-12-18
- [x] Step 2.1: Alt+LMB drag moves a tracked window globally (outside overview); Alt+RMB resize on WS_THICKFRAME window (quadrant-anchored, min 200x100); gesture does NOT start on Fixed-widget/pinned/untracked windows or when a rule passes alt+left/alt+right; Esc cancels and restores; click passes through to app when gesture rejected. ✅ 2026-12-18
- [x] Step 2.2: Alt+M snaps the front-most window to its monitor's working area (multi-monitor: lands on the monitor the window was on); Alt+M again restores; Alt+M does nothing when no window is tracked. Shift+Alt+MMB grows the window under the cursor into the free space (gap respected, neighbours on any side excluded); again restores. Alt+MMB still pans (Shift is what separates the gestures). DisableFitHotkey/DisableFillFreeSpace in config.ini take effect on hot reload. ✅ 2026-12-18
- [x] Step 2.3: Ctrl+Alt+F pseudo-fullscreens the front-most window over the monitor's FULL bounds (taskbar strip covered); any pan/zoom/jump (including Alt+M's camera move) restores it; second press restores immediately; pressing on a second window rolls back the first. Shift+Ctrl+Alt+Arrow nudges the front-most window 40 screen px per press regardless of zoom; nothing happens when no window is tracked. ✅ 2026-12-18
- [x] AD-HOC batch: Alt+LMB drag snaps to neighbour windows with a 5px gap, flush to screen edges, and maximizes when the cursor pokes the monitor top (mouse-driven, not window-edge); snap survives release. Alt+RMB grab on a side resizes only that edge (delta-following, no jump); corner grab resizes both axes (AltSnap percentage bands). Alt+M fits the focused window only (no focus = nothing), camera never jumps on repeated presses. Shift+Alt+MMB stretches the window into the largest free rect on its monitor (≥400x300), else teleports it to the nearest neighbour-adjacent spot and copies that neighbour's size. Ctrl+Alt+1-5 spreads the moved window to the right of the windows already in the zone (no stacking at the zone origin). ✅ 2026-12-18
- [x] AD-HOC batch 2 part 3: arrange windows, exit via tray → restart: windows return at their saved world positions (keyed process+title; a renamed title falls back to the process tier). Exit also clamps off-screen windows onto the nearest monitors without resizing (#17). Inspect %APPDATA%\CanvasWindowComposer\window_positions.json. ✅ 2026-12-18
- [x] App launches, tray icon appears, single-instance mutex works. ✅ 2026-12-18
- [ ] Step 5.2: `Ctrl+Alt+E` toggles edge pan and the state persists in config.ini (`EnableCursorPan`). With pan ON, holding the cursor against a screen edge (4px band) scrolls the canvas (~120 Hz, ~900 px/s); crossing a monitor seam waits ~200ms before panning. With pan OFF, an Alt+LMB drag past a screen edge still scrolls the canvas while the window stays glued to the cursor. The top-edge poke (#11) still maximizes while the canvas pans up. Idle CPU: the pan timer must not run when the mode is off and no drag is active (check thread/CPU in Task Manager).
- [ ] Step 6.2: with the app running, an external pipe client gets `{"ok":true}` from the `CanvasDesktop` pipe (ping) and a camera-following `pan` actually moves the windows on screen; `bookmark.set`+`bookmark.jump` over the pipe repositions the camera; unwired commands answer `not_implemented`. With `EnableIpc=false` in config.ini the server does not start after a restart. The app exits cleanly while a pipe client is connected (no hung shutdown).
- [ ] Step 6.3: with the app running, `CanvasDesktop.exe --msg ping` prints `{"ok":true}` and `echo %ERRORLEVEL%` is 0; `--msg bogus` exits 1; malformed jsonArgs (`--msg pan {bad`) exits 2 with a usage/JSON error on stderr and never connects. With the app NOT running, `--msg ping` exits 2 with the "is Canvas Desktop running?" message. `--msg` never shows a tray icon, window, or single-instance messagebox (it runs before the mutex).
- [ ] Step 7.2: with the app running, `CanvasDesktop.exe --msg suspend` closes the front-most tracked window politely, leaving a PNG in `%APPDATA%\CanvasWindowComposer\snapshots\` and an entry in `session.json`; suspending with no tracked window in front exits 1 (`not_found`). With `RestoreWindowsMode=relaunch`, restarting the app relaunches suspended exes and their windows land on the saved rects (Fixed-widget windows are skipped but stay in `session.json`). `--msg restore "{\"pid\":<pid>}"` relaunches one entry and re-keys it; unknown pid exits 1. With `SuspendOnClose=true`, exiting via tray records + politely closes tracked windows (no unsaved-data prompt, no forced kill); with mode `off` nothing is recorded on exit and startup restores nothing. `--msg restore` without pid relaunches every entry; entries whose exe is gone are dropped along with their PNG.
- [ ] Overview mode: pan/zoom/inertia, grid renders via D3D11 (no flicker on DPI change).
- [ ] Minimap overlay renders and updates on window move/resize.
- [ ] Hotkeys: Win+Arrow snap, Ctrl+Alt+G arrange, WS teleport/move/save (Shift+Ctrl+Alt+1-5), Esc.
- [ ] Middle-button block (WH_MOUSE_LL) engages/disengages correctly.
- [ ] config.ini hot reload (FileSystemWatcher) applies without restart.
- [ ] Working spaces teleport/move persist to config.ini.
- [ ] Search overlay cycling works.
- [ ] Dispose: no leaked hooks/timers/threads on exit (check task manager thread count).