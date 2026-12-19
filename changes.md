# Изменения фаз 3–4, фазы 5.1 и результаты аудита/регрессионных исправлений

Работа продолжала существующие механизмы CanvasDesktop: `WindowPositionStore`, `WorkspaceManager`, `CanvasNavigation`, Z-order Canvas, `WindowGestureCoordinator`, `OverviewManager` и D3D11 `GridRenderer`. Аналогичные новые подсистемы рядом не создавались; системный `Alt+Tab` оставлен без перехвата. Внешние NuGet-зависимости не добавлялись.

## Фаза 3 — навигация по Canvas

### 3.1 — Закладки, Home, anchors и drag-along

- **Сохранение данных:** `WindowPositionStore` расширен полями `Home`, `PreviousBeforeHome`, `Bookmarks` и `Anchors` в том же `window_positions.json`, где уже хранились позиции окон. Старый формат словаря позиций продолжает загружаться. Отсутствующий файл создаёт пустое состояние; битый JSON и `IOException` при чтении не обрушивают приложение.
- **Закладки:** `SaveBookmark(key, name, x, y, zoom)` записывает точку камеры; `GetBookmark(key)` возвращает точку или `null`; `RemoveBookmark(key)` удаляет её и сохраняет файл. Допустимые ключи — `"1"`–`"9"`; пустое имя или неправильный ключ отклоняются.
- **Home:** `ToggleHome(currentX, currentY, currentZoom)` возвращает сохранённый Home при первом вызове и предыдущую точку камеры при следующем. Текущее положение каждый раз становится точкой для обратного переключения.
- **Anchors:** `SetAnchors(...)` сохраняет невидимые точки с ID и именем, которые позже подаются в направленный поиск.
- **Drag-along:** `ComputeMoveWindowToBookmark(window, currentCamera, destination)` прибавляет к позиции окна дельту камеры, не меняя размер. `WorkspaceManager.ApplyCameraJump(...)` вызывает переданный callback для активного перетаскивания, меняет камеру и применяет layout; на время операции приостанавливается reconcile, чтобы фактическое движение не было принято за ручной drag окна.
- **Горячие клавиши:** `Alt+1..9` — перейти к слоту; `Alt+Shift+F1..F9` — сохранить; `Alt+A` — Home toggle. F-клавиши выбраны, чтобы не конфликтовать с `Shift+Alt+1..5` переключения Working Space.
- **Тесты:** сериализация/загрузка, старый формат, отсутствующий/повреждённый файл, Home туда-обратно, удаление и перемещение окна с камерой.

### 3.2 — Направленный cone search

- Переиспользован `CanvasNavigation.FindNextTarget(...)` и его путь `FindNeighbour`; добавлены `NavTarget` и `FindNextInDirection(...)`, отдельный второй навигатор не создавался.
- Исходная область — текущий viewport Canvas; кандидаты собираются из окон и сохранённых anchors. Для окна учитываются состояние, pinned-флаг, режим widget, исключение из навигации и Z-order.
- `FindNextInDirection` отбрасывает текущую цель, свёрнутые/pinned-окна, widgets, исключённые цели и нечисловую геометрию. Направление вычисляется по центрам origin/candidate; кандидат должен находиться впереди с учётом `SameCellEpsilon`.
- Сначала используется конус `abs(perpendicular) <= main * 1.5`. Если он пуст, поиск расширяется до всей передней полуплоскости. Минимальный score — `main + 2 * perpendicular`; при равном score выбирается более высокий Z-order.
- `CanvasNavigator.Navigate(...)` центрирует окно через `CameraToCenterOn`, а для anchor вычисляет положение камеры вокруг его координаты. Навигация использует `Ctrl+Alt+Arrow`; стрелки внутри Overview и комбинация nudge не менялись. Дополнительные `Ctrl+Alt+W/A/S/D` добавлены позже; соответствия направлений перечислены ниже.
- **Тесты:** четыре направления, диагональные кандидаты, приоритет соосности, фильтры, anchors, fallback в полуплоскость и отсутствие результата.

### 3.3 — MRU hold-to-commit и фокус

- MRU построен на существующем порядке окон Canvas: `BeginMruCycle` собирает кандидатов и сортирует по Z-order, `StepMruCycle` циклически сдвигает выбор, `CommitMruCycle` возвращает выбранное окно, `CancelMruCycle` завершает цикл без выбора. Между шагами список очищается от удалённых или ставших недопустимыми окон.
- Исключаются свёрнутые, pinned, widgets и окна, исключённые из навигации.
- При `EnableMruSwitcher=true` `Ctrl+Alt+Space` запускает превью; таймер переключает кандидатов, пока физически удерживается Space, а отпускание фиксирует выбор и вызывает `SetForegroundWindow`. При выключенной настройке хоткей не регистрируется. Системный `Alt+Tab` не перехватывается.
- В ранней реализации `ForegroundCoordinator` поддерживал `ClusterAwareFocus` и `IsSameCluster`: `ScrollIntoViewMinimal` для того же кластера и центрирование для другого. После пользовательского репорта кластерный focus-pan удалён из runtime-кода; текущее поведение описано ниже.
- **Тесты:** MRU-порядок/фильтрация и переключение настройки, а также минимальная прокрутка и центрирование фокуса.

## Фаза 4 — Snap Clusters

### 4.1 — Чистая геометрия `SnapCluster`

- `FromCanvas(...)` переводит данные Canvas в `ClusterWindow`; при необходимости вместо мировых координат берутся экранные.
- `FindCluster(windows, rootHwnd, gap=5, epsilon=4)` строит связную группу обходом BFS. Соседство определяется совпадением перпендикулярных интервалов с положительным перекрытием и расстоянием между параллельными краями около 5 px с допуском 4 px. Не включаются свёрнутые, pinned и Fixed-widget окна.
- `ComputeSnap(movingRect, movingHwnds, neighbors, gap=5, snapThreshold=20)` независимо подбирает лучшие X- и Y-смещения к краям, выравниванию и центрам соседей. Возвращает новый прямоугольник и `SnapGuide`-координаты для визуального указания совмещения.
- `ResizeClusterProportional(...)` масштабирует остальные прямоугольники относительно resize-root, сохраняет их взаимное расположение и зазор, ограничивая размеры минимумами Canvas.
- `FindNextSnapStop(...)` выбирает ближайшее окно в заданном направлении при пересечении по перпендикулярной оси и возвращает позицию с 5 px зазора.
- Геометрия не зависит от Win32/WinForms. **Тесты:** одиночное окно, пары и L-образные группы, раздельные острова, допуск зазора, snap по осям, минимальный размер, отрицательные координаты и snap-stop.

### 4.2 — Интеграция жестов, Overview и focus

