# Отчёт глобального баг-хантинга (3 прохода по всему коду)

Дата: 2026-12-19. Ветка: `feat/driftwm-parity`. Все шаги дорожной карты завершены
(шаг 21 = `a879068`); после этого выполнены три прохода ревью всего кода
(201 .cs-файл, ~29k строк Source + ~21k строк Tests) и применены все подтверждённые исправления.

## Методика

Три параллельных прохода разными «линзами», каждый результат сверялся вручную с
реальным кодом перед исправлением (trust but verify):

1. **Проход 1 — ресурсы и освобождение**: Handle/GDI/DWM-ресурсы, Dispose-цепочки
   Form-ов, утечки шрифтов и HFONT, таймеры, COM.
2. **Проход 2 — логика и конкурентность**: состояние сервиев, флаги
   регистрации, гонки потоков, порядок инициализации/закрытия, обработчики событий.
3. **Проход 3 — границы и синтаксис**: диапазоны VK, стабильность сортировок,
   парсинг JSON (null-поля), атомарность записи файлов, расхождения кода и
   документации/шаблонов конфига.

Итого подтверждено ~25 находок; исправлено 24, 2 приняты с обоснованием (см. ниже),
1 существующий тест ретаргетирован под исправленное поведение (задокументировано).

## Критические исправления

1. **WindowManager.RemoveWindow — окна с rule-opacity/затемнением оставались
   безвозвратно полупрозрачными.** При удалении окна, к которому применялась
   прозрачность по правилу или unfocused-затемнение, alpha не возвращалась к 255,
   а запись `_originalExStyle` в Win32WindowApi оставалась висеть (порча при
   переиспользовании HWND). Теперь оба снятия применяются явно, без `||`-короткого
   замыкания. (Source/Core/WindowManager.cs)
2. **TopologyProfileService.Land — reconcile блокировался навсегда.**
   `SuspendReconcile = true` выставлялся без восстановления: после восстановления
   профиля топологии движок reconcile остаётся выключенным до конца сессии.
   Исправлено паттерном save/restore из ApplyCameraJump.
   (Source/Application/TopologyProfileService.cs)

## Крупные исправления

3. **TabStackService.OnStripDetachClicked — «отсоединить» разбирало стопки из
   3+ окон.** Решение о роспуске принималось по `Store.StackOf(active)`, а активный
   член к моменту клика уже удалён из группы → всегда null → некорректная ветка
   роспуска (полоска скрывалась, активация вкладки не выполнялась). Теперь
   используется захваченный объект стопки; при 2+ членах после удаления —
   `ActivateTab(stack.Active)`. (Source/Application/TabStackService.cs)
4. **AutomationService.MoveToMonitor — экранная пиксельная сетка против мировых
   единиц.** Границы монитора не переводились через `ScreenToWorld`, поэтому при
   zoom≠1 кламп в мировых единицах сравнивался с экранными пикселями — окно могло
   уехать не на тот монитор/вверх за канвас. Плюс добавлен save/restore
   SuspendReconcile на время переноса. (Source/Application/AutomationService.cs)
5. **OverviewManager — клик-зум и dive-зум якорились в локальных координатах
   прохода.** `TryClickZoomToWindow` и `StartDiveZoom` передавали анкор в
   координатах конкретного прохода (OriginX≠0 на втором мониторе → неверный
   якорь). Исправлено на глобальные виртуальные координаты — как в колесичном
   пути. (Source/Overlays/Overview/OverviewManager.cs)
6. **OverviewManager — «неподвижный» клик не определялся.** Тест на отпускании
   сравнивал позицию с инкрементальным якорем перетаскивания, который затирается
   каждым движением → любой drag заканчивался как «стационарный клик». Добавлены
   отдельные `_pressStartVx/Vy`, фиксируемые в момент нажатия.
7. **WindowPositionStore.Save — неатомарная запись.** Обрыв записи (питание,
   краш) обрезал window_positions.json и безвозвратно терял закладки, якоря и
   Home. Теперь атомарно: temp-файл + `File.Move(overwrite: true)` (паттерн
   SceneStore). (Source/Core/WindowPositionStore.cs)
