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
- [x] AD-HOC 2026-12-18 (user request batch): Alt+LMB live snap (WindowSnap: neighbour edges 5px gap, threshold 20px, screen-edge flush, top-edge poke maximizes to the working area; whole-rect shift, applied on every move AND on release); Alt+RMB edge-zone delta resize (grab the side, not the corner; delta from grab point, no jump to cursor); Alt+M retargeted to the OS-focused window (IWindowApi.GetForegroundWindow) with the camera/zoom never touched; Shift+Alt+MMB retargeted to ShrinkToMinimumSpace (400x300 in place, else teleport to the nearest neighbour-adjacent free spot at that neighbour's size); xUnit tests — COMMIT: f6529d1 (gestures) + next commit (layout/hotkeys)
- [ ] 3.2
- [ ] 4.2
- [ ] 5.2
- [ ] 6.2
- [ ] 7.2
- [ ] 8.2
- [ ] 9.2
- [ ] 10.2

(Step titles for 1.2–10.2 are supplied by `overnight_logs\current_prompt.txt` per step; check off as each completes with its commit hash.)

## Notes / limitations for next steps
- Step 2.1: Esc-cancel works only while the global Esc hotkey is registered (OverviewInputs enables it in Zooming mode). Gesture cancel on focus-loss fires for ANY focus change away from the target (including Alt+Tab mid-drag). Gesture works inside the overview too (Alt+RMB does not clash with overview's plain-RMB resize). Shift+Alt+LMB is NOT intercepted yet — reserved for cluster drag in step 4.2.
- Step 2.2: FillFreeSpace gesture is Shift+Alt+MMB, NOT plain Alt+MMB — Alt+MMB is already bound to pan (spec suggested Alt+MMB; Shift is what separates the two, and the branch is checked before the pan test). FitWindow target = front-most tracked window by canvas ZOrder stamp (not OS focus). FillFreeSpace neighbour filter ignores Minimized/PinnedToScreen/WidgetMode.Fixed; the 200x100 minimum clamp can overlap neighbours when they leave no free space (documented in ComputeFreeRect). ToggleFit moves the camera (centres the monitor's working area), so every other window shifts on screen — inherent to the canvas model, same as ArrangeGrid.
- PRE-EXISTING BUG (found during 2.2, NOT fixed here to keep the step atomic): MessageWindow hotkey ids collide — HOTKEY_WS_SAVE=19 occupies ids 19-23 (five slots) and HOTKEY_CLOSE_F15=20 duplicates id 20. RegisterHotKey fails for the second registration of id 20, so F15-close is likely dead and Shift+Ctrl+Alt+2 (WS save slot 2) fires the close handler instead (WndProc case order). Fix in a dedicated step: renumber CLOSE_F15 (and/or the WS families) above 23.
- Step 2.3 hotkeys: pseudo-fullscreen = Ctrl+Alt+F (NOT Alt+F — Alt+F is the File-menu mnemonic in most Windows apps and a global registration would steal it everywhere); nudge = Shift+Ctrl+Alt+Arrow (Ctrl+Alt+Arrow already belongs to window navigation; the save family owns Shift+Ctrl+Alt+digits, arrows were free). Ids 25-29, no new collisions.
- Step 2.3: TogglePseudoFullscreen does NOT move the camera (unlike Alt+M) — the window's world rect is the camera-inverse projection of the monitor's full Bounds, so it covers that monitor at any zoom. The spec's "auto-exit on any camera change but NOT by Toggle itself" is satisfied structurally: Toggle never calls SetView, so it cannot trigger the reset. The reset handler restores the saved rect and calls canvas.Commit() so the real windows reproject synchronously.
- Step 2.3: single-window invariant — pressing the hotkey on a second window rolls back the first. Pinned targets are also ignored (consistent with fit/fill; pinned windows don't move with the camera). Nudge targets the front-most tracked window by ZOrder stamp (same signal as Alt+M), not OS focus; nudging a pseudo-fullscreen window moves its world rect but keeps the flag — the next camera change restores the PRE-pfs rect (the nudge is lost). No config flags for these hotkeys (spec did not require any).
- AD-HOC batch (2026-12-18, user request): Alt+LMB live snap is a whole-rect shift — the triggered edge lands on the neighbour edge ± 5px gap (threshold 20px), the window keeps its size; screen edges snap flush and a top-edge poke maximizes to the working area; the snap is re-applied on release so it survives the gesture end. Alt+RMB resize hit-tests the grab point into an edge/corner zone (12px threshold; interior grab takes the nearest edge) and resizes by the cursor's DELTA from the grab point, so the grabbed edge follows the mouse direction instead of jumping to it. Alt+M now targets the OS foreground window (IWindowApi.GetForegroundWindow) and never touches the camera/zoom — repeated presses only toggle the focused window's rect; no focus = no-op. Shift+Alt+MMB (ShrinkToMinimumSpace) shrinks the window under the cursor to 400x300 in place when the space around it can hold it, else teleports to the nearest neighbour-adjacent free spot (5px gap) and takes that neighbour's size. ToggleFillFreeSpace remains as a tested model method but the hotkey no longer calls it (kept per the never-delete-tests rule).

## Baseline
- xUnit tests (pre-step-0.2): 346 expected per QWEN.md; actual: 346 passed, 0 failed, 0 skipped (2026-12-17).
- xUnit tests (post-step-1.1): 371 passed, 0 failed, 0 skipped (+25 WindowRulesTests) (2026-12-17).
- xUnit tests (post-step-1.2): 402 passed, 0 failed, 0 skipped (+24 InputPassPolicyTests, +7 AppConfigTests WindowPlacement) (2026-12-17).
- xUnit tests (post-step-1.3): 439 passed, 0 failed, 0 skipped (+22 WindowPlacementSolverTests, +15 WindowManagerRuleTests) (2026-12-18).
- xUnit tests (post-step-2.1): 468 passed, 0 failed, 0 skipped (+16 WindowGestureControllerTests, +13 WindowGestureCoordinatorTests) (2026-12-18).
- xUnit tests (post-step-2.2): 491 passed, 0 failed, 0 skipped (+23 WindowLayoutActionsTests) (2026-12-18).
- xUnit tests (post-step-2.3): 509 passed, 0 failed, 0 skipped (+18 PseudoFullscreenTests) (2026-12-18).
- xUnit tests (post-ad-hoc-batch): 527 passed, 0 failed, 0 skipped (+5 WindowSnapTests, +5 WindowGestureCoordinatorTests, +3 CanvasNavigatorTests, +4 WindowLayoutActionsTests; retargeted: WindowGestureControllerTests resize-quadrant section → edge-zone section, ToggleFit_ResetsZoomToOne → ToggleFit_DoesNotTouchCameraOrZoom, AltRightResize_ResizesWindow → delta semantics, PseudoFullscreen auto-reset test → Pan as the camera mover) (2026-12-18).
- Build: `dotnet build --nologo -v q` succeeded, 0 warnings, 0 errors.

## Rules reminder
- One step = one atomic commit; commit only after green `dotnet build --nologo -v q` + `dotnet test --nologo -v m`.
- No new NuGet packages. Never skip/weaken existing tests. No `git add -A`, no push.
- Anti-loop: max 3 fix attempts per step, then revert step's uncommitted edits and stop.

## Manual Checks
- [x] Step 2.1: Alt+LMB drag moves a tracked window globally (outside overview); Alt+RMB resize on WS_THICKFRAME window (quadrant-anchored, min 200x100); gesture does NOT start on Fixed-widget/pinned/untracked windows or when a rule passes alt+left/alt+right; Esc cancels and restores; click passes through to app when gesture rejected. ✅ 2026-12-18
- [ ] Step 2.2: Alt+M snaps the front-most window to its monitor's working area (multi-monitor: lands on the monitor the window was on); Alt+M again restores; Alt+M does nothing when no window is tracked. Shift+Alt+MMB grows the window under the cursor into the free space (gap respected, neighbours on any side excluded); again restores. Alt+MMB still pans (Shift is what separates the gestures). DisableFitHotkey/DisableFillFreeSpace in config.ini take effect on hot reload.
- [x] Step 2.3: Ctrl+Alt+F pseudo-fullscreens the front-most window over the monitor's FULL bounds (taskbar strip covered); any pan/zoom/jump (including Alt+M's camera move) restores it; second press restores immediately; pressing on a second window rolls back the first. Shift+Ctrl+Alt+Arrow nudges the front-most window 40 screen px per press regardless of zoom; nothing happens when no window is tracked. ✅ 2026-12-18
- [ ] AD-HOC batch: Alt+LMB drag snaps to neighbour windows with a 5px gap, flush to screen edges, and maximizes on a top-edge poke; snap survives release. Alt+RMB grab on a side resizes only that edge (delta-following, no jump); corner grab resizes both axes. Alt+M fits the focused window only (no focus = nothing), camera never jumps on repeated presses. Shift+Alt+MMB shrinks the window under the cursor to 400x300, or teleports it to the nearest free spot at the neighbour's size when crowded.
- [ ] App launches, tray icon appears, single-instance mutex works.
- [ ] Overview mode: pan/zoom/inertia, grid renders via D3D11 (no flicker on DPI change).
- [ ] Minimap overlay renders and updates on window move/resize.
- [ ] Hotkeys: Win+Arrow snap, Ctrl+Alt+G arrange, WS teleport/move/save (Shift+Ctrl+Alt+1-5), Esc.
- [ ] Middle-button block (WH_MOUSE_LL) engages/disengages correctly.
- [ ] config.ini hot reload (FileSystemWatcher) applies without restart.
- [ ] Working spaces teleport/move persist to config.ini.
- [ ] Search overlay cycling works.
- [ ] Dispose: no leaked hooks/timers/threads on exit (check task manager thread count).