- В `WindowGestureCoordinator.TryBegin` обычный Alt-жест по-прежнему начинает одиночное перемещение/resize; Shift добавляет найденные через `SnapCluster.FindCluster` окна. Для группы сохраняются исходные реальные экранные прямоугольники, а reconcile приостанавливается на время жеста.
- Одиночный Alt+LMB использует `ComputeSnap`, при этом сохраняет существующие `WindowSnap`-правила: верхний poke, прилипание к краю экрана и применение финального snap при отпускании. Alt+RMB сохраняет имеющийся edge-zone delta-resize и snap resize.
- Shift+Alt+LMB сдвигает всю группу на одинаковую дельту, затем применяет snap к bounding box группы относительно внешних соседей. Shift+Alt+RMB пропорционально меняет размеры членов группы; реально уничтоженные HWND пропускаются.
- Отмена через Esc или потерю фокуса восстанавливает сохранённые прямоугольники; завершение очищает активные визуальные подсказки и возобновляет reconcile.
- В Overview клавиша `C` включает/выключает список только членов кластера с выбранным окном как корнем. Shift+LMB двигает группу, Shift+RMB пропорционально меняет размер; изменения синхронно отражаются в Canvas, списке и thumbnails. Обычные стрелки Overview оставлены без изменений.
- `Ctrl+Shift+Arrow` вызывает `CanvasNavigator.OnSnapStopRequested`: выбирает front-most tracked window и перемещает его к ближайшему допустимому snap-stop. Это отдельная комбинация от `Ctrl+Alt+Arrow` навигации и `Shift+Ctrl+Alt+Arrow` nudge.
- Фокус больше не меняет камеру по кластерной принадлежности; `SnapCluster` по-прежнему применяется к жестам, snap и навигации.
- **Тесты:** перемещение/resize кластеров, сохранение зазоров, drag-along, snap-stop, фильтр Overview и обновление списка/thumbnails.

### 4.3 — Отрисовка guides и кластеров

- Второй renderer не добавлялся: расширен существующий D3D11 `GridRenderer`. `Canvas.SetSnapVisuals(...)` хранит snapshots и сообщает `SnapVisualsChanged`; `OverviewManager.UpdateSnapVisuals()` передаёт их каждому grid-renderer после обновления и warmup, а при `Dispose` отписывается.
- В `SetSnapVisuals(...)` данные упаковываются в структурированные буферы максимум на 32 guide и 256 прямоугольников; отдельные locks синхронизируют UI-писателя и render thread. `null` и пустые списки очищают счётчики, поэтому устаревшие подсказки перестают отображаться.
- HLSL переводит мировые координаты в экранные для каждого монитора: guides рисуются тонкими янтарными линиями, bounding boxes — голубой границей с лёгкой заливкой. Подсказки могут рисоваться и при скрытой сетке.
- `CompileShaders()` теперь выбрасывает диагностическую ошибку компилятора вместо тихого отключения эффекта; временные shader blobs и созданные D3D-буферы освобождаются.
- **Проверка:** тест компилирует оба shader entry point и проверяет null/empty input. Фактический визуальный тест на GPU/нескольких мониторах остаётся ручным.

## Аудит ошибок, взаимодействий и ресурсов: было → стало

### Raw input: лишняя работа в idle loop

- **Было:** `RawMouseInput.WaitForInput()` маскировал младшее слово результата `GetQueueStatus`, которое содержит флаги «изменилось с прошлого вызова», а не текущее состояние очереди. В отсутствие событий условие возвращало управление в цикл вместо ожидания; поток Highest priority мог непрерывно опрашивать очередь.
- **Стало:** `HasQueuedRawInput(...)` извлекает старшее слово с текущим состоянием. Только при наличии `QS_RAWINPUT` вызывается немедленный drain; иначе поток блокируется в `MsgWaitForMultipleObjects`, который также пробуждается сигналом shutdown.
- **Регрессия:** тест проверяет отсутствие событий, установленный бит в старшем слове и тот же бит только в младшем слове.

### Глобальные хоткеи: пересекающиеся message ID

- **Было:** `HOTKEY_WS_SAVE=19` занимал ID 19–23, а F15-close также использовал ID 20. `WM_HOTKEY` диспетчеризируется по ID, поэтому обработчики разных клавиш могли конфликтовать, а регистрация одной функции переставала соответствовать другой.
- **Стало:** F15-close получил ID 54 — за пределами используемых диапазонов 1–53. `MessageWindowHotkeyTests` проверяет уникальность одиночных ID и всех диапазонов слотов.

### D3D rendering: гонки Start/Stop и зависшие resize

- **Было:** в minimap render-loop сам сбрасывал wake event после Stop. Если Start успевал установить сигнал между проверкой `_running` и Reset, render thread очищал новый сигнал и засыпал с `_running=true`; minimap мог не перезапуститься до следующего Start. Resize minimap также ожидал idle без ограничения времени. В overview resize timeout оставлял рендер выключенным.
- **Стало:** minimap сериализует Start/Stop/Dispose через `_runLock`; Reset теперь принадлежит Stop, а render-loop не может поглотить сигнал нового Start. Resize ждёт ограниченное время и возобновляет прежний render при timeout, не меняя swap chain под работающим потоком. Для overview при timeout также возобновляется старый swap chain.
- **Ограничение проверки:** тесты компилируют шейдер, но физическое отключение монитора, DPI-смена и визуальный результат проверяются вручную.

### Shutdown и подписки: доступ к освобождённым объектам

- **Было:** `VirtualDesktopService.Dispose()` игнорировал результат `Join` и мог освободить wait handle/COM RCW, пока poller ещё использовал их. Некоторые event subscriptions удерживали уже закрытые Search/Minimap или позволяли вызывать обработчики после Dispose. Отложенный Minimap `BeginInvoke` мог попасть в окно гонки с уничтожением handle.
- **Стало:** при timeout poller его event/COM state остаются живы до завершения процесса, а не освобождаются из-под потока. `WindowManager`, `ForegroundCoordinator`, `DesktopStateCache`, SearchOverlay и MinimapOverlay снимают подписки при Dispose; закрытие приложения явно Dispose-ит оба overlay. Minimap UI-post обрабатывает ожидаемый `InvalidOperationException` при teardown, а queued input callback после Dispose игнорируется.
- **Тесты:** проверяется, что после Dispose изменения Canvas/input/virtual desktop больше не запускают обработчики соответствующих компонентов.

## Фаза 5 — Edge Pan

### 5.1 — Чистый `EdgePanController`

