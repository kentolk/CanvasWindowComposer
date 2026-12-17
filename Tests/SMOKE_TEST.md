# Smoke Test Checklist

Run through before each release. Test on the installed version, not debug.

## Startup
- [ ] App launches without errors
- [ ] Tray icon appears in system tray
- [ ] Right-click tray shows context menu

## Panning
- [ ] Middle-click drag on desktop pans the canvas
- [ ] Alt+middle-click drag on a window pans from anywhere
- [ ] Cursor moves freely during pan (not locked)
- [ ] Release drag — inertia continues smoothly, then stops
- [ ] Minimap appears during pan, fades after stopping

## Overview Map
- [ ] Alt+scroll on desktop opens overview
- [ ] Alt+Q opens overview
- [ ] Overview shows live window thumbnails at correct positions
- [ ] Grid and X marks render in overview background
- [ ] Scroll wheel zooms overview (capped at 120%)
- [ ] Drag to pan overview
- [ ] Double-click window — main canvas centers on it, overview closes
- [ ] Double-click minimized window — restores and centers
- [ ] Arrow keys cycle through windows, camera follows
- [ ] Enter on selected window — navigates and closes
- [ ] Escape closes overview without jumping
- [ ] No camera jump after closing overview (foreground suppression)
- [ ] Hold RMB and drag on a resizable window (`WS_THICKFRAME`) in overview zoom mode — resizes with top-left anchored and commits real size on release
- [ ] Hold RMB drag on a fixed-size window (no `WS_THICKFRAME`) or pinned window — does not resize the real window
- [ ] Resize below 200px wide clamps real window to 200x100 (world floor 160x100 self-corrects after close)
- [ ] F15 in overview zoom mode closes hovered window (or selected if none hovered) via polite `WM_CLOSE`
- [ ] F15 outside overview zoom mode does not close windows

## Search
- [ ] Alt+S opens search overlay
- [ ] Recent windows shown on open
- [ ] Typing filters by title and process name
- [ ] Arrow keys navigate results
- [ ] Enter navigates to selected window
- [ ] Escape closes search
- [ ] Hold Alt and tap S while search is open — cycles results; releasing Alt jumps to highlighted window
- [ ] Typing a space in the search box enters a space (does not pin the highlighted window)
- [ ] Ctrl+Space or clicking a result's checkbox toggles pin-to-screen (pinned window stays fixed while panning)

## Grid & Navigation
- [ ] Ctrl+Alt+G arranges eligible windows into a grid (default 3 columns / `GridColumns`), sizing each to a full working-area cell
- [ ] Pressing Ctrl+Alt+G again preserves the same order (position-based, not Z-order)
- [ ] Minimized, pinned, owned dialogs, and fixed-size windows are skipped by grid arrange
- [ ] Ctrl+Alt+Arrow moves camera to neighbouring window in that direction (skips minimized/pinned, stops at edge)
- [ ] Ctrl+Alt+middle-click on a tracked, unpinned window filling most of the screen (even hanging off an edge) centers it; ignores small slivers, pinned, and untracked windows

## Working Spaces
- [ ] Shift+Alt+1-5 teleports camera to zone N (pan-only, preserves current zoom; 1920px left shift is intentional for primary monitor on the left)
- [ ] Ctrl+Alt+1-5 moves the focused tracked window into zone N (keeps size, camera unchanged; ignores pinned and untracked windows)
- [ ] Shift+Ctrl+Alt+1-5 reassigns zone N to the current camera position; subsequent teleports and moves use the new position

## Window Management
- [ ] New windows are discovered and tracked
- [ ] Manually moving a window updates its canvas position
- [ ] Off-screen windows are clipped (no visible artifacts)
- [ ] Clipped windows restore when panned back on-screen

## Alt-Tab Integration
- [ ] Alt-Tab shows correct thumbnails for clipped windows
- [ ] Releasing Alt-Tab re-clips off-screen windows

## Virtual Desktops
- [ ] Switch to another desktop — canvas state resets
- [ ] Switch back — previous canvas state restored
- [ ] Minimap shows briefly on desktop switch

## Window Focus
- [ ] Clicking an off-screen window in taskbar centers canvas on it
- [ ] Minimizing a window does NOT cause camera jump
- [ ] Closing a window does NOT cause camera jump

## Exit
- [ ] Tray menu Exit restores all windows to original positions
- [ ] App terminates cleanly (no orphan processes)
