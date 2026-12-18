# DRIFTWM Progress Tracker

Branch: `feat/driftwm-parity` | Base commit: `ed41128` | Started: 2026-12-17

## Checklist
- [x] 0.2 — Architecture map + progress tracker (`chore(plan): add architecture map and driftwm progress tracker`)
- [x] 1.1 — Pure WindowRule/WindowRuleMatcher/WindowRulesStore + xUnit tests (`feat(rules): add pure WindowRule model, matcher, and JSON store`)
- [x] 1.2 — InputPassPolicy + hook pass-through (WH_MOUSE_LL/WH_KEYBOARD_LL), ReloadWindowRules(), IAppConfig.WindowPlacement + xUnit tests (`feat(input): enforce window rule pass_mouse and pass_keys`)
- [x] 1.3 — WindowPlacementSolver (placement='auto', 12px gap), WidgetMode/ExcludeFromNavigation metadata, IWindowApi.SetWindowOpacity (+GWl_EXSTYLE save/restore), rule application in DiscoverNewWindows, OverviewWindowList Fixed-widget handling, xUnit tests (`feat(rules): apply placement, pinned, widget, geometry, and opacity rules`)
- [x] 2.1 — WindowGestureController (pure) + Alt+LMB drag / Alt+RMB resize via WH_MOUSE_LL, WindowGestureCoordinator (SuspendReconcile, Esc/focus-loss/window-removed cancel, pass_mouse combos, Fixed/pinned/non-resizable gates), xUnit tests (`feat(gestures): add global Alt+LMB drag and Alt+RMB resize`) — COMMIT: 0000000
- [ ] 2.2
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

## Baseline
- xUnit tests (pre-step-0.2): 346 expected per QWEN.md; actual: 346 passed, 0 failed, 0 skipped (2026-12-17).
- xUnit tests (post-step-1.1): 371 passed, 0 failed, 0 skipped (+25 WindowRulesTests) (2026-12-17).
- xUnit tests (post-step-1.2): 402 passed, 0 failed, 0 skipped (+24 InputPassPolicyTests, +7 AppConfigTests WindowPlacement) (2026-12-17).
- xUnit tests (post-step-1.3): 439 passed, 0 failed, 0 skipped (+22 WindowPlacementSolverTests, +15 WindowManagerRuleTests) (2026-12-18).
- xUnit tests (post-step-2.1): 468 passed, 0 failed, 0 skipped (+16 WindowGestureControllerTests, +13 WindowGestureCoordinatorTests) (2026-12-18).
- Build: `dotnet build --nologo -v q` succeeded, 0 warnings, 0 errors.

## Rules reminder
- One step = one atomic commit; commit only after green `dotnet build --nologo -v q` + `dotnet test --nologo -v m`.
- No new NuGet packages. Never skip/weaken existing tests. No `git add -A`, no push.
- Anti-loop: max 3 fix attempts per step, then revert step's uncommitted edits and stop.

## Manual Checks
- [ ] Step 2.1: Alt+LMB drag moves a tracked window globally (outside overview); Alt+RMB resize on WS_THICKFRAME window (quadrant-anchored, min 200x100); gesture does NOT start on Fixed-widget/pinned/untracked windows or when a rule passes alt+left/alt+right; Esc cancels and restores; click passes through to app when gesture rejected.
- [ ] App launches, tray icon appears, single-instance mutex works.
- [ ] Overview mode: pan/zoom/inertia, grid renders via D3D11 (no flicker on DPI change).
- [ ] Minimap overlay renders and updates on window move/resize.
- [ ] Hotkeys: Win+Arrow snap, Ctrl+Alt+G arrange, WS teleport/move/save (Shift+Ctrl+Alt+1-5), Esc.
- [ ] Middle-button block (WH_MOUSE_LL) engages/disengages correctly.
- [ ] config.ini hot reload (FileSystemWatcher) applies without restart.
- [ ] Working spaces teleport/move persist to config.ini.
- [ ] Search overlay cycling works.
- [ ] Dispose: no leaked hooks/timers/threads on exit (check task manager thread count).