- Добавлены чистые типы `EdgePanConfig` и `EdgePanController`; реализация принимает геометрию мониторов как `ScreenRect` и не зависит от Win32, WinForms или таймера UI.
- Параметры `EdgePanConfig`: `Enabled=false` (режим обычного edge-pan по умолчанию opt-in), `EdgeThicknessPx=4`, `SpeedPxPerSec=900`, `InterMonitorDelayMs=200`. Отрицательная толщина/задержка и отрицательная либо нечисловая скорость отклоняются при создании контроллера.
- `Tick(cursorX, cursorY, monitors, nowMs, isDraggingWindow)` определяет монитор под курсором, выделяет горизонтальный и вертикальный край независимо и возвращает `(dx, dy)` для `Canvas.Pan`. У внешнего края панорамирование начинается сразу; при угле оба компонента могут действовать одновременно. Знаки дельт выбраны так, чтобы у правого/нижнего края открывалось содержимое за соответствующей стороной viewport.
- Стыки определяются по совпадающим границам мониторов и фактическому перекрытию координаты курсора вдоль общей стороны. Для каждого из четырёх направлений время пребывания ведётся отдельно: уход с ребра или из общей части сбрасывает dwell; после `InterMonitorDelayMs` панорамирование разрешается.
- Скорость переводится из px/sec через delta времени между вызовами. Первый вызов задаёт начальный timestamp, последующие delta ограничиваются 50 мс, дробный остаток накапливается отдельно по X/Y, а смена направления сбрасывает несовместимый остаток.
- Если режим выключен, курсор сам по себе не панорамирует; при `isDraggingWindow=true` контроллер всё равно следует за курсором. Это позволяет следующему шагу добавить drag-past-edge, не требуя включения обычного cursor-pan.
- **Тесты:** внешние края во всех направлениях, диагональный угол, dwell на стыке и сброс после выхода, частичный общий сегмент, дробные пиксели, большой dt, выключенный режим/drag и пустой список экранов.
- **Граница шага:** 5.1 добавляет и тестирует pure controller, но не подключает UI timer, вызовы `Canvas.Pan` или `SuspendReconcile`; это следующий, отдельный шаг 5.2.

### 5.2 — Подключение edge pan и drag-past-edge scrolling