8. **DesktopWallpaperHost.TryStart — частичная инициализация не убиралась.**
   `_window`/`_grid` присваивались после подписок, поэтому catch-Dispose не видел
   созданных ресурсов. Порядок полей исправлен.
9. **OverviewThumbnails.ComputeTarget — списки retired-проходов оставались в кэше.**
   При смене конфигурации дисплея списки retired-проходов (и через них формы)
   пиннились на всё время жизни процесса. Добавлено удаление устаревших ключей.
   (Source/Overlays/Overview/OverviewThumbnails.cs)
10. **OverviewOverlay — GridRenderer не освобождался.** retirement не доходил до
    disposal, т.к. Form.Close() отменяется в OnFormClosing(UserClosing). Добавлен
    `Dispose(bool)` с освобождением Grid (паттерн MinimapOverlay).

## Мелкие исправления

11. **Утечки HFONT при каждом цикле создания overlay-форм.** Шрифты, назначенные
    дочерним контролам, принадлежат форме и раньше не освобождались: добавлены/
    расширены `Dispose(bool)` в SearchOverlay (3 шрифта), TabStripOverlay (3),
    ShadeStripOverlay (2 — полоса живёт на каждый цикл shade/expand),
    PortalOverlayForm (×-чип). Освобождение — после `base.Dispose` (окно уже
    уничтожено, WM_SETFONT на снятый HFONT не придёт).
12. **TrayApp.OnExit — падение одного шага срывало весь shutdown.** Каждая
    процедура освобождения обёрнута в `SafeShutdown` (изолированный try/catch +
    Debug.WriteLine): сбой restore EcoQoS, ExpandAll shade или SavePositions уже
    больше не отменяет остальные шаги и гарантированный `Application.Exit`.
    ContextMenuStrip освобождается вместе с NotifyIcon.Dispose.
13. **Win32EventRouter.OnWinEvent — исключение подписчика улетало в нативный
    диспетчер.** Обёрнуто в try/catch по прецеденту LL-хуков
    (Win32InputRouter: «never let a hook callback throw»).
14. **RawMouseInput — сбой RegisterRawInputDevices молча глотался.** Поток
    выставлял `_started` до проверки результата регистрации: Install «успешно»
    завершался при мёртвом raw-вводе. Теперь причина пишется в поле и
    Install бросает `InvalidOperationException` с ясным сообщением.
15. **MessageWindow — флаги регистрации хоткеев врали.** Семьи nav (стрелки+WASD+G),
    рабочих зон (3×5) и snap-stop ставили `*_Registered = true` вне зависимости
    от результата
    RegisterHotKey. Добавлен `RegisterHotkeyFamily`: «всё или ничего» с откатом
    всей семьи при любом сбое — флаг никогда не врёт, повторный toggle
    перерегистрируется чисто. (Bookmark/MRU/Esc-путь и так использовали
    ApplyHotkey с проверкой результата — теперь единообразно.)
16. **Win32InputRouter.KeyName — операторы нумпада получали имена цифровых
    клавиш.** Диапазон 0x60–0x6F хватал VK_MULTIPLY..VK_DIVIDE и выдавал
    «numpadj»..«numpado». Сужено до 0x60–0x69; операторы падают в общее
    имя `vk_0xNN`.
17. **LauncherIndex.Query — нестабильная сортировка ломала контракт.**
    `List.Sort` (интросорт) перемешивал записи с равным score, тогда как
    docstring обещает «input order preserved». Заменено на стабильный
    `OrderByDescending` + добавлен регрессионный тест.
18. **ClusterGroupStore/AutomationRulesStore/WindowRules — падение старта на
    «неидеальном» JSON.** Явный `"Members": null` в clusters.json ронял NRE
    (коалесцирован в пустой массив); locked-файл правил на старте кидал
    IOException наружу (добавлен catch — те же контракты, что у sibling-стора).
