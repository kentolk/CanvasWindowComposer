# DRIFTWM Architecture Map (CanvasDesktop)

Generated 2026-12-17 for step 0.2. Stack: .NET 8 (`net8.0-windows`), WinForms + Win32/DWM + D3D11.
Tests: xUnit in `Tests\CanvasDesktop.Tests.csproj`.

## Entry point & wiring
| Responsibility | File | Key types/methods |
|---|---|---|
| Process bootstrap, DPI, single-instance mutex, sync context | `Source\Application\Program.cs` | `Program.Main` ([STAThread]), `AllowNonElevatedTerminate` |
| Composition root: constructs all services, tray menu | `Source\Application\TrayApp.cs` | `TrayApp : ApplicationContext` (wires `AppConfig`, `Win32WindowApi`, `VirtualDesktopService`, `Canvas`, `Win32InputRouter`, `WindowManager`, `OverviewManager`, `ForegroundCoordinator`, `DesktopStateCache`, `CanvasNavigator`, `WorkspaceManager`, `MinimapOverlay`, `SearchOverlay`) |

## Interfaces & implementations
| Interface | Production impl | Test fakes |
|---|---|---|
| `IWindowApi` (`Source\System\IWindowApi.cs`) | `Source\System\Win32WindowApi.cs` (`Win32WindowApi`) | `Tests\FakeWindowApi.cs` (`FakeWindowApi`, has `ClampBatchMove`) |
| `IAppConfig` (`Source\Application\AppConfig.cs:11`) | `Source\Application\AppConfig.cs` (`AppConfig : IAppConfig, IDisposable`) | `Tests\FakeAppConfig.cs` (`FakeAppConfig`) |
| `IInputRouter` (`Source\System\IInputRouter.cs`) | `Source\System\Win32InputRouter.cs` (`Win32InputRouter : IInputRouter, IDisposable`) | `Tests\FakeInputRouter.cs` (`FakeInputRouter`) |
| `IOverviewController` (`Source\Overlays\Overview\IOverviewController.cs`) | `Source\Overlays\Overview\OverviewManager.cs` (`OverviewManager`) | `Tests\FakeOverviewController.cs` |
| `IScreens` (`Source\System\IScreens.cs`) | `WinFormsScreens` (same file) | `Tests\FakeScreens.cs` |
| `IClock` (`Source\System\IClock.cs`) | `SystemClock` (same file) | `Tests\FakeClock.cs` |
| `IVirtualDesktops` (`Source\System\IVirtualDesktops.cs`) | `Source\System\VirtualDesktopService.cs` (`VirtualDesktopService`) | `Tests\FakeVirtualDesktops.cs` |

## Core model & logic (pure, testable)
| Responsibility | File | Key types |
|---|---|---|
| Window geometry model, world<->screen mapping | `Source\Core\Canvas.cs` | `Canvas`, `WorldRect`, `WindowRect`, `WindowState`, `CanvasState`, `MinWindowWidth=200`, `MinWindowHeight=100` |
| Window placement/move/restore, projection | `Source\Core\WindowManager.cs` (850 ln) | `WindowManager` (UI-thread only; `useAsyncProjection` flag) |
| Grid tiling math | `Source\Core\GridArranger.cs` | `GridArranger`, `Cell` record |
| Directional navigation | `Source\Core\CanvasNavigation.cs` | `CanvasNavigation`, `NavDirection` |
| Camera animation (pan/zoom easing) | `Source\Core\CameraAnimator.cs` | `CameraAnimator` |
| Pan/zoom inertia | `Source\Core\InertiaTracker.cs` | `InertiaTracker` |
| Screen-edge hover triggers | `Source\Core\EdgeTrigger.cs` | `EdgeTrigger` |
| Virtual desktops (working spaces) logic | `Source\Core\WorkingSpaces.cs` | `WorkingSpaces` (static) |
| Window search/filter | `Source\Core\WindowSearchService.cs` | `WindowSearchService`, `SearchResult` |
| Overview camera math | `Source\Overlays\Overview\OverviewCamera.cs` | `OverviewCamera` |
| Overview mode state machine | `Source\Overlays\Overview\OverviewState.cs` | `OverviewState`, `OverviewMode` (`Hidden`/`Panning`/`Zooming`), `OverviewModeConfig` |
| Overview pointer/keyboard input math | `Source\Overlays\Overview\OverviewInputs.cs` | `OverviewInputs : IDisposable` |
| Overview window list model | `Source\Overlays\Overview\OverviewWindowList.cs` | `OverviewWindowList`, `Entry` (`ResizeMinWidth=160`, `ResizeMinHeight=100`) |
| Thumbnail capture pipeline | `Source\Overlays\Overview\OverviewThumbnails.cs` | `OverviewThumbnails` |
| Mouse curve scaling | `Source\System\MouseCurveScaler.cs` | `MouseCurveScaler` |
| Mouse event ring buffer | `Source\System\MouseEventRingBuffer.cs` | `MouseEventRingBuffer`, `MouseEvent`, `MouseEventType` |