- Новый `EdgePanService` (Application) переиспользует pure `EdgePanController` из 5.1 — второго контроллера и параллельной подсистемы не создавалось.
- UI-таймер ~120 Гц (интервал 8 мс, WinForms `Timer`) запускается ТОЛЬКО пока включён `EnableCursorPan` ИЛИ активен жест перетаскивания; в остальное время стоит. На время работы таймера сбалансированы `timeBeginPeriod(1)`/`timeEndPeriod(1)` (winmm; объявлены вручную через DllImport, так как CsWin32 их не генерирует). Дебаунс скорости — временной (`dt` контроллера), поэтому реальный интервал тиков влияет только на дробность шагов.
- Тик: позиция курсора через `GetCursorPos`, мониторы из `IScreens.AllBounds`, дельты из `EdgePanController.Tick`, затем `Canvas.Pan`. Во время Alt+LMB драга `isDraggingWindow` = `IsDragGesture` (resize Alt+RMB НЕ панорамирует).
- Drag-along переиспользует `WindowGestureCoordinator.MoveDraggedWindowWithCamera`: во время драга каждый тик пана сдвигает кластер на дельту камеры, поэтому окно остаётся «приклеенным» к курсору, а реальное окно при этом не двигается.
- `SuspendReconcile`: сервис приостанавливает reconcile только для собственного пана без активного жеста; по завершении пана один `Canvas.Commit()` точно расставляет окна и затем снимается только сервисная приостановка. Приостановку жеста сервис никогда не трогает.
- Хоткей `Ctrl+Alt+E` (id 59, регистрируется безусловно) переключает `EnableCursorPan` через `TrayApp` → `AppConfig.SetEnableCursorPan` (сохраняется в config.ini, по умолчанию false); hot-reload через `IAppConfig.Changed`; отключение входа из tray-меню останавливает таймер.
- Poke верхнего края (#11) не затронут: `WindowSnap.SnapDragged` работает в экранных координатах от позиции курсора, автопан двигает только камеру — подтверждено интеграционным тестом.
- **Тесты:** +8 в `Tests\EdgePanServiceTests.cs` (гейтинг таймера, hot-reload конфига, пан у правого края и освобождение приостановки, отключённый ввод, drag-past-edge с приклеенным окном, poke во время пана, отсутствие пана при resize); в `AppConfigTests` добавлены проверки `EnableCursorPan` (default/override). Итого **611 passed**, 0 failed/skipped.
- Фактический пан на нескольких мониторах/DPI остаётся ручной проверкой.

## Дополнительные исправления после фаз 3–5.1

### Shift+Alt+MMB: возврат растянутого или перемещённого окна

- **Было:** `CanvasNavigator.OnFillFreeSpaceRequested(...)` вызывал `WindowLayoutActions.StretchOrTeleport(...)`, который сразу вычислял новый прямоугольник. В отличие от уже существующего toggle для Fit/Fill, этот путь не сохранял исходный `WorldRect`, поэтому повторный жест снова менял геометрию вместо возврата окна.
- **Стало:** перед первым изменением в `_savedStretchOrTeleport` сохраняется исходное мировое положение и размер, индексируемые по HWND. Повторный вызов для этого окна удаляет snapshot и восстанавливает прямоугольник. Отдельный словарь не конфликтует с состояниями `ToggleFillFreeSpace` и `ToggleFit`; запись удаляется при `Canvas.WindowRemoved` и очищается при `Dispose`.
- Toggle работает для обеих веток: растягивания в достаточно большую свободную область и teleport к соседу, если свободного места меньше 400×300.
- **Регрессии:** тесты проверяют второе нажатие после stretch и teleport, а также отсутствие устаревшего snapshot после удаления и повторной регистрации HWND.

### Win+Space: повторное foreground-событие не перемещает камеру

- **Было:** каждый `WindowFocused` перезаписывал единственный `_lastFocusedHWnd`. Когда системный flyout смены языка временно становился foreground, возврат к тому же окну приложения мог выглядеть как новое переключение и включать `FollowFocusedWindows` для ранее отведённого за экран окна. При запуске приложения начальный foreground также мог быть неизвестен координатору до первого события.
- **Стало:** `ForegroundCoordinator` получает текущее foreground-окно из `IWindowApi` при создании. `_lastFocusedHWnd` по-прежнему хранит фактическое системное foreground для прежней логики suppression, а `_lastTrackedFocusedHWnd` отдельно хранит последнее отслеживаемое окно. Неотслеживаемые shell surfaces не сбивают последнее tracked-окно; повторное событие для того же HWND не считается переходом фокуса. Состояние сбрасывается при минимизации, восстановлении и удалении окна, чтобы следующая реальная активация обрабатывалась.
- Повторные события того же tracked HWND игнорируются; реальный сменившийся HWND по-прежнему обновляет историю foreground для suppression.
- **Регрессии:** тесты покрывают повторный event после промежуточного untracked focus и foreground, который уже был активен во время старта координатора. Существующая проверка изменения `FollowFocusedWindows` переведена на реальные переходы между двумя окнами.

### Ctrl+Alt+W/A/S/D: альтернативные клавиши направленной навигации

- Сохранены `Ctrl+Alt+Left/Right/Up/Down`; дополнительно зарегистрированы `Ctrl+Alt+W/A/S/D` с тем же направлением: W — вверх, A — влево, S — вниз, D — вправо.
- Оба семейства поступают в существующий callback `NavigateHotkey` и затем используют `CanvasNavigator.Navigate` и `CanvasNavigation` cone-search; отдельный навигационный маршрут не создан. `OverviewManager`-стрелки, `Shift+Ctrl+Alt+Arrow` nudge и `Ctrl+Shift+Arrow` snap-stop не изменены.
- Для WASD назначены свободные WM_HOTKEY ID 55–58; регистрации снимаются вместе с остальными navigation hotkeys. Проверка уникальности ID дополнена проверкой карты «ID → направление».

### Фокус окна больше не двигает камеру по умолчанию

- **Было:** `TrayApp` безусловно включал `ForegroundCoordinator.ClusterAwareFocus`. Из-за этого обычный LMB, переводящий фокус на другое окно, мог центрировать камеру на нём даже тогда, когда окно уже было видно. Дополнительно `FollowFocusedWindows` включался по умолчанию; Win+Space мог передать foreground временной языковой/shell-поверхности, что при включённом follow-focus приводило к перемещению вида.
- **Стало:** кластерная focus-логика `ClusterAwareFocus`/`IsSameCluster` удалена из `ForegroundCoordinator`. Автопереход на focused window выключен по умолчанию (`FollowFocusedWindows=false`), включая config.ini, созданные более ранней версией с закомментированной настройкой. В стандартной конфигурации LMB и transient Win+Space focus больше не перемещают камеру; пользователь при желании может отдельно включить follow целиком невидимых окон в tray menu для активации через taskbar/Alt+Tab.
- Follow-focus доступен только как явный opt-in для полностью невидимых окон; видимые окна не перетаскивают камеру. MRU-превью и навигационные хоткеи остаются самостоятельными явными действиями.
- **Регрессии:** проверки default config и override для opt-in; переход фокуса между двумя видимыми окнами оставляет камеру на месте; цепочка foreground-событий двух off-screen HWND при выключенной настройке (модель языкового flyout) также не двигает камеру.

### Alt+ПКМ resize и верхний gap Alt+ЛКМ

- **Было:** при достижении минимального размера snap соседнего окна мог сдвинуть изменяемый край назад; отпускание ПКМ повторно применяло неснапнутый прямоугольник и запускало второй resize. Верхний край монитора выравнивался без стандартного зазора.
- **Стало:** минимальный размер блокирует дальнейший snap соответствующей оси; snap при resizing сохраняет противоположный край и не принимает размер меньше floor. По отпусканию resize больше не посылается повторный layout/resize — остается последняя геометрия, уже примененная во время движения.
- Alt+ЛКМ теперь ставит верх окна с `WindowSnap.GapPx` от верхней границы монитора, если курсор не касается верхней зоны. Касание курсором по-прежнему максимизирует окно до рабочей области; maximize сохраняет штатную геометрию и gap не добавляет.
- **Регрессии:** тесты на многократное движение указателя за минимальный размер, snap min-edge/top-edge с сохранением противоположной стороны, отсутствие второго resize на отпускании, верхний gap и отдельное сохранение maximize по mouse-poke.

## Удаление pseudo-fullscreen Ctrl+Alt+F (решение от 2026-12-19, подтверждено пользователем)

- Функция из шага 2.3 удалена как дубликат `Alt+M` (Fit на OS-focused окно): из `WindowLayoutActions` убраны `TogglePseudoFullscreen`, авто-выход по `CameraChanged`, `RestorePseudoFullscreen` и `BoundsFor`; `CanvasNavigator` больше не подписывается на хоткей.
- `IInputRouter`/`Win32InputRouter`/`FakeInputRouter`: событие `PseudoFullscreenHotkey` удалено. В `MessageWindow` id 25 выведен из эксплуатации (retired) — не назначен и не переиспользуется; Ctrl+Alt+E (ToggleCursorPan, шаг 5.2) получил новый id 59. Ids 26–29 (Shift+Ctrl+Alt+Arrows nudge) не изменены.
- `Tests\PseudoFullscreenTests.cs` (18 тестов) удалён вместе с функцией; базовая линия 621 → 603 passed, 0 failed/skipped.
- Решение зафиксировано по вопросу пользователя 2026-12-19: удаление намеренное и сохранено (не откат).

## Фаза 6 — IPC (Named Pipe) & CLI

### 6.1 — Чистый JSON line protocol и валидация

- Новый pure `IpcProtocol` в `Source\Core\IpcProtocol.cs` (System.Text.Json, NDJSON): records `IpcRequest(Command, Args)` и `IpcResponse(Ok, Data, Error)`. Никакого пайпа и UI — общий wire-слой для сервера (6.2) и CLI-клиента (6.3).
- 20 команд спецификации вынесены в `IpcProtocol.Commands` и валидируются через `IsKnownCommand`: `ping`, `state`, `focus`, `move`, `resize`, `fit`, `fill`, `fullscreen`, `nudge`, `pan`, `zoom`, `camera.set`, `bookmark.get`/`set`/`jump`/`move`, `rules.reload`, `suspend`, `restore`, `screenshot`. `suspend`/`restore` уже валидны на уровне протокола; диспетчер 6.2 ответит `not_implemented` до реализации 7.2 (константа `IpcProtocol.NotImplemented`).
- `TryParse`/`ParseRequest` не бросают исключений: битая или не-объектная строка, отсутствующий/нестроковый `command`, не-объектный `args` → `bad_request`; команда вне списка → `unknown_command`. Имена свойств сопоставляются регистронезависимо (DTO с `PropertyNameCaseInsensitive` — та же конвенция, что у `WindowPositionStore`/`WindowRulesStore`), а значения команд — точно (строчные буквы). `Args` — клонированный `JsonElement`, остаётся читаемым после возврата из метода.
- `SerializeResponse` выдаёт одну строку без завершающего перевода строки (фрейминг — забота вызывающего), `data`/`error` пропускаются при null; некорректный payload (например, неинициализированный `JsonElement`) деградирует в `{"ok":false,"error":"serialization_failed"}` вместо исключения в потоке пайпа.
- **Тесты:** +33 в `Tests\IpcProtocolTests.cs` (валидные/битые строки, валидация команд, таксономия ошибок, сериализация, гарантия «никогда не бросает», round-trip через wire). Итого **644 passed**, 0 failed/skipped.

### 6.2 — Сервер `NamedPipeServerStream` и диспетчер

- Новый `IpcServer` (`Source\Application\IpcServer.cs`): single-instance pipe (имя настраивается, по умолчанию `CanvasDesktop`, `PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly`), фоновый accept-loop; на соединение — ровно один ответ на строку запроса, UTF-8 без BOM. Исчезновение клиента в середине строки — не ошибка; баг обработчика отвечает `internal_error` и не роняет цикл; `Dispose` — отмена + ожидание ≤2с.
- Новый `IpcDispatcher` (`Source\Application\IpcDispatcher.cs`): всё, что трогает общее состояние, маршалируется в UI-поток через `SynchronizationContext`, захваченный в конструкторе (Program устанавливает WinForms-контекст — тот же паттерн, что у RawMouseInput), ожидание `ManualResetEventSlim` ≤2000мс; таймаут/неудачный post → `ui_unavailable`, исключение обработчика → `internal_error`; без контекста (тесты) — инлайн.
- Подключённые команды: `ping` (отвечает прямо из pipe-потока — liveness даже при занятом UI), `state` (camX/camY/zoom/число окон), `pan` (`Canvas.Pan`+`Commit`), `bookmark.get`/`set`/`jump` (общий `WindowPositionStore` + `WorkspaceManager.JumpToBookmark`; пропущенные координаты — текущая камера, имя по умолчанию «Bookmark {slot}»). Все остальные команды протокола отвечают `not_implemented`. Новые wire-коды: `not_found`, `ui_unavailable`, `internal_error`.
- Ловушка, найденная тестами: `JsonElement.TryGetInt32/TryGetDouble` БРОСАЮТ исключение на не-числовом значении (не возвращают false) — валидация аргументов сначала проверяет `ValueKind`.
- `IAppConfig.EnableIpc` (default true) гейтит ТОЛЬКО старт сервера — смена в config.ini требует перезапуска; обновлены `AppConfig` (свойство, парсинг, шаблон ini), `FakeAppConfig`, `AppConfigTests`. `TrayApp` создаёт сервер после `WorkspaceManager` и диспоузит первым при выходе.
- **Тесты:** +18 в `Tests\IpcServerTests.cs` — end-to-end через уникальный реальный pipe на каждый тест (ping, state, pan, bookmark set/get/jump/дефолты, битые слоты/координаты, unknown, malformed, not_implemented, порядок в одном соединении, последовательные соединения). Итого **662 passed**, 0 failed/skipped.

### 6.3 — CLI-клиент `--msg` и документация IPC

- Новый `MsgClient` (`Source\Application\MsgClient.cs`): режим `--msg <command> [jsonArgs]` срабатывает в самом начале `Program.Main` — ДО UI, mutex и трей-иконки, поэтому клиент никогда не конкурирует с single-instance и не показывает окно. `TryRun` ставит `Environment.ExitCode`; `Run` шлёт одну NDJSON-строку в pipe `CanvasDesktop` (`NamedPipeClientStream`, таймаут подключения 2000мс), печатает ответ в stdout и маппит исход в код возврата: **0** при `ok:true`, **1** при `ok:false` (любая ошибка сервера), **2** при ошибке соединения/аргументов/парсинга.
- Валидация аргументов на клиенте (`TryBuildRequestLine`): команда экранируется через `JsonSerializer.Serialize`; необязательный `jsonArgs` проверяется как JSON-объект — битые аргументы не уходят на сервер (exit 2), а неизвестная команда НАМЕРЕННО доходит до сервера (ответ `unknown_command`, exit 1).
- Ловушки, найденные тестами: `NamedPipeClientStream.ReadTimeout` БРОСАЕТ исключение («Timeouts are not supported on this stream») — читаем без таймаута, сервер всё равно отвечает на каждую строку (зависший UI деградирует в `ui_unavailable` за свои 2с). `StreamWriter`/`StreamReader` поверх pipe обязаны быть `leaveOpen: true` — иначе диспоуз ридера закрывает pipe и диспоуз райтера кидает «Cannot access a closed pipe» уже ПОСЛЕ печати ответа.
- Новая `docs\ipc.md` (английский, конвенция docs/): гейт `EnableIpc` + перезапуск, NDJSON-транспорт, single-instance оговорка, использование CLI + таблица кодов возврата, wire-формат, таблица кодов ошибок, честная таблица статуса каждой из 20 команд (реализованные vs `not_implemented`), примеры экранирования для cmd.exe (обратный слэш), PowerShell 5.1 и 7.3+, AutoHotkey v2 через `WScript.Shell` (`.Run` для кода возврата, `.Exec` + `StdOut.ReadAll()` для JSON).
- **Тесты:** +15 в `Tests\MsgClientTests.cs` (гейтинг `TryRun`, построение строки запроса вкл. битые/не-объектные аргументы и неверное число аргументов, e2e через реальный pipe: ping, unknown, not_implemented, pan, bookmark.set+jump, отсутствие сервера exit 2, аргументные ошибки не подключаются). Итого **677 passed**, 0 failed/skipped.

## Фаза 7 — Suspend & Session Restore

### 7.1 — Чистый `SessionStore` для suspended-окон

- Новый `Source\Core\SessionStore.cs` (pure, без Win32): `SuspendedWindowEntry(Pid, ExePath, Title, Rect, SnapshotPath = null)` — позиционная record; вложенный `WindowRect` нормально round-trip-ится через System.Text.Json. `SessionStore(string? directory = null)` по умолчанию пишет `session.json` рядом с `config.ini` — полностью ОТДЕЛЬНО от `window_positions.json` (AD-HOC #16 не тронут).
- Атомарная запись по спецификации: `session.json.tmp` + `File.Move(..., overwrite: true)` — краш посередине записи оставляет предыдущую сессию нетронутой. `Load` при битом JSON сохраняет последние валидные записи (конвенция `WindowPositionStore`), фильтрует записи без exe-пути.
- `Add` ключуется на PID (повторный suspend одного процесса заменяет запись), `Remove(pid)` — с автоматическим сохранением; 7.2 будет удалять PNG в паре с ним.
- `TryMatchDiscovered(pid, exePath, title)` — три уровня специфичности: записанный PID (только pid > 0 — для relaunch-режима, где сервис помнит новый pid запущенного им процесса), затем exe+title (путь без учёта регистра, точное совпадение заголовка), затем голый exe — чтобы ушедший заголовок всё равно находил запись.
- `IAppConfig.RestoreWindowsMode` (`off`/`placeholders`/`relaunch`, case-insensitive, нераспознанное → `off` — зеркалирует парсинг `WindowPlacement`) и `SuspendOnClose` (default false); обновлены `AppConfig` (свойство, `ParseRestoreWindowsMode`, шаблон ini), `FakeAppConfig`, `AppConfigTests`.
- **Тесты:** +18 в `Tests\SessionStoreTests.cs` (round-trip всех полей incl. вложенный rect и snapshot, битый JSON, свойства в нижнем регистре, атомарность — не остаётся .tmp, создание каталога, замена по PID, порядок вставки, remove, все уровни матчинга) + 7 кейсов теории RestoreWindowsMode. Итого **702 passed**, 0 failed/skipped.

### 7.2 — Snapshot-захват, suspend- и restore-сервис

- Новый `Source\System\WindowSnapshotCapture.cs`: `ISnapshotCapture` + реализация на `PrintWindow(PW_RENDERFULLCONTENT=2)` — снапшот DWM-композитного окна в 32bpp-битмап → PNG-байты; любой сбой (нулевой rect, HDC, исключение) → `null`. Новый `Source\System\ProcessLauncher.cs`: `IProcessLauncher` на `Process.Start(UseShellExecute=true)`, catch → `null`. Обе абстракции внедряемы — тесты не спавнят реальные процессы и не трогают реальные окна.
- Новый `IWindowApi.GetProcessExePath(uint pid)` — полный путь `Process.MainModule.FileName` (catch → `null`): exe из `GetProcessInfo` — голое имя файла, а relaunch нужен полный путь. Обновлены `Win32WindowApi` и `FakeWindowApi` (`ExePaths`).
- `SessionStore.ReplacePid(oldPid, newPid)` — переключивает запись на процесс, который запустила служба (точность PID-уровня в relaunch-режиме).
- Новый `Source\Application\SuspendService.cs`: `SuspendWindow` снимает PNG **до** вежливого закрытия, а при отказе close (UIPI) не пишет ничего — ни фантомной записи, ни осиротевшего PNG; PNG лежит в `snapshots\{pid}_{unixms}.png`. `SuspendTrackedWindows` пропускает `PinnedToScreen` и Fixed-widget окна. `ConsumeMatch` гейтится `RestoreWindowsMode != "off"` и при матче удаляет запись + PNG. `RestoreStartup` (только relaunch): exe не найден → запись ОСТАЁТСЯ, Fixed-widget пропускается, запущенный pid переключивается через `ReplacePid`, незапускаемые записи не трогаются (транзиентный сбой не уничтожает данные). Явные `Restore`/`RestoreAll` не гейтятся режимом и виджетом и выбрасывают запись + PNG, если exe незпускаем. `SuspendFrontWindow` — фронт-окно, `not_found`, если оно не трэкается.
- `WindowManager` получил опциональный ctor-хук `Func<IntPtr, WindowRect?>? sessionRestore`: `DiscoverNewWindows` сажает сматченное окно на сохранённый screen-rect (с сохранением консистентности `_lastScreen`) **раньше** fallback-а на #16 `RestoreSavedPosition` — только для окон с session-матчем, #16 не тронут.
- `IpcDispatcher` теперь требует 4-й аргумент `SuspendService`: `suspend` → front-most трэкаемое окно; `restore` → опциональный int `pid` (`bad_request` на не-int, `not_found` на неизвестный pid, `data.restored` = число запущенных; без pid — все записи). `TrayApp`: `RestoreStartup()` до первой discovery и на выходе при `SuspendOnClose=true` — suspend трэкаемых окон **до** того, как `Reset` вернёт их на мониторы.
- `Docs\ipc.md`: строки suspend/restore → implemented с реальными аргументами/результатами; добавлены CLI-примеры.
- **Тесты:** +19 в `Tests\SuspendServiceTests.cs` (record+close+PNG, провал/исключение захвата, отказ close, правила skips для tracked, гейтинг и tiers ConsumeMatch, landing-rect через реальный `DiscoverNewWindows`, relaunch/rekey/widget/exe-not-found у RestoreStartup, семантика Restore/RestoreAll/Delete, SuspendFrontWindow) + 7 в `IpcServerTests` (wiring suspend/restore, вкл. pid-варианты) + 2 в `SessionStoreTests` (ReplacePid) + `Tests\FakeSessionServices.cs`. Retarget: `IpcServerTests.UnwiredCommands` — из него убраны suspend/restore (обе теперь wired; легитимная смена спеки, зафиксирована в трекере). Итого **730 passed**, 0 failed/skipped.

### 7.3 — Интерактивные ghost-карточки suspended-окон в overview

- Рендер ушёл в per-pass шейдер `GridRenderer`, а НЕ в `OverviewThumbnails` (спека писала «OverviewOverlay/OverviewThumbnails»): DWM-трэклнул нельзя — у suspended-окна нет HWND, регистрировать нечего. `OverviewThumbnails` не тронут.
- Новый `Source\Overlays\Overview\OverviewGhostList.cs` (pure): `Ghost(Pid, World, Title, SnapshotPath)` на запись; `Refresh(entries, screenToWorld)` с внедряемым преобразованием rect-ов; world-space `HitTest` (первое совпадение в порядке списка,inclusive-края — та же семантика, что у `OverviewWindowList.HitTest`); `IndexOfPid`, `Clear`.
- Новый `Source\Overlays\Overview\GhostCardComposer.cs`: карта композитится ОДИН раз на CPU через GDI+ — snapshot-PNG из `SnapshotPath`, растянутый в image-зону 512×300 (отсутствующий/битый файл → плоский fallback-тон), нижняя полоса 84px: заголовок (обрезка с "...") и подсказка "Left-click restore | Right/Middle-click remove". Кэш `byte[]` на PID с `Invalidate`/`Retain`/`Clear`; любой сбой деградирует в fallback-карту или null — превью не должно ронять overview. Текст живёт в текстуре, поэтому glyph-атлас не нужен и кириллица в заголовках работает.
- `GridRenderer`: новый structured-буфер `ghosts` (t4; пять голых float-ов x0,y0,x1,y1,slot — stride 20 без неоднозначности выравнивания), атлас-карты `Texture2D` 2048×1536 (4×4 слота по 512×384) + linear-сэмплер с clamp (t5/s0), очередь загрузок `SetGhostCard(slot, bgra)` с UI-потока, загружаемая в атлас в `RenderFrame` (паттерн icon-атласа миникарты), `SetGhostVisuals(GhostVisual[])`. Шейдер: карта — rounded-rect SDF (`sdfRoundedRect` скопирован с миникарты), сэмпл атласа с half-texel inset, блендинг с альфой 0.85 + голубая рамка, вклад в `visualAlpha`; `ghostCount` занял бывший слот `_pad2` в cbuffer (раскладка не менялась). Атлас/SRV/сэмплер/буфер диспоузятся в `Dispose()`.
- `OverviewManager`: опциональный 8-й параметр конструктора `SuspendService? suspend` (TrayApp передаёт `_suspend`). Карты рисуются только в Zooming — Panning клико-сквозной и без сетки. Таймер 500ms поллит pid-сигнатуру записей, пока Zooming открыт: re-key после restore, delete, потребление после relaunch и внешний IPC `suspend` замечаются без событий, которыми менеджер не владеет. `PushGhostVisuals` конвертит сохранённый screen-rect через `_mainCanvas.ScreenToWorld`/`ScreenToWorldSize` — то же преобразование, на котором садится `ConsumeMatch`, — и пушит карты и прямоугольники во все passes, подрезая кэш карт. `HandleMouseDown` хит-тестит ghost-ы ДО живых окон: ЛКМ → `Restore(pid)`; ПКМ/СКМ → `Delete(pid)` + инвалидация карты. Смена режима / hide / смена топологии дисплеев чистит карты и сбрасывает сигнатуру (свежие passes = свежий атлас); `Dispose` стопает таймер и чистит кэш композера.
- **Тесты:** +9 в `Tests\OverviewGhostListTests.cs` (сборка/замена/hit incl. краёв и перекрытий/IndexOfPid/Clear), +9 в `Tests\GhostCardComposerTests.cs` (настоящие PNG во временном каталоге: размер, пиксели красного/синего на карте, fallback для null/missing/corrupt, длинные и пустые заголовки, кэш через `Assert.Same`/`NotSame`, Retain, Clear), +2 в `Tests\GridRendererTests.cs` (SetGhostVisuals null/empty; SetGhostCard инертен до Initialize). Существующий `CompileShaders`-тест перекомпилирует изменённый исходник шейдера. Итого **750 passed**, 0 failed/skipped.

### 8.1 — Мониторные контуры, пины закладок и маркер Home в overview

- Новый `Source\Core\OverlayMarkerProjector.cs` (pure): `MarkerCamera(CamX, CamY, Zoom, PassOffX, PassOffY)`, `MarkerRect`, `MarkerPoint` + статический проектор, зеркалящий отображение grid-шейдера `screenPos = (world - cam) * zoom - passOff`: `Project` (сырая формула), `MonitorOutlines` (прямоугольник на экран в порядке `IScreens.AllBounds` — экраны левее основного несут отрицательные координаты, проекция обрабатывает их без спецслучаев), `BookmarkPins` (порядок по slot-ключам, нечисловые — в конце; используются только X/Y — zoom закладки есть состояние камеры, а не геометрии), `ProjectHome`.
- `GridRenderer`: два новых structured-буфера — `outlines` (t6; left/top/right/bottom, stride 16 — тот же visual-stride через `CreateVisualBuffer`, capacity 16) и `markers` (t7; x/y/kind, stride 12, capacity 32). В cbuffer `_pad3` заменён на `markerCount` + `outlineCount` (C#-структура округляется до кратности 16 в `CreateConstantBuffer`). Шейдер: 1px прямоугольники контуров мониторов в экранном пространстве (box-SDF) плюс точки-маркеры — kind 0 янтарное кольцо с точкой в центре (пин закладки), kind 1 голубой крестовина Home (лучи ±12px и маленькое кольцо); оба дают вклад в `visualAlpha`. `SetMarkerVisuals(outlines, pins, home)` клампит по capacity и дописывает Home после пинов; в условие отрисовки и привязки SRV (t6/t7 только при count > 0) добавлены оба счётчика. Диспоуз в `Dispose()`.
- `OverviewManager`: опциональный 9-й параметр конструктора `WindowPositionStore? positions` (TrayApp передаёт `positionsStore`). `SyncMarkerProjection()` перепроецирует маркеры для каждого pass-а (камера overview + origin pass-а `OriginX/OriginY`) — вызывается из всех четырёх путей смены камеры (`SyncCamera`, `NavigateToSelected`, pan-drag, колесо зума), из `ApplyConfig` (первичный пуш в обоих режимах) и из таймера 500ms (переименован из `_ghostTimer`: теперь поллит ghost-ы И перепроецирует маркеры, потому что хоткеи и IPC пишут закладки и Home прямо в стор, а событий менеджер не получает). `HideInternal` чистит маркеры, как и ghost-ы.
- **Тесты:** +12 в `Tests\OverlayMarkerProjectorTests.cs` (тождественная проекция, zoom+камера+passOff, мульти-монитор с отрицательными координатами, масштабирование зумом, вычитание passOff, пустые списки, порядок slot-ов, игнор сохранённого zoom, нечисловой ключ в конце, Home под камерой), +1 в `Tests\GridRendererTests.cs` (SetMarkerVisuals null/переполнение). Существующий `CompileShaders`-тест перекомпилирует изменённый исходник шейдера. Итого **763 passed**, 0 failed/skipped.

### 8.2 — Опциональный WorkerW-хост бесконечного canvas-обоев

- Новый `Source\Application\DesktopWallpaperHost.cs`, гейт на старте через `EnableInfiniteWallpaper` (TrayApp — семантика перезапуска, как у `EnableIpc`). `TryStart`: `FindWindow("Progman")` → снапшоты top-level окон (handle/class/parent) → `SendMessage(Progman, 0x052C, 0, 0)` → снапшоты снова → чистый локатор выбирает WorkerW, появившийся из сообщения (classic sibling-раскладка и Win11 24H2+ child-раскладка обрабатываются одним diff-правилом; иначе любой существующий WorkerW; ничего — лог + безопасное отключение). Host-окно: borderless Form (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, ShowWithoutActivation) с принудительным HWND до `SetParent` в WorkerW и `SetWindowPos` в HWND_BOTTOM (1) по границам WorkerW — за иконками, когда Shell_DefView лежит в том же WorkerW (24H2+). Per-instance `GridRenderer`: `dot_grid` — дефолтная сетка; `tile` — картинка `WallpaperImagePath` грузится Dynamic-текстурой через UI-thread очередь (сэмплер Wrap/Mirror по `WallpaperMirrorTile`), сэмплируется в world-пространстве (новая ветка шейдера `wallpaperMode == 1`, t8/s1); `shader` — компиляция `WallpaperShaderPath` (`Compiler.Compile(source, "PSMain", "", "ps_5_0")`) и подмена пиксельного шейдера. Отсутствующий файл/битая картинка/провал компиляции → строка в `canvas_debug.log` + откат на dot grid. `Canvas.CameraChanged` → `UpdateCamera`: обои панорамируются и зумятся вместе с миром. `Dispose`: отписка, Stop+Dispose грида (текстура/сэмплер/внешний PS уничтожаются), закрытие переродованного Form — WorkerW принадлежит шеллу и остаётся, рабочий стол возвращается как был. Каждый путь провала логируется и возвращает false — tray-приложение из-за обоев не умирает.
- Новый `Source\Core\WallpaperSupport.cs` (pure): `WallpaperWorkerLocator.Locate(before, after)` и `WallpaperPathResolver.Resolve(configured, configDir)` (абсолютный — как есть, относительный — от каталога конфига, отсутствующий/пустой — null).
- `GridRenderer`: в cbuffer добавлены `tileW/tileH` (float) и `wallpaperMode` (int; структура округляется до кратности 16 в `CreateConstantBuffer`); `wallpaperTex` t8 + `wallpaperSampler` s1; очередь job-ов вычитывается `DrainWallpaperJobs` в `RenderFrame` (паттерн ghost-карт); условие отрисовки и привязки SRV/сэмплера расширены для режимов 1/2; wallpaper-ресурсы диспоузятся в `Dispose()`.
- `NativeMethods.txt`: + `SetParent` (манифест CsWin32 явный — без строки API не генерится).
- **Тесты:** +13 в `Tests\WallpaperSupportTests.cs` (локатор: spawnнутый WorkerW приоритетнее, fallback на существующий, ничего → null, регистр класса значим, первый из нескольких, spawnнутый побеждает ранний существующий; резолвер: абсолютный, относительный, отсутствующий, пустой/пробелы, трим), +9 в `Tests\AppConfigTests.cs` (теория WallpaperMode incl. регистр и нераспознанное → dot_grid, трим путей и пустые дефолты, расширены default/override-тесты), +1 в `Tests\GridRendererTests.cs` (wallpaper-сеттеры до Initialize игнорируют невалидный ввод). Существующий `CompileShaders`-тест перекомпилирует изменённый исходник шейдера. Итого **786 passed**, 0 failed/skipped.

### 8.3 — Плавный зум с якорем на курсоре и порог клика

- Новый `Source\Core\ZoomAnimationAnchor.cs` (pure, пассивный как `CameraAnimator`): `Start(currentZoom, targetZoom, якорь-мир, курсор-вирт, min, max, durationMs)` клампит оба конца зума, same-zoom-прогон — no-op, повторный вызов в полёте корректно рестартует с достигнутого зума; `Tick()` возвращает `ZoomFrame(X, Y, Zoom)` — геометрическая интерполяция `start * (target/start)^easeOutCubic(t)` (равные отношения зумов ощущаются как равные дельты колеса), математика камеры идентична `OverviewCamera.ZoomToCursor` (`X = anchorWorld - cursorVirtual / zoom`) — точка-якорь остаётся под курсором каждый кадр; последний вызов отдаёт точно целевой кадр и останавливает анимацию; `Cancel()` в полёте оставляет достигнутое состояние; длительность клампится ≥ 1мс.
- `OverviewCamera`: чистая формула вынесена в `ZoomAfterNotches(notches)` — `ZoomToCursor` теперь вызывает её, поведение байт-в-байт то же, существующие `OverviewCameraTests` не тронуты.
- `OverviewManager`: `_zoomAnchor` + таймер 16мс `_zoomAnimTimer`. Колесо больше не применяет зум мгновенно — оно считает цель через `ZoomAfterNotches` и ретаргетит анимацию с якорем (быстрые события стакаются: каждый `Start` рестартует с текущего зума и свежим якорем курсора); `OnZoomAnimTick` применяет `SetTo` + `UpdateCamera` по всем pass-ам + `SyncMarkerProjection` + `Reconcile` и сам останавливается, когда якорь вернул null. `HandleMouseUp` детектит стационарный клик (≤ 4px от `_dragStartVx/Vy`, не cluster-drag): ниже `_appConfig.ZoomClickThreshold` та же анимация ведёт зум к 1.0 с мировым центром clicked-окна, закреплённым под центром pass-а — прогон завершается центрированным окном на зуме 1.0, overview остаётся открытым; drag, взведённый mouse-down, по-прежнему применяется, а при/выше порога клик остаётся drag-only как раньше. `HideInternal` останавливает таймер и cancелит якорь; `Dispose` — stop/dispose.
- `IAppConfig.ZoomClickThreshold` (double, default 0.5) + новый internal-хелпер `AppConfig.GetDouble` (тот же контракт «мусор → дефолт», что у `GetInt`), закомментированная строка в шаблоне config.ini, свойство в `FakeAppConfig`. `OverviewMode` не тронут.
- **Тесты:** +10 в `Tests\ZoomAnimationAnchorTests.cs` (нет старта / same-zoom no-op, клампы концов, геометрическая интерполяция с точным завершением, пиннинг якоря каждый кадр через обратное отображение, промежуточные кадры вне диапазона, ретаргет в полёте, cancel, кламп нулевой длительности, SystemClock по умолчанию), +6 в `Tests\AppConfigTests.cs` (default/override расширены `ZoomClickThreshold`, теория парсинга/трим/мусор/пусто, факт `GetDouble`). `OverviewCameraTests` прошли без изменений. Итого **801 passed**, 0 failed/skipped.

## Итоговая проверка и коммиты

- xUnit: **551 до фаз 3–4 → 596 после фаз и аудита → 609 после 5.1 → 614 после первых регрессионных исправлений → 615 после отключения unsolicited focus-pan → 619 после первого исправления resize/snap → 621 после исправления верхнего gap → 603 после удаления pseudo-fullscreen → 611 после 5.2 → 644 после 6.1 → 662 после 6.2 → 677 после 6.3 → 702 после 7.1 → 730 после 7.2 → 750 после 7.3 → 763 после 8.1 → 786 после 8.2 → 801 после 8.3**; финально 0 failed, 0 skipped.
- `dotnet build --nologo -v q`: финальная проверка успешна, 0 предупреждений и 0 ошибок.
- Коммиты по этапам: `8eeb458` (3.1), `a32d91b` (3.2), `0435a29` (3.3), `f533772` (4.1), `125ecfc` (4.2), `eafc2d6` (4.3), `c73cde5` (аудит), `9d21c43` (5.1 EdgePanController), `e91964b` (повторный Shift+Alt+MMB, первичная защита Win+Space, WASD), `d44dcfc` (отключение unsolicited camera movement при focus), `2684774` (ограничение resize и верхний gap), `a93c062` (docs: решение об удалении PFS + хэши 3.1–5.1), `b2158db` (удаление pseudo-fullscreen), `0337cc1` (5.2 edge pan wiring), `0f856b9` (6.1 чистый IpcProtocol), `fdcda5b` (6.2 сервер и диспетчер), `fa831a4` (6.3 CLI-клиент --msg), `34641ff` (7.1 чистый SessionStore), `d3d35c3` (7.2 snapshot/suspend/restore сервис), `2ee0f51` (7.3 ghost-карточки suspended-окон), `6727b28` (8.1 мониторные контуры, пины закладок, маркер Home), `bf36099` (8.2 опциональный WorkerW-хост обоев), этот коммит (8.3 плавный зум с якорем на курсоре и порог клика).