19. **Шаблон config.ini противоречил own defaults.** Закомментированные строки
    `;EnableFocusPulse=true`, `;EnableAntiOverlap=true`, `;EnableTabStacks=true`,
    `;EnableWindowShade=true` стояли рядом с текстом «Off by default» —
    раскомментировавшая их строка молча включала фичу. Значения приведены к
    фактическим default (false); для `AutoSuspendIdleMinutes=30` добавлена
    оговорка, что это предлагаемое значение, а не default (default 0).
20. **Docs/ipc.md — устаревшая строка про `shade.*`.** Текст обещал команды
    «с шагом 21», хотя шаг 21 вышел без IPC-команд. Переформулировано.

## Принято без изменения (с обоснованием)

- **Рост pid-кэша иконок** (IconSlotCache._slotByPid, кэши TabStack/Shade):
  ограничен числом различных pid сессии, атлас capacity-capped, освобождается на
  shutdown; «устаревание» при переиспользовании pid — косметика. Риск пренебрежим.
- **FakeAppConfig.DisableGreedyDraw = false при AppConfig default true:** это
  тестовое соглашение (тесты выставляют нужное явно, напр. WindowManagerTests:471);
  смена default фейка потребовала бы ретаргета существующих тестов без
  производственной пользы.

## Ретаргет существующего теста (по правилу: не удалять/не ослаблять)

- **Tests/WindowManagerRuleTests.cs — RemoveWindow_ClearsMetadataAndOpacityTracking:**
  утверждение `api.Opacities[(IntPtr)1] == 128` кодифицировало баг №1 (окно
  удаляется, а альфа-запись остаётся и стиль не возвращается). Ретаргетировано на
  `Assert.False(api.Opacities.ContainsKey(...))` с комментарием в коде — проверка
  исправленного контракта «удаление возвращает окну его собственный стиль».

## Новые регрессионные тесты

- `LauncherIndexTests.Query_TiedScoresPreserveInputOrder` — стабильность
  сортировки при равных score (фикс №17).
- `ClusterGroupStoreTests.Load_ExplicitNullMembers_SkipsTheGroupInsteadOfThrowing`
  — `"Members": null` не роняет Load (фикс №18).

## Гейт качества

- `dotnet build --nologo -v q`: 0 предупреждений / 0 ошибок.
- `dotnet test --nologo -v m`: **1328 passed / 0 failed / 0 skipped** (было 1326;
  счётчик только рос).
- Сканы на контаминацию: изменённые .cs — только разрешённые —/→ и
  предсуществующие ×/·; Docs/ipc.md — без CJK/смешанных скриптов.

## Послеотчётная находка: программа не запускалась (исправлено)

Пользователь сообщил, что приложение падает при запуске. Журнал событий Windows
(.NET Runtime, ID 1026) показал: `System.ArgumentException: Control does not
support transparent background colors` в `TabStripOverlay..ctor` —
`BackColor = Color.FromArgb(248, 32, 32, 36)` (альфа 248) WinForms отклоняет
сразу, без оговорок. Вторая мина того же типа: `ShadeStripOverlay.cs:38` —
падала бы при первом переключении shade (форма ленивая).

**Почему три прохода и 1328 тестов это пропустили:** xUnit-тесты намеренно не
создают Form (headless-шила: сервисы получают `createStrip => null` и т.п.),
а три прохода были статическим анализом —exe после шага 13 ни разу не
запускался. Урок: после каждого шага, создающего Form, обязателен запуск
приложения (smoke), а не только build+test.

**Исправление:** обе формы получили непрозрачный `BackColor =
Color.FromArgb(32, 32, 36)` + `Opacity = 248/255` — тот же полупрозрачный
вид, но легальный для WinForms. Проверено запуском: приложение живо >10
секунд после старта. 1328/1328 тестов — зелёно.

## Плейсхолдеры коммита

- DRIFTWM_PROGRESS.md (шаг 21): «COMMIT: this commit» → `a879068`.
- changes.md: «этот коммит (21 window shade)» → `` `a879068` ``.