# DRIFTWM Progress Tracker

Branch: `feat/driftwm-parity` | Base commit: `ed41128` | Started: 2026-12-17

## Checklist
- [x] 0.2 — Architecture map + progress tracker (`chore(plan): add architecture map and driftwm progress tracker`)
- [x] 1.1 — Pure WindowRule/WindowRuleMatcher/WindowRulesStore + xUnit tests (`feat(rules): add pure WindowRule model, matcher, and JSON store`)
- [x] 1.2 — InputPassPolicy + hook pass-through (WH_MOUSE_LL/WH_KEYBOARD_LL), ReloadWindowRules(), IAppConfig.WindowPlacement + xUnit tests (`feat(input): enforce window rule pass_mouse and pass_keys`)
- [x] 1.3 — WindowPlacementSolver (placement='auto', 12px gap), WidgetMode/ExcludeFromNavigation metadata, IWindowApi.SetWindowOpacity (+GWl_EXSTYLE save/restore), rule application in DiscoverNewWindows, OverviewWindowList Fixed-widget handling, xUnit tests (`feat(rules): apply placement, pinned, widget, geometry, and opacity rules`)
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

## Baseline
- xUnit tests (pre-step-0.2): 346 expected per QWEN.md; actual: 346 passed, 0 failed, 0 skipped (2026-12-17).
- xUnit tests (post-step-1.1): 371 passed, 0 failed, 0 skipped (+25 WindowRulesTests) (2026-12-17).
- xUnit tests (post-step-1.2): 402 passed, 0 failed, 0 skipped (+24 InputPassPolicyTests, +7 AppConfigTests WindowPlacement) (2026-12-17).
- xUnit tests (post-step-1.3): 439 passed, 0 failed, 0 skipped (+22 WindowPlacementSolverTests, +15 WindowManagerRuleTests) (2026-12-18).
- Build: `dotnet build --nologo -v q` succeeded, 0 warnings, 0 errors.

## Rules reminder
- One step = one atomic commit; commit only after green `dotnet build --nologo -v q` + `dotnet test --nologo -v m`.
- No new NuGet packages. Never skip/weaken existing tests. No `git add -A`, no push.
- Anti-loop: max 3 fix attempts per step, then revert step's uncommitted edits and stop.

## Manual Checks
- [ ] App launches, tray icon appears, single-instance mutex works.
- [ ] Overview mode: pan/zoom/inertia, grid renders via D3D11 (no flicker on DPI change).
- [ ] Minimap overlay renders and updates on window move/resize.
- [ ] Hotkeys: Win+Arrow snap, Ctrl+Alt+G arrange, WS teleport/move/save (Shift+Ctrl+Alt+1-5), Esc.
- [ ] Middle-button block (WH_MOUSE_LL) engages/disengages correctly.
- [ ] config.ini hot reload (FileSystemWatcher) applies without restart.
- [ ] Working spaces teleport/move persist to config.ini.
- [ ] Search overlay cycling works.
- [ ] Dispose: no leaked hooks/timers/threads on exit (check task manager thread count).