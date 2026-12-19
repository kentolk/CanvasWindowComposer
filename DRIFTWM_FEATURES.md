# DriftWM — справка по возможностям, конфигам и хоткеям

Ветка `feat/driftwm-parity`. Документ описывает ТОЛЬКО то, что реально существует
в этой ветке и прошло сборку + xUnit (базовая линия: **876 тестов, 0 failed/skipped,
2026-12-19**). Ничего из roadmap-шагов 11–26 он не обещает — они ещё не реализованы.

Связанные документы:
- `DRIFTWM_PROGRESS.md` — трекер шагов, результаты и Manual Checks (первоисточник).
- `changes.md` — хронология изменений по фазам.
- `docs\ipc.md` — полный протокол IPC и CLI `--msg`.

## Краткий обзор того, что есть

- **Панорамирование канваса**: Alt+СКМ-драг, edge-pan (тумблер Ctrl+Alt+E,
  `EnableCursorPan`), прокрутка канваса при перетаскивании окна за край экрана
  (работает даже при выключенном edge-pan).
- **Overview (Alt+Q)**: DWM-миниатюры окон и рабочего стола, стрелочная
  навигация, кластерный фильтр `C`, F15-close, ghost-карточки усыплённых окон,
  маркеры мониторов/закладок/Home (шаг 8.1), hold-and-dive: удержание Alt+Q
  ныряет в цель под курсором — окно, ghost, закладку, Working Space или
  пустую точку при zoom 1.0 (`EnableHoldAndDive`, шаг 15).
- **Zoom**: плавный колесный zoom с якорем под курсором (шаг 8.3),
  click-to-zoom (`ZoomClickThreshold`).
- **Жесты окон**: Alt+ЛКМ-драг с live-snap, Alt+ПКМ-resize, Shift+Alt-кластеры,
  nudge, snap-stop, направленная навигация (Ctrl+Alt+стрелки/WASD), MRU-цикл.
- **Закладки, Home, anchors** (шаг 3.1), **Working Spaces** (5 зон,
  Shift+Alt+1–5, конфиг `Workspace1..5`), **сеточное размещение** (Ctrl+Alt+G,
  `AutoGridNewWindows`), **hold-to-peek** (шаг 16): удержание Alt+1–9 дольше
  `PeekHoldDelayMs` плавно показывает позицию закладки и автоматически
  возвращается при отпускании; `Ctrl+Alt+O` — то же для окна, выбранного в
  поиске (всё под `EnableHoldToPeek`).
- **Единый fuzzy-лаунчер** (шаг 14): `Alt+S` / `Ctrl+Alt+L` — один оверлей
  ранжирует открытые окна (иконка процесса + pin), ghost-окна (Enter
  возвращает приложение), закладки, Working Spaces, anchors, ярлыки меню
  «Пуск» (фоновая индексация) и быстрые команды холста (`Arrange Grid`,
  `Refresh`, `Suspend Front`, `Toggle Edge Pan`, `Add Portal`, `Toggle EcoQoS`,
  `Exit`).
  Префиксы: `@` — только окна, `:` — места, `>` — команды + запуск
  произвольной строки (`Run: ...`). Флаг `EnableFuzzyLauncher` (по умолчанию
  true); при `false` Alt+S работает как прежний поиск по окнам.
- **Живые DWM-порталы (PiP)** (шаг 18): `Ctrl+Alt+P` над окном —
  borderless-оверлей с живым превью окна (`DwmRegisterThumbnail`, нативный
  FPS) в правом нижнем углу основного монитора. Перетаскивание, ресайз за
  край, прилипание к углам монитора (5px), двойной клик — плавный перелёт
  камеры к реальному окну, СКМ/«×» — закрыть только портал; автозакрытие при
  уничтожении источника. Не перехватывает фокус, не виден в Alt+Tab. Точки
  входа также: лаунчер (`Add Portal`) и IPC `portal.add`/`portal.remove`.
- **Тихий экорежим (EcoQoS)** (шаг 20): процесс, у которого ВСЕ отслеживаемые
  окна дольше `EcoQosDelaySec` секунд вне всех мониторов, уходит в экономию
  (exec-speed throttle); защита — foreground, pinned/`Fixed`, `ecoQosExclude`,
  белый список, системные процессы, звук (шаг 17). Выход из приложения и
  выключение флага восстанавливают все процессы. Входы: лаунчер
  (`Toggle EcoQoS`), IPC `eco.status`/`eco.toggle`.
- **Подсветка звука** (шаг 17): процесс, который звучит прямо сейчас
  (`EnableAudioHighlight`), даёт окну мягкую пульсирующую рамку в overview и
  пульсирующую точку в миникарте; гистерезис 800/1200 мс не даёт мигать на
  паузах; звучащие процессы никогда не троттлятся EcoQoS.
- **Сцены рабочего пространства** (шаг 22): сохранённая раскладка — камера,
  прямоугольники всех окон (с слотом Working Space), списки запуска и мягкого
  усыпления; переключение из меню трея, fuzzy-лаунчера (`Scene: <имя>`) и IPC
  `scene.save/load/list/delete`. Окна за пределами явного списка усыпления не
  закрываются никогда; отсутствующий exe спокойно пропускается с записью в лог.