## Application services
| Responsibility | File | Key types |
|---|---|---|
| Config load/save/watch | `Source\Application\AppConfig.cs` | `AppConfig`, `IAppConfig` |
| Foreground/focus coordination | `Source\Application\ForegroundCoordinator.cs` | `ForegroundCoordinator` |
| Ctrl+Alt+G arrange / navigate | `Source\Application\CanvasNavigator.cs` | `CanvasNavigator` |
| Working-space teleport/move/save | `Source\Application\WorkspaceManager.cs` | `WorkspaceManager` |
| Per-desktop state cache | `Source\Application\DesktopStateCache.cs` | `DesktopStateCache` |

## Win32 input & events (hook installation sites)
| Responsibility | File | Notes |
|---|---|---|
| Hotkeys via `RegisterHotKey` | `Source\System\MessageWindow.cs` | `MessageWindow : NativeWindow`; registers nav arrows (L145-148), `Ctrl+Alt+G` (L149), WS teleport/move/save per slot (L194-196), Esc (L212). No `WH_KEYBOARD_LL` is used anywhere in the repo. |
| `WH_MOUSE_LL` middle-button block | `Source\System\Win32InputRouter.cs` | `EnableMiddleButtonBlock` -> `PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_MOUSE_LL, ...)` (L219); hook handle disposed in `Dispose()` |
| WinEvent hooks (minimize/foreground/switch/destroy/show/location) | `Source\System\Win32EventRouter.cs` | `Win32EventRouter` via `PInvoke.SetWinEventHook` (out-of-context, skip-own-process) |
| Raw mouse input (RIM) polling thread | `Source\System\RawMouseInput.cs` | `RawMouseInput : IDisposable`; dedicated `Thread` (Highest priority) drains `GetRawInputBuffer`, posts frames to UI via captured `SynchronizationContext` |
| Virtual desktop COM | `Source\System\VirtualDesktopService.cs` | `VirtualDesktopService`, `IVirtualDesktopManager` |
| MMCSS (cursor/screen info) | `Source\System\Mmcss.cs` | static helpers |

## Threading model
- **UI thread**: `Canvas`, WinForms (`TrayApp`, `OverviewOverlay`, `MinimapOverlay`, `SearchOverlay`), `WindowManager`, `OverviewManager` state transitions. Marshaling pattern: `OverviewManager.PostToUi` (L338, `BeginInvoke` with `InvalidOperationException` catch).
- **Worker threads**: `GridRenderer._renderThread` (D3D11 Present loop, vsync-paced), `MinimapRenderer` render thread (mirrors GridRenderer), `RawMouseInput._thread` (raw input drain), `ProjectionWorker._thread` (`Source\System\ProjectionWorker.cs`, async window projection jobs), `AppConfig` FileSystemWatcher callback thread.
- Rule (QWEN.md #4): all mutations of shared state happen on UI thread; background callbacks marshal via `PostToUi`/`BeginInvoke`.

## config.ini
- Path: `%APPDATA%/CanvasWindowComposer/config.ini` (`AppConfig.ConfigPath`, `Source\Application\AppConfig.cs:102`).
- Load: `AppConfig.Load()` -> `ParseIni(ConfigPath)` (L139-145); hot reload via `FileSystemWatcher` (L239); save via `File.WriteAllText` (L310) / `File.WriteAllLines` (L466).

## D3D11 rendering
- **Overview grid**: `Source\Overlays\Overview\GridRenderer.cs` — `D3D11CreateDeviceAndSwapChain` (L388), HLSL pixel shader adaptive infinite grid, `CreateRenderTarget` (L402), dedicated render thread `StartThread`/`RenderLoop` (L593-619), `Present(1)` vsync, sync `Render(camX, camY, zoom)` legacy API (L551). Hosted by `OverviewOverlay : Form` (`Source\Overlays\Overview\OverviewOverlay.cs`, creates `GridRenderer` at L77, starts thread at L81).
- **Minimap**: `Source\Overlays\Minimap\MinimapRenderer.cs` — same pattern (device/context/swapchain/RTV/pixel+vertex shader/buffers, UI thread pushes projected snapshot, no paint on UI thread); host `MinimapOverlay : Form`.
- Window styles: `OverviewOverlay` toggles `GWL_EXSTYLE` (layered/tool) and `LWA_ALPHA` in `ApplyStyle`-type methods; restored in `Dispose`.