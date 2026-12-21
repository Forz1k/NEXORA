# Product evolution integration

## Gaming Boost: opt-in trigger for one game

Gaming Boost now has its own Studio page. Choose a local game EXE (not its launcher) and enable automatic activation. The chosen path and opt-in are stored in the user's Studio profile. Only while enabled, NEXORA checks processes with that filename in its own session and matches the full executable path. The probe never requests extra privileges or logs the path. Unavailable identity does not count as a game exit. Two consecutive negative observations return to normal mode, and only if the automatic trigger started the session. A manual stop prevents automatic re-entry until the game has exited.

The module controls only NEXORA's own playback, import, preview and desktop widgets. It does not launch games, terminate other processes, touch services, change operating-system settings, discover Steam/Epic/GOG libraries, or claim a frame-rate boost. Publisher, driver, GPU and in-game performance acceptance are not implied by the process detection test.

## Preparing the Windows desktop layer from Studio

On local Windows 10 19045, select the target monitor in the inspector. Use **Prepare Windows desktop layer** only if ordinary Apply reports no layer. If an eligible layer already exists, there is no shell request. Otherwise the command asks for explicit confirmation and sends one bounded request to a verified same-session Explorer Progman. It neither restarts Explorer nor starts playback. The regular Apply path still validates the actual empty layer, topology and restorable static image independently; failures keep the preview available. Safe Mode, isolated startup smoke, remote sessions and unverified shell configurations never send this request.

The native request remains undocumented. The standalone physical probe previously confirmed that it exposed an eligible layer. The Studio confirmation path must still be verified starting with a fresh unsupported Explorer layout; the build/smoke must not recreate that layout on an active user desktop.

## Live wallpaper stop: refresh the original static image

Physical Windows 10 19045 acceptance found that Explorer could retain the last rendered frame after the owned child window and decoder were gone. Invalidating the layer and notification alone did not clear it. Reapplying the same existing static image to only the secondary screen cleared the test pattern while both assigned image paths were preserved.

For this candidate, live rendering requires a restorable local static wallpaper before showing any frame. On normal stop, the child and decoder are disposed first. The existing per-monitor Windows service then reapplies the same image only if the shell, active display topology, image assignment, position, mode and file fingerprint are still unchanged. No refresh is attempted if nothing became visible. It does not work around slideshows, span, blank backgrounds, disconnects, Explorer replacement or later external changes. Forced process termination is not covered.

Windows 10 19045 physical follow-up on 9fee018: moving test bars were visible behind the second monitor desktop, normal Stop disposed the owned surface, the bars disappeared, and all six colour samples matched their pre-test values. No fallback restore was needed. Forced termination, icon interactions, Win+D, multi-monitor lifecycle and longer runs are not part of this acceptance.

## System Care navigation

System Care is now its own Studio page and is searchable in the command palette. Its read-only MP4 cache estimate is separate from irreversible cleanup and may include legacy copies that are never eligible for deletion. Cleanup still uses the existing verified-file policy, requires consent per run and clears pending consent on navigation. No new folders or file categories are cleaned.

## Wallpaper Studio inspector

- In the compact layout, changing the selected wallpaper no longer opens the inspector or interrupts list navigation. Enter opens the selected item; Escape or the named return button brings back the gallery and its selection.
- In the wide layout, the splitter width is retained for the session across inspector toggles, tab changes and temporary narrow sizes. Constrained sizes clamp the visible pane without overwriting the preferred width.
- Hiding the inspector pauses Studio preview only, without modifying an active desktop wallpaper.
- Scrolling away, switching tabs or recycling a gallery tile during MP4 thumbnail generation no longer stores a permanent missing-thumbnail result. A reused media tile also clears the previous item's image before requesting the new one.

## Desktop-layer preflight

- PNG, GIF and MP4 now check the selected screen for a usable, unoccupied Explorer layer before decoding or hashing. If none is available, Studio reports the refusal and leaves preview available. No shell window is created or repositioned by the preflight.
- A successful preflight is only a snapshot. The existing pre-attach and runtime checks still handle topology or shell changes. This does not resolve a missing layer and is not evidence of physical playback.
- Physical Windows 10 19045 diagnostic: when Explorer hosts the visible icon view under Progman and has no visible free WorkerW behind it, the current host must refuse. Verify this refusal separately from a successful run on a desktop with a suitable layer. No floating-window fallback.

## V2 update (supersedes the baseline below)
- Common gallery and inspector for PNG, normalized JPEG, GIF, MP4 and local video projects. Scaling preferences per display and video speed. Hide is reversible. Original files stay outside gallery cleanup. Local copies remain capped at 48 per store, PNG 12 MiB each / 120 MiB total, GIF 8 MiB and 120 frames, silent AVC 64 MiB / 1080p / 30 fps / 180 seconds. Project selection still uses direct folders. No Web, Scene or universal Workshop support.
- A single verified desktop layer can be targeted to a chosen screen for an image, GIF or clip. No independent simultaneous layers or playlist scheduler. Require a real Win10 desktop for all three types, including DPI, disconnect, Win+D, task switching, fullscreen and Explorer restart. No renderer isolation or GPU claim.
- System disk widget refreshes every 30 seconds. Gaming Boost measures current Studio working set and session duration, excluding any claim about game acceleration. No external service changes.
- Opt in per session to clean new, hash-named preview copies older than seven days. The read-only estimate includes old-format entries that are never eligible for deletion. Inspect identity, size, last write, final path, link count, content and MP4 structure on an exclusive Windows handle. Test only with disposable data. A verified deletion is irreversible. No other category enabled.
- Client acceptance: use an isolated profile, try duplicate drag and drop, favorites and re-open, search and hide/restore. Select another display and verify fit and speed survive restart. Confirm stopping or hiding a clip never modifies the source. Check 100/125/150 percent DPI and keyboard access. Release gates unchanged.


Base aff1a213b23c126970f7c87a0c4777f6be9429f3. Main cf6f688 contained README only.
151 remote branches excluding HEAD, 37 PR heads. PRs 1, 12, 16–18 and 21–37 are ancestors. PRs 2–11, 13–15 and 19–20 are not. Some features were selectively ported (see rc-wallpaper-port.md). No blanket merge or assumption of feature parity. Keep the existing installer, signing, release and physical evidence gates.

## Scope
- IMPLEMENTED: select one local project or a library such as steamapps/workshop/content/431960. Up to 128 direct children, 256 KiB JSON, 48 library directories. Read type, file, title, author and description. Only adjacent silent AVC MP4 meeting the existing probe (64 MiB, 1080p, 30 fps, 60 seconds). Content duplicates retain first metadata. No thumbnails, external references, Steam access, Web execution or PKG decoding. Cancellation between items preserves completed imports. Interrupted staging directories may occupy quota. No automatic pruning of imported media.
- CLIENT QA REQUIRED: Windows 10 build 19045 only, manually select imported clip and start primary-screen playback. Existing visible shell-owned WorkerW behind icons must be empty. No creation request, floating fallback, Explorer modification or desktop wallpaper API. Layer loss stops playback. Start manually after topology changes. In-process WPF decoding, no resource isolation or hardware decoding guarantee. Only use trusted local media in this draft.
- CLIENT QA REQUIRED: active widget host retries every two seconds for 30 seconds after retirement, and on display changes. Hide cancels recovery. A changed layout file blocks reapplication. No restoration from a prior process.
- IMPLEMENTED: Modes / Gaming Boost stops previews, cancels remaining imports, pauses the live clip and retires desktop cards. Return restores owned resources subject to layout and fullscreen checks. No service, process, network or power changes. No persistent recovery journal, game detection or performance claim.
- IMPLEMENTED: read-only System Care analysis of named NEXORA MP4 cache entries older than seven days. Logical bytes only. No deletion, quarantine, broad temp scan or claim of reclaimed space. Existing preview lifecycle cleanup is separate.

## Isolated acceptance on Windows 10 19045
1. Use a disposable standard-user session. Record build, DPI, available monitors and baseline idle CPU, working set, GPU, VRAM and disk. Import a known-good short silent H.264 project, a duplicate, a Web and a Scene project. Verify report, original hashes, repeated library listing and preview.
2. Start the clip, minimize Studio to tray, verify two loops behind icons, icon clicks, Win+D twice and no taskbar overlay. If unavailable, verify an explicit refusal and record the missing layer. Test fullscreen pause/resume, Stop, exit and unchanged Windows background.
3. Apply clock/calendar to different monitors. Disconnect and reconnect, restart Explorer in the disposable session, and verify one instance each. Repeat after Hide and after changing the layout externally. Expect no resurrection. Verify across 100/150% DPI.
4. Toggle Gaming Boost twice, also while fullscreen, hide widgets during pause, and compare owned activity before/during/after. Do not infer game FPS from these counters. Verify no service changes. Repeat cache analysis on synthetic data and verify byte-for-byte preservation.
5. Collect client screenshots, idle and playing resource traces and installer lifecycle evidence before signoff. No public release.

References: [Workshop folders](https://help.wallpaperengine.io/en/steam/backup.html), [Web properties](https://docs.wallpaperengine.io/en/web/customization/properties.html), [Windows cleanup](https://learn.microsoft.com/windows-server/administration/windows-commands/cleanmgr).
### Wallpaper Studio: независимые сеансы мониторов
- Выбрать монитор в галерее, выбрать обои и нажать «Установить». Другой монитор можно настроить отдельно. «Пауза» и «Остановить» относятся только к экрану, выбранному сейчас. Для замены обоев на занятом экране сначала остановить сеанс на этом экране.
- Один сеанс на дисплей: отдельный HWND, источник, часы GIF, ручная пауза, таймер контроля и снимок исходного фона. Полноэкранное окно приостанавливает анимацию только на закрытом им мониторе; игровой режим приостанавливает все анимированные сеансы.
- WorkerW не считается свободным, если обнаружен неизвестный дочерний HWND, чужой процесс или пересечение с соседними обоями. После чтения медиа положение и родитель проверяются заново. При исчезновении дисплея или смене его геометрии прекращается затронутый сеанс; воспроизведение не переносится и не возобновляется самовольно. Восстановление исходного фона остаётся под прежней строгой проверкой, включая топологию и выбранное пользователем изображение.
- Для физической приёмки нужны проверка одновременного размещения на двух экранах, разные DPI, Stop одного экрана без изменений на другом, переподключение и проверка отсутствия последнего кадра после остановки. Smoke проверяет маршрутизацию кнопки Stop и переключение между резервами без доступа к Explorer и обоям Windows.
### System Care: предварительный план
«Подготовить план без удаления» фиксирует список подходящих копий MP4 и их логический размер. Флажок действует только для этого списка и сбрасывается при выходе со страницы, игровом режиме и после запуска. Новые файлы не добавляются; изменённые, занятые, чужие и старые копии без контрольной отметки не удаляются. Очистка после подтверждения повторно сверяет идентичность файла, его структуру и содержимое. Отмена останавливает дальнейшее удаление и показывает, что уже обработано; ранее удалённое не восстанавливается. Локальный журнал хранит только числа без путей. Другие категории и анализ дисков не входят в этот этап.
### Wallpaper Studio: большие галереи
Сетка создаёт карточки для видимых строк и небольшого запаса, миниатюры по-прежнему загружаются только в видимую область. При массовом изменении фильтра или сортировки используется одно обновление списка, сохраняя выбранные обои, если они остаются в выдаче. Автоматический smoke на Windows проверяет 100, 500, 1000 и 5000 синтетических карточек, переход к концу и обратно, замену/перестановку элементов, пустой результат и реальные контролы поиска и сортировки. В начале списка в локальной конфигурации создавалось 12 контейнеров для каждого размера. Это проверка разметки с метаданными, а не измерение работы с 5000 реальными файлами. Лимиты импорта не изменены.
### Wallpaper Studio: профили живых обоев
Eco допускает источники MP4 до 720p/30 FPS и ограничивает GIF до 15 FPS. Balanced: 1080p/30 и GIF до 24. Quality: 1440p/60 и GIF до 30. Ultra сохраняет прежний MP4-бюджет (до 3840 по стороне, 8 294 400 пикселей и 60 FPS) и GIF до 60. Custom задаёт допустимое разрешение и частоту. В старых настройках без профиля применяется Ultra, чтобы сохранить совместимость; новое ограничение действует при следующем запуске. Каждый профиль хранится для пары обои–монитор.
Лимит сверяется до запуска декодера, по размерам и по самому короткому кадру в таблице MP4; приложение не перекодирует ролики и не регулирует реальную VRAM или скорость композиции. Событие блокировки Windows ставит активное воспроизведение на паузу; разблокировка не отменяет ручную паузу, игровой режим или полноэкранное перекрытие. Изолированная QA проверяет модели и часы, не блокируя рабочий сеанс. Реальные lock/unlock, адаптация по нагрузке и VRAM требуют отдельной проверки/реализации.


### Wallpaper Studio: плейлисты
Вкладка «Плейлисты» позволяет создать или переименовать список, добавить обои из библиотеки, изменить порядок и выбрать интервал от 10 секунд до суток. Выбранному монитору можно назначить список и вручную его запустить, приостановить, перелистнуть или остановить. Другие дисплеи не меняются. Текущая позиция запоминается при остановке или штатном закрытии; после перезапуска автозапуска нет. Скрытые и отсутствующие медиа пропускаются, декодирование неудавшегося файла не повторяется в том же сеансе. Таймер не догоняет пропущенное время после паузы, блокировки или Gaming Boost. Удаление списка не удаляет файлы обоев.
Воспроизведение использует прежние проверки слоя Windows и восстановления фона. Переход не бесшовный: предыдущие обои останавливаются перед запуском следующих. Проверены алгоритм, сохранение и кросс-сборка; физическое переключение на нескольких дисплеях требует клиентской приёмки.


### System Care: анализ выбранной папки или диска
Пользователь выбирает локальную папку или корень диска вручную. Анализ использует только свойства файлов: показывает логический объём, количество файлов и папок, 12 крупнейших вложенных папок первого уровня и 12 крупнейших файлов. Это не объём, который можно освободить: сжатие, разрежённые файлы и жёсткие ссылки могут давать другое фактическое потребление. В отчёте только относительные пути, результат не сохраняется в журнал. Ссылки, точки перенаправления, офлайн-файлы и недоступные ветви пропускаются. Есть отмена и пределы глубины, времени и числа элементов; при достижении предела результат отмечается как частичный. Анализ ничего не удаляет и не добавляет личные файлы в план очистки.


### Gaming Boost: игровая библиотека
Локальная библиотека хранит до 24 выбранных EXE с независимым авто-режимом и названием. Предыдущий одиночный выбор сохраняет прежний opt-in при первом переходе. Файлы Steam, Epic и GOG читаются только после выбора соответствующей папки; это подсказки, а не исчерпывающий поиск или команды на запуск. У Steam обязательно вручную выбирается EXE. Подтверждение EXE требуется и для остальных подсказок. Добавление не включает авто-режим автоматически.
Состояние проверяется только у включённых профилей: точный путь и текущий Windows-сеанс. Две подряд подтверждённые проверки без игр завершают автоматический режим; неопределённое состояние не считается выходом. Ручной режим не выключается автоматически. История хранит до 40 завершённых автоматических сессий NEXORA (название, время, длительность), не общую активность пользователя. NEXORA не запускает игры, не останавливает другие программы и не меняет службы. Покрытие манифестов проверено на синтетических примерах, физическая игровая приёмка и замеры FPS не выполнены.


System Care показывает до 20 последних агрегированных итогов очистки из обычного локального журнала. Пути, названия файлов и посторонние события не отображаются. Подробнее о показателях процесса NEXORA: [Performance Center](performance-center.md).