- **Автоматизация** (шаг 23): правила «событие → действия» в
  `automation_rules.json` с горячей перезагрузкой (`FileSystemWatcher` +
  IPC `rules.reload`). Триггеры: регистрация/фокус/уничтожение окна, смена
  виртуального рабочего стола, вход/выход из полноэкранного режима, старт/стоп
  звука, простой пользователя. Действия: перенос в рабочую зону или на
  монитор, закладка, сцена, EcoQoS, временное отключение затемнения
  неактивных окон, пауза edge-pan, запуск/усыпление приложения, внутренняя
  команда. Защита от циклов: cooldown на правило и лимит глубины цепочки (3).
- **Автопрофили топологии мониторов** (шаг 24): смена конфигурации мониторов
  (`SystemEvents.DisplaySettingsChanged`, стабилизация 1.2s) сохраняет
  снимок камеры и раскладки старой топологии; при возврате восстанавливается
  сохранённая раскладка и камера, при отсутствии профиля окна, полностью
  ушедшие за видимую область, мягко подтягиваются обратно. Pinned-окна и
  частично видимые окна не двигаются.
- **Сессия** (шаги 7.1–7.3): усыпление окон при выходе, PNG-снимки,
  ghost-карточки, перезапуск (`RestoreWindowsMode`).
- **Миникарт** (шаг 9.3): мониторы, закладки, Home, кластеры, призраки,
  интерактивный режим (тумблер в трее).
- **Бесконечные обои** (шаг 8.2): `dot_grid` / `tile` / `shader` в WorkerW.
- **Правила окон** `window_rules.json`: passthrough, pinned, widget,
  геометрия, opacity, minimal-border, placement.
- **Персистентность**: позиции окон, закладки, Home и anchors в
  `window_positions.json` (#16); возврат off-screen окон на мониторы при выходе (#17).
- **IPC**: named pipe + CLI `--msg` (шаги 6.1–6.3, 7.x, 18, 20, 25 — весь протокол + eco).
- **Прочее из фаз 9.1–9.2**: `UnfocusedOpacity`, `FocusFollowsMouse`,
  `borderMode: minimal`.

---

## 1. Файлы и где что хранится

Каталог конфигов: `%APPDATA%\CanvasWindowComposer\`
(`AppConfig.ConfigDir`; создаётся автоматически).

| Файл | Что хранит |
|---|---|
| `config.ini` | Все настройки (см. раздел 2). Создаётся при первом запуске. |
| `window_positions.json` | Позиции окон, **закладки**, Home, PreviousBeforeHome, anchors. |
| `window_rules.json` | Пер-оконные правила (см. раздел 3). |
| `session.json` | Усыплённые окна (см. ниже). |
| `scenes.json` | Сцены рабочего пространства (шаг 22): имя, камера, окна, списки запуска/усыпления. |
| `automation_rules.json` | Правила автоматизации (шаг 23): триггеры, условия process/title, cooldown, действия. |
| `snapshots\` | PNG-снимки усыплённых окон. |

Лог `canvas_debug.log` лежит рядом с `.exe` (в `bin\...`), а не в каталоге
конфигов.

**Честное замечание про `bookmarks.json`:** отдельного файла
`bookmarks.json` в проекте НЕТ (упоминания в старых заметках — это те же
закладки). Закладки, Home и anchors сериализуются внутри
`window_positions.json` (`WindowPositionStore.PersistedData`).

### 1.1. `window_positions.json`

Два тира ключей позиций: `"process|title"` (основной) и `"process"` (fallback,
проверяется вторым). Позиции — в мировых координатах канваса.

```json
{
  "Positions": {
    "chrome.exe|New Tab - Google Chrome": { "X": 100, "Y": 200, "W": 1200, "H": 800 },
    "notepad.exe": { "X": 50, "Y": 50, "W": 600, "H": 400 }
  },
  "Bookmarks": {
    "1": { "Name": "Docs", "X": 800, "Y": 600, "Zoom": 1.0 },
    "2": { "Name": "Chat", "X": -1920, "Y": 0, "Zoom": 0.8 }
  },
  "Home": { "Name": "Home", "X": 0, "Y": 0, "Zoom": 1.0 },
  "PreviousBeforeHome": null,
  "Anchors": [ { "Id": "anchor-1", "Name": "Docs", "X": 2200, "Y": -300 } ]
}
```

- Ключи закладок — строки `"1"`–`"9"`; пустое имя или неверный ключ отклоняются.
- `PreviousBeforeHome` — точка камеры перед последним Home-toggle (Alt+A
  переключает Home ↔ Previous).
- `Anchors` — невидимые точки навигации (Id, Name, X, Y); подаются в
  направленный поиск `Ctrl+Alt+стрелки`. UI для создания anchors в приложении
  пока нет — хранилище и загрузка существуют.
- Битый JSON или ошибка чтения не роняют приложение; старый формат словаря
  позиций загружается обратно совместимо.

### 1.2. `session.json`

Массив записей (пишется атомарно: `.tmp` + `File.Move(overwrite)`):

```json
[
  {
    "Pid": 12345,
    "ExePath": "C:\\Program Files\\Example\\example.exe",
    "Title": "Example",
    "Rect": { "X": 0, "Y": 0, "W": 800, "H": 600 },
    "SnapshotPath": "C:\\Users\\...\\AppData\\Roaming\\CanvasWindowComposer\\snapshots\\12345.png"
  }
]
```

- `Add` ключует по PID — повторное усыпление одного процесса заменяет запись.
- Совпадение найденного окна с записью: точный PID (relaunch-режим знает новый
  PID) → exe+title → только exe (путь регистронезависим, title точный).
- `SuspendOnClose=true` — запись + вежливый `WM_CLOSE` при выходе из трея;
  `RestoreWindowsMode`: `off` | `placeholders` (ghost-карточки) | `relaunch`.

---

## 2. `config.ini` — все ключи

Секция `[CanvasWindowComposer]`. Горячая перезагрузка через
`FileSystemWatcher` с debounce 200 мс; ключи по умолчанию закомментированы в
шаблоне. **Требуют перезапуска приложения**: `EnableIpc`, `EnableInfiniteWallpaper`.

| Ключ | По умолчанию | Назначение |
|---|---|---|
| `DisableSearch` | `false` | Отключает Alt+S (поиск окон). |
| `DisableAltPan` | `false` | Отключает Alt+СКМ-панорамирование над окнами. |
| `DisableGreedyDraw` | `true` | При `false` off-screen окна обрезаются через `SetWindowRgn` и притягиваются к краю экрана (Alt-Tab и таскбар-миниатюры работают за счёт производительности). При аварийном завершении обрезка может остаться — «серые» окна; `true` (по умолчанию) этого не делает. |
| `ShowScreenFixedWindowsDuringPan` | `true` | Показывать pinned/maximized/screen-fixed панели во время панорамирования. |
| `DisableMouseCurve` | `false` | `true` = сырые HID-дельты панорамирования без кривой ускорения Windows. |
| `DisableZoomHotkey` | `false` | Отключает Alt+Q (overview остаётся доступен через панорамирование). |
| `EnableHoldAndDive` | `false` | Hold-and-dive (шаг 15): удержание Alt+Q дольше 180ms ныряет в цель под курсором; короткий тап — обычный toggle. Требует Alt+Q (`DisableZoomHotkey=false`). Hot reload. |
| `EnableHoldToPeek` | `false` | Hold-to-peek (шаг 16): удержание Alt+1–9 дольше порога — превью позиции закладки с автовозвратом при отпускании; короткий тап — обычный прыжок. `Ctrl+Alt+O` — превью выбранного окна в поиске. Колесо/пан/клик во время peek делают его постоянным; Esc — возврат. Hot reload. |
| `PeekHoldDelayMs` | `220` | Порог удержания для hold-to-peek, мс. Кламп 50–2000. Читается только при `EnableHoldToPeek=true`. |
| `GridColumns` | `3` | Колонки сетки для Ctrl+Alt+G. Кламп 1–32. Каждая ячейка — рабочая область одного монитора. |
| `EnableDragEdgeNavigation` | `false` | Опционально: удержание ЛКМ у края экрана переходит к следующему окну (для перетаскивания файлов в off-screen окно). Срабатывает и при любом другом удержании у края — чужой drag отсюда не виден. |
| `AutoGridNewWindows` | `true` | Новые окна падают в следующую свободную ячейку, только если канвас уже сетка. Диалоги и fixed-size окна не автопланируются. |
| `FollowFocusedWindows` | `false` | Опционально: камера едет к полностью off-screen окну после клика по таскбару/Alt-Tab. Обычные клики и Win+Space камеру не двигают. |
| `EnableCursorPan` | `false` | Edge-pan: курсор у края (4px) непрерывно панорамирует (~120 Hz, ~900 px/s). Тумблер — Ctrl+Alt+E. При `false` drag за край всё равно скроллит канвас. |
| `EnableFuzzyLauncher` | `true` | Единый fuzzy-лаунчер (шаг 14): расширенный `Alt+S` + хоткей `Ctrl+Alt+L`. При `false` поиск остаётся оконным. Hot reload. |
| `EnableIpc` | `true` | Named pipe `\\.\pipe\CanvasDesktop` + CLI `--msg`. **Перезапуск** для смены. |
| `WindowPlacement` | `default` | `auto` — автопланирование новых окон (вместе с `AutoGridNewWindows`). |
| `DisableFitHotkey` | `false` | Отключает Alt+M (FitWindow). |
| `DisableFillFreeSpace` | `false` | Отключает Shift+Alt+СКМ (StretchOrTeleport). Alt+СКМ без Shift остаётся панорамированием. |
| `EnableMruSwitcher` | `false` | Hold-to-commit MRU: держать Ctrl+Alt+Space, отпустить Space — активировать. Системный Alt+Tab не перехватывается. |
| `RestoreWindowsMode` | `off` | `off` \| `placeholders` \| `relaunch` — что делать с усыплёнными окнами при старте. |
| `SuspendOnClose` | `false` | Записывать отслеживаемые окна в `session.json` и вежливо закрывать их при выходе. |
| `EnableInfiniteWallpaper` | `false` | D3D11-обои в WorkerW за иконками рабочего стола. **Перезапуск** для смены. |
| `WallpaperMode` | `dot_grid` | `dot_grid` \| `tile` \| `shader`; нераспознанное значение → `dot_grid`. |
| `WallpaperImagePath` | (пусто) | Картинка для `tile`: абсолютная или относительная к каталогу конфигов. Нет файла → dot-grid fallback (лог). |
| `WallpaperMirrorTile` | `false` | Зеркалить чередующиеся плитки (`tile`). |
| `WallpaperShaderPath` | (пусто) | HLSL для `shader`, точка входа `PSMain`. Ошибка компиляции → dot-grid fallback (лог). |
| `ZoomClickThreshold` | `0.5` | Неподвижный клик по окну в overview при zoom ниже порога → zoom к 1.0 с центрированием на окне. Нераспознанное значение → 0.5. |
| `UnfocusedOpacity` | `1.0` | Альфа не-foreground окон; `1.0` = выкл. Кламп [0.1, 1.0]. Pinned/screen-fixed, maximized и rule-opacity окна пропускаются. |
| `FocusFollowsMouse` | `false` | Фокус окна после 100 мс задержки курсора. Пропускает overview, Fixed-widgets и pass_mouse-окна. |
| `EnableEcoQos` | `false` | EcoQoS-троттлинг (шаг 20): процесс с ВСЕМИ off-screen дольше `EcoQosDelaySec` секунд уходит в экономию. Защиты: foreground, pinned, `Fixed`-виджеты, `ecoQosExclude`-правила, системные процессы (explorer/dwm/csrss + свой pid), белый список. Входы: лаунчер «Toggle EcoQoS», IPC `eco.toggle`. Hot reload. |
| `EcoQosDelaySec` | `15` | Grace-период off-screen для EcoQoS, секунды. Кламп 1–3600. Читается только при `EnableEcoQos=true`. |
| `EcoQosLowerPriority` | `false` | Дополнительно понижать priority-класс до Below-Normal при троттлинге; исходный класс восстанавливается при снятии троттлинга или выключении флага. |
| `EcoQosExcludeProcesses` | (пусто) | Белый список EcoQoS через запятую (имена процессов, `.exe` не обязателен): например `photoshop, blender, ffmpeg`. Hot reload. |
| `EnableAudioHighlight` | `false` | Подсветка окон со звуком (шаг 17): пульсирующая рамка в overview + пульсирующая точка в миникарте у окна, процесс которого звучит сейчас. Гистерезис 800/1200 мс против мигания на паузах; звучащие процессы защищены EcoQoS. Hot reload. |
| `AudioPollIntervalMs` | `250` | Частота опроса аудио-сессий, мс. Кламп 50–2000. Читается только при `EnableAudioHighlight=true`. |
| `AudioPeakThreshold` | `0.02` | Уровень пика метера (0–1), выше которого сессия считается звучащей. Кламп 0–1. |
| `Workspace1..Workspace5` | (нет) | Зоны Working Space `x,y` в мировых координатах. Не заданные слоты используют дефолтную раскладку (1=центр, 2=слева-верх, 3=справа-верх, 4=слева-низ, 5=справа-низ); строки появляются после переназначения (Shift+Ctrl+Alt+1–5). |

---

## 3. `window_rules.json` — схема правил

Массив правил; отсутствует файл = пустой список; битый JSON сохраняет
последние валидные правила без падения.

### Поля совпадения (логический AND, регистронезависимо)

| Поле | Формат |
|---|---|
| `processName` | Точное имя процесса или wildcard `*` / `?` |
| `exePathContains` | Подстрока executable-пути (без учёта регистра) |
| `titlePattern` | Wildcard `*`/`?` или `regex:<pattern>` (таймаут матчинга 100 мс; невалидный regex = отсутствие совпадения, не падение) |

### Поля поведения (null = наследуется; ПОЗДНЕЕ совпавшее правило перекрывает)

| Поле | Формат / значения |
|---|---|
| `passMouse` | `true`/`false` — пропускать ли мышь приложению мимо хука |
| `passMouseCombos` | Массив имён комбинаций, которые всё равно проходят: кнопки `left`/`right`/`middle`/`x1`/`x2` с префиксами модификаторов, например `"alt+left"`, `"ctrl+middle"` |
| `passKeys` | `true`/`false` — пропускать ли клавиатуру приложению |
| `passKeyCombos` | Имена клавиш: буквы/цифры, `f1`..`f24`, `numpad0`.., `backspace`, `tab`, `enter`, `escape`, `space`, `pageup`/`pagedown`, `home`, `end`, стрелки `left`/`right`/`up`/`down`, `insert`, `delete`, иначе `vk_0xNN`; модификаторы в порядке `ctrl+alt+shift+`, например `"ctrl+b"`, `"shift+alt+f1"` |
| `pinned` | `true`/`false` — окно не двигается с канвасом |
| `widget` | `none` \| `fixed` \| `movable` (`fixed` исключает окно из навигации) |
| `output` | Индекс монитора строкой: `"0"`, `"1"`, ... (вне диапазона = без ограничения) |
| `position` | Именованная позиция на выбранном мониторе: `top-left`, `top`, `top-right`, `left`, `right`, `bottom-left`, `bottom`, `bottom-right`, `center` (`middle`). Неизвестное значение = текущая позиция |
| `size` | `"WxH"` или `"W*H"`, положительные целые; иначе текущий размер |
| `opacity` | [0.1, 1.0], клампится |
| `borderMode` | `default` \| `minimal` — снимает `WS_CAPTION` (шаг 9.2); только для явного `minimal` |
| `placement` | `default` \| `auto` |
| `ecoQosExclude` | `true`/`false` — исключает процесс из EcoQoS-троттлинга (шаг 20); если у ЛЮБОГО отслеживаемого окна процесса есть исключающее правило, весь процесс защищён |

Совпавшие правила объединяются: позднейшее перекрывает ранние non-null поля;
списки комбинаций сливаются с дедупликацией (первое вхождение, без учёта
регистра).

### Пример: Photoshop и Blender

```json
[
  {
    "processName": "photoshop.exe",
    "titlePattern": "Adobe Photoshop*",
    "pinned": true,
    "borderMode": "minimal"
  },
  {
    "processName": "blender.exe",
    "output": "1",
    "position": "top-left",
    "size": "1600x900"
  },
  {
    "processName": "blender.exe",
    "titlePattern": "*Preferences*",
    "widget": "fixed",
    "passMouse": true,
    "passKeys": true
  }
]
```

Читается так: главное окно Photoshop закрепляется на экране (pinned) и теряет
title-bar-рамку; Blender при первом обнаружении ставится на монитор 1 в
левый-верхний угол размером 1600×900; диалог Preferences Blender становится
fixed-widget, исключённым из навигации, и получает всю мышь/клавиатуру себе.

Правила применяются при старте и в `DiscoverNewWindows`. IPC-команда
`rules.reload` (шаг 25) перечитывает `window_rules.json` на лету через
`IInputRouter.ReloadWindowRules` → `WindowRulesStore.Load()`; шаг 23
расширил её: при подключённом сервисе автоматизации перечитывается и
`automation_rules.json` (`AutomationService.Reload()`). Перезапуск уже
примененных бордеров — `WindowManager.RefreshBorderModes()` остаётся хуком
будущей полной горячей перезагрузки.

---

## 4. Хоткеи и жесты

### 4.1. Глобальные горячие клавиши (`MessageWindow`, RegisterHotKey)

| Комбинация | ID | Действие |
|---|---|---|
| Alt+S | 1 | Поиск окон (`DisableSearch`); при `EnableFuzzyLauncher=true` — единый fuzzy-лаунчер (шаг 14) |
| Alt+Q | 2 | Overview / zoom (`DisableZoomHotkey`); также Alt+колесо над рабочим столом/таскбаром. Удержание >180ms — hold-and-dive (шаг 15, `EnableHoldAndDive`): короткое нажатие — обычный toggle |
| Esc | 3 | Отмена жеста / закрытие overview и поиска |
| Ctrl+Alt+стрелки | 4–7 | Направленная навигация (cone search по окнам и anchors) |
| Ctrl+Alt+G | 8 | Разложить сеткой (`GridColumns`) |
| Shift+Alt+1–5 | 9–13 | Телепорт камеры в Working Space N |
| Ctrl+Alt+1–5 | 14–18 | Перенести фокусное окно в зону N (AD-HOC: раскладывается СПРАВА от уже стоящих в зоне и не стекуется в её начале) |
| Shift+Ctrl+Alt+1–5 | 19–23 | Переназначить зону N на текущую позицию камеры + запись в `config.ini` |
| Alt+M | 24 | Fit окна в рабочую область его монитора; повторное нажатие — восстановление (`DisableFitHotkey`) |
| ~~Ctrl+Alt+F~~ | ~~25~~ | RETIRED 2026-12-19: псевдополноэкранный режим удалён как дубликат Alt+M. ID 25 свободен и НЕ переиспользуется |
| Shift+Ctrl+Alt+стрелки | 26–29 | Nudge переднего окна на 40 px |
| Alt+1–9 | 30–38 | Перейти к закладке слота 1–9 |
| Alt+Shift+F1–F9 | 39–47 | Сохранить закладку слота 1–9 (текущая камера; F-клавиши не конфликтуют с Shift+Alt+цифры) |
| Alt+A | 48 | Home toggle (Home ↔ PreviousBeforeHome) |
| Ctrl+Alt+Space | 49 | MRU hold-to-commit (`EnableMruSwitcher`) |
| Ctrl+Shift+стрелки | 50–53 | Snap-stop: переднее окно к ближайшему snap-stop (зазор 5px) |
| F15 | 54 | Close target (внутри overview zoom mode) |
| Ctrl+Alt+W/A/S/D | 55–58 | WASD-алиасы направленной навигации (W=вверх, A=влево, S=вниз, D=вправо) |
| Ctrl+Alt+E | 59 | Тумблер edge-pan (`EnableCursorPan`) |
| Ctrl+Alt+L | 60 | Открыть единый fuzzy-лаунчер (шаг 14; регистрируется только при `EnableFuzzyLauncher=true`) |
| Ctrl+Alt+P | 61 | Открыть живой DWM-портал (PiP) окна под курсором (шаг 18; регистрируется всегда) |
| Ctrl+Alt+O | 62 | Hold-to-peek на окне, выбранном в поиске (шаг 16; регистрируется только при `EnableHoldToPeek=true`) |

Новые ID для `MessageWindow` (остальные roadmap-шаги 11–26) начинать с **63+**
(ID 60 занят лаунчером шага 14, ID 61 — порталами шага 18, ID 62 — hold-to-peek
шага 16; retired ID 25 по-прежнему свободен и не переиспользуется).

Системный **Alt+Tab не перехватывается**; **Win+стрелки** принадлежат shell
(Snap), поэтому навигация использует Ctrl+Alt — `RegisterHotKey` для Win+Arrow
падал бы с `ERROR_HOTKEY_ALREADY_REGISTERED`.

### 4.2. Мышиные жесты (low-level hook `WH_MOUSE_LL`)

| Жест | Действие |
|---|---|
| Alt+ЛКМ | Драг окна с live-snap: край окна к краю соседа ± **5px** зазора (порог 20px), к краям экрана — flush; **mouse-driven top poke**: курсор в 20px от верхней границы монитора максимизирует окно в его рабочую область; snap применяется и при отпускании (AD-HOC #11) |
| Shift+Alt+ЛКМ | Драг кластера (SnapCluster BFS, зазор 5px ± допуск 4px); отмена Esc или потерей фокуса |
| Alt+ПКМ | Resize процентными полосами AltSnap (центральная доля 24% → боковые полосы по 38% на ось; угол = пересечение обеих осей; центр = resize от центра) + resize-snap к соседям/краям (AD-HOC #12/#14) |
| Shift+Alt+ПКМ | Пропорциональный resize кластера |
| Alt+СКМ | Панорамирование над окнами (`DisableAltPan`); drag СКМ по рабочему столу/таскбару панорамирует всегда |
| Ctrl+Alt+СКМ | Центрировать канвас на окне под курсором (pinned-окна игнорируются) |
| Shift+Alt+СКМ | StretchOrTeleport (AD-HOC #13): растянуть окно в крупнейший свободный прямоугольник монитора (≥400×300, зазор 5px), иначе телепорт к ближайшей свободной позиции рядом с соседом (зазор 5px, возможно за экраном) с копией его размера (`DisableFillFreeSpace`) |
| Alt+колесо | Toggle overview (над рабочим столом/таскбаром) |
| ЛКМ-драг за край экрана | Скролл канваса, даже при выключенном edge-pan |
| ЛКМ-удержание у края | Переход к следующему окну (`EnableDragEdgeNavigation`) |
| Интерактивный миникарт | ЛКМ-драг по прямоугольнику окна двигает его; СКМ по прямоугольнику — `WM_CLOSE` |

### 4.3. Клавиши внутри Overview

- Стрелки — навигация по окнам; `C` — фильтр «только кластер» для выбранного
  (или верхнего) окна; Esc — выход; F15 — close target.
- Shift+ЛКМ / Shift+ПКМ — двигает/ресайзит кластер.
- Колесо — плавный zoom с якорем под курсором (8.3); неподвижный клик по окну
  при zoom ниже `ZoomClickThreshold` — zoom к 1.0 с центрированием.

---

## 5. IPC

Полный протокол, wire format, коды ошибок, примеры для cmd.exe / PowerShell /
AHK v2 и таблица статусов по командам — в **`docs\ipc.md`**.

Кратко: pipe `\\.\pipe\CanvasDesktop` (только текущий пользователь), NDJSON,
гейт `EnableIpc=true` (перезапуск для смены), CLI
`CanvasDesktop.exe --msg <command> [jsonArgs]` (коды выхода 0/1/2).

Реализовано (шаг 25 закрыл весь протокол, шаги 20 и 22 добавили eco и сцены):
`ping`, `state`, `pan`, `bookmark.get/set/jump/move`, `focus`, `move`,
`resize`, `fit`, `fill`, `nudge`, `zoom`, `camera.set`, `rules.reload`,
`screenshot`, `suspend`, `restore`, `portal.add`, `portal.remove`,
`eco.status`, `eco.toggle`, `scene.save/load/list/delete`. `fullscreen` —
retired-алиас `fit` (pseudo-fullscreen удалён из приложения; команда
оставлена на проводе для старых скриптов). Команды с целью принимают `hwnd`
или `pid`; каждая гейтится на своих зависимостях и без них отвечает
`not_implemented`.

---

## 6. Честные ограничения Windows

1. **Живой контент окон при zoom != 1.0.** Живое изображение окна существует
   через DWM-миниатюры (`DwmRegisterThumbnail`): внутри overview и в отдельных
   PiP-порталах (шаг 18). Портал — самостоятельный экранный оверлей в
   координатах монитора, а не элемент канваса: он не масштабируется и не
   сдвигается вместе с камерой.
2. **Координаты ±32767.** Win32-позиции окна ограничены диапазоном
   `[-32767, 32767]` px (short-координаты `SetWindowPos`/`GetWindowRect`).
   Мировые координаты канваса сами по себе `double`, но реальные HWND дальше
   этого диапазона физически не разместить; placement-солвер держит окна на
   достижимых мониторах.
3. **Одна позиция на окно.** Окно — один прямоугольник: отдельных позиций под
   каждый монитор нет. Окно, растянутое на два монитора, имеет одну мировую
   позицию; Alt+M и центровка берут монитор, на котором окно находится сейчас;
   maximize Windows ограничивает одним монитором.
4. **Повышенные (admin) окна.** UIPI запрещает не-повышенному процессу
   посылать ввод и `WM_CLOSE` в окна с более высоким integrity level: драг,
   resize и закрытие админских окон из обычной сессии молча не работают.
   Нужен запуск приложения с повышением или UIAccess (smoke-тесты тоже
   требуют elevation).
5. **UWP / WinUI3 / Electron.** Кастомная рамка (chrome): `borderMode: minimal`
   (снятие `WS_CAPTION`) может не дать визуального эффекта, а приложение
   может клампить минимальный размер через `WM_GETMINMAXINFO` — resize/snap
   ниже минимума молча не сработают.

Дополнительные честные заметки:
- При `DisableGreedyDraw=false` и аварийном завершении приложения обрезка
  `SetWindowRgn` может остаться — «серые» окна (см. таблицу config.ini).
- `WindowManager.Reset()` при выходе пропускает minimized окна — off-screen
  minimized окно останется off-screen, пока не восстановлено (доступно через
  таскбар/Alt-Tab).
- Live-перезагрузка `window_rules.json` не подключена (см. раздел 3).

---

## 7. Сводные Manual Checks

Первоисточник — `DRIFTWM_PROGRESS.md`, секция «Manual Checks». Выполненные
отмечены ✅; невыполненные собраны как чек-лист (xUnit их не покрывает:
реальный GPU, мониторы, elevation, синтетический ввод).

Выполнено (✅ 2026-12-18): фаза 4.3 (guides/кластеры), 2.1 (Alt-жесты),
2.2 (Alt+M / StretchOrTeleport), AD-HOC батчи (live-snap, процентные полосы
resize, mouse-driven top poke, Ctrl+Alt+1–5 spread), #16/#17 (персистентность
позиций и возврат окон на мониторы при выходе), запуск/трей/single-instance.

Историческая запись (до удаления фичи): Manual Check 2.3 описывает
Ctrl+Alt+F pseudo-fullscreen — фича REMOVED 2026-12-19, ID 25 retired;
оставшаяся часть проверки (nudge Shift+Ctrl+Alt+стрелки) актуальна.

Ожидает ручной проверки:

- [ ] **5.2** Ctrl+Alt+E — тумблер edge-pan и персист в `config.ini`; 4px
  полоса, ~120 Hz, ~900 px/s; задержка ~200 мс на стыке мониторов; drag за
  край скроллит при выключенном pan; top poke (#11) работает во время pan;
  потребление CPU в простое: таймер pan не крутится, когда режим выключен и
  drag не активен.
- [ ] **6.2** Pipe: ping `{"ok":true}`, `pan` двигает окна, `bookmark.set` +
  `bookmark.jump` перемещают камеру, нереализованные команды отвечают
  `not_implemented`; `EnableIpc=false` — сервер не стартует после
  перезапуска; чистый выход при подключённом клиенте.
- [ ] **6.3** CLI: `--msg ping` → exit 0; `--msg bogus` → 1; битый jsonArgs →
  2 (причина в stderr); без запущенного приложения → 2; `--msg` не создаёт
  трей/окно/single-instance messagebox.
- [ ] **7.2** `--msg suspend` закрывает переднее отслеживаемое окно, PNG в
  `snapshots\`, запись в `session.json`; без окна — exit 1; `relaunch`
  перезапускает exe при старте и ставит окна на сохранённые rect;
  `--msg restore {"pid":...}` перезапускает одну запись и перепривязывает её
  к новому PID; неизвестный pid — exit 1; `SuspendOnClose=true` — запись +
  вежливое закрытие при выходе.
- [ ] **7.3** Ghost-карточки в overview: PNG (или flat fallback), заголовок,
  подсказка; ЛКМ — restore на сохранённый rect; ПКМ/СКМ — удалить запись +
  PNG; нет карточек в Panning и при пустом `session.json`.
- [ ] **8.1** Маркеры overview: контуры мониторов (включая отрицательные
  координаты), янтарные точки закладок, голубой Home-кроссхейр; всё
  остаётся закреплённым при pan/zoom; изменения закладок/Home видны при
  открытом overview.
- [ ] **8.2** `EnableInfiniteWallpaper=true` + перезапуск: канвас за иконками
  на всех мониторах, панорамируется с камерой; `tile` + `WallpaperImagePath`
  (абсолютный/относительный путь), `WallpaperMirrorTile`; `shader` +
  `WallpaperShaderPath` (PSMain); отсутствие файла/ошибка компиляции →
  dot-grid + лог в `canvas_debug.log`; после выхода — иконки и обычные обои
  целы.
- [ ] **8.3** Плавный wheel zoom с якорем под курсором; click-to-zoom ниже
  `ZoomClickThreshold` (0.5); драг работает на любом zoom;
  `ZoomClickThreshold=0.25` сужает зону клика.
- [ ] **9.1** `UnfocusedOpacity=0.85` затемняет не-foreground окна, фокус
  возвращает непрозрачность; pinned/maximized/rule-opacity не затемняются;
  удаление/выход/Reset возвращают все окна непрозрачными;
  `FocusFollowsMouse=true` — фокус после 100 мс задержки, без auto-focus для
  Fixed/pass_mouse, ничего при открытом overview, повторная проверка под
  курсором после pan/zoom.
- [ ] **9.2** Правило `{"borderMode":"minimal"}`: окно теряет title-bar
  border, но сохраняет resize borders; окна без правила не меняются;
  удаление/выход/Reset возвращают оригинальный стиль; правка правила +
  `RefreshBorderModes()` переключает оба направления.
- [ ] **9.3** Миникарт: контуры мониторов, янтарные точки закладок,
  Home-кроссхейр, пунктирные контуры (ghost) усыплённых окон (suspend через
  `--msg suspend`), янтарная подсветка кластера при Shift+Alt+ЛКМ; треевый
  «Interactive Minimap»: ЛКМ-драг двигает окно live (pinned — нет), СКМ
  закрывает окно, выключение возвращает click-through и fade; карта
  закреплена в правом нижнем углу рабочей области основного монитора.
- [ ] **17** Аудио-подсветка: `EnableAudioHighlight=true` (hot reload);
  запустить видео/музыку — в overview мягкая пульсирующая рамка вокруг окна-
  источника, в миникарте пульсирующая зелёная точка; два окна одного pid
  (браузер) светятся целиком; пауза короче ~1.2s не гасит подсветку;
  `EnableEcoQos=true` + звучащий процесс целиком off-screen НЕ троттлится
  (после тишины — троттлится с нового grace); `EnableAudioHighlight=false` —
  таймер не опрашивается, подсветка снята, CPU в простое не растёт.
- [ ] **22** Сцены: трей → Scenes → Save Current Scene (имя через модальный
  запрос); разложить окна, сменить камеру; переключить сцену через трей /
  `Alt+S` + `Scene: <имя>` / `--msg scene.load "{\"name\":\"...\"}"` — окна
  встают на сохранённые прямоугольники, камера прыгает; список сцены
  усыпления закрывает только названные процессы (pinned остаётся); битый
  exe в списке запуска пропускается с записью в `canvas_debug.log`;
  `scenes.json` переживает битый JSON (старые сцены целы).
- [ ] **23** Автоматизация: положить в `%APPDATA%\CanvasWindowComposer\`
  `automation_rules.json`, например `[{"name":"game","trigger":"fullscreen-entered","actions":[{"kind":"pause-effects"},{"kind":"eco-qos","enabled":false}]},{"name":"back","trigger":"fullscreen-exited","actions":[{"kind":"resume-effects"},{"kind":"eco-qos","enabled":true}]}]`;
  запустить игру в полный экран → edge-pan не тянет, EcoQoS выключен; выйти →
  всё вернулось. Проверить `--msg rules.reload` после правки файла, правило с
  `process`/`title`-условием (и `regex:`-заголовком) срабатывает только на
  своё окно, а Rapid-повторы одного правила гасятся cooldown'ом (1s по
  умолчанию).
- [ ] **24** Топология: отключить второй монитор (Win+P / кабель) → окна,
  полностью ушедшие за видимую область, мягко подтягиваются обратно, а
  раскладка/камера запомнены; подключить обратно → возвращается сохранённая
  раскладка и камера; серия быстрых событий (пробуждение монитора) не дёргает
  переключение (стабилизация 1.2s); смена масштаба/DPI считается новой
  топологией.
- [ ] База: overview pan/zoom/inertia, D3D11 grid без flicker при DPI-смене;
  миникарт обновляется при движении/resize окон; хоткеи (сетка, WS
  teleport/move/save, Esc); middle-button block (WH_MOUSE_LL) включается/
  выключается корректно; hot reload `config.ini` без перезапуска; Working
  Spaces персистят в `config.ini`; search overlay cycling; Dispose — без
  утечек hooks/timers/threads при выходе (счётчик потоков в Task Manager).