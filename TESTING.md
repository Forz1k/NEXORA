# NEXORA: проверки и приёмка

## Foundation 0.1.0: что проверяет автоматизация

| Проверка | Как повторить | Граница проверки |
| --- | --- | --- |
| Ядро: сохранение, чтение, бэкап, откат на настройки по умолчанию, отказ при новой схеме, валидация, лог | dotnet run --project tests/Nexora.Foundation.Tests -c Release | Файловые сценарии идут в отдельной временной папке и не меняют реальный профиль. |
| Сборка, анализаторы .NET, аудит NuGet | Windows Foundation; warnings as errors, аудит прямых и транзитивных зависимостей | Аудит NuGet не подтверждает безопасность приложения, SDK или установщика. |
| Публикация Windows x64 | Windows Foundation на windows-2025 (Windows Server 2025 x64) | Self-contained сборка; раннер не заменяет клиентскую Windows 10. |
| Inno Setup, тихая установка, настоящий WPF-процесс из установленного пути и удаление | setup/verify-windows.ps1 | Проверяется ограниченный сценарий запуска, а не внешний вид, поведение трей-иконки или перезагрузка Windows. |
| Удаление записи автостарта | Скрипт создаёт только контролируемую запись на эфемерном GitHub-hosted runner и проверяет её удаление | Не доказывает запуск при входе или отсутствие вмешательства в другое стороннее ПО. |

Скрипт на Windows запускается из PowerShell 7 **под чистой тестовой учётной записью** без текущего экземпляра NEXORA. Нужны .NET 10 SDK и Inno Setup 6 (ISCC.exe в стандартном каталоге). Если существующая установка обнаружена, скрипт остановится. Установщик не требует прав администратора. Удаление оставляет настройки и журналы в профиле намеренно.

    ./setup/verify-windows.ps1 -OutputDirectory (Join-Path $env:TEMP "nexora-test-$([guid]::NewGuid())")

Артефакты на приватном GitHub доступны только пользователям с доступом к репозиторию. Успешная проверка создаёт установщик, SHA256SUMS.txt и build-info.json; отчёт сборки не является криптографической аттестацией, SHA-256 не заменяет подпись издателя. Установщик включает исходные уведомления и лицензии точных версий использованных пакетов .NET; публичный релиз, юридическая проверка полного набора уведомлений и подпись пакета отдельно. Workflow не имеет разрешений на запись и не публикует релизы. Перед слиянием сверять успешный запуск с точным SHA PR и отдельно подтверждать Windows 10.

## Обязательный прогон 0.1 на Windows 10 x64

1. Установить от стандартного пользователя. Проверить путь, меню «Пуск», «Установленные приложения». Запустить, закрыть окно в трей, восстановить, затем выйти через меню трея. После выхода процесс завершается. Запуск второго экземпляра не создаёт дубликат.
2. Проверить тёмную/светлую/системную темы, акцент, отключение motion, клавиатуру и индикатор фокуса. Проверить 1024×768, 1920×1080 и 2560×1440, 100/150/200% DPI. Сделать скриншоты настоящего окна без личных файлов и уведомлений.
3. Подключить второй монитор с отличающимся DPI, изменить основной, отключить монитор при открытом окне. Сверить обновление списка и отсутствие выхода окна за пределы первой доступной рабочей области.
4. Включить автозапуск, выйти из Windows, войти (или перезагрузить), проверить один экземпляр в трее; отключить и повторить. Перезапустить Explorer и убедиться, что значок восстанавливается. Выполнить под обычным пользователем, не трогать автозапуск других приложений.
5. Перезагрузить приложение с изменённой темой. Принудительно завершить процесс в тестовой учётной записи, повредить копию тестовых настроек и проверить поведение восстановления, журнал и запуск без сбоя. Не повреждать рабочий профиль.
6. Установить поверх предыдущей тестовой сборки, продолжить с сохранённым профилем. Удалить через «Установленные приложения», проверить отсутствие EXE, ярлыка и своей записи автозапуска; данные профиля сохраняются до явного удаления. Эти проверки использовать только в тестовой учётной записи или на отдельной VM.
7. Проверить не менее двух часов работы, включая сон, пробуждение и блокировку. Измерить 60 секунд открытого окна и 60 секунд в трее после минуты прогрева: средний CPU и private working set, конфигурацию, версию Windows и версию приложения. Цели CPU ≤1% и базовая память ≤150 МБ не выдавать за фактический результат.

## Что требует отдельной приёмки

- Основная цель Windows 10 22H2 x64 (19045); Windows 11 x64 вторична. Сборки Windows 10 раньше 19045 не заявлены. Адаптеры/драйверы и смешанный DPI проверять на настоящих устройствах.
- Foundation не меняет обои, проводник, курсоры, панель задач или настройки дисплеев. Резервное копирование и восстановление каждого изменяемого системного параметра становится обязательным на том этапе, где это изменение впервые вводится. Публикация только после согласования владельцем.
- Для следующего этапа дополнительно понадобятся измерения аппаратного декодирования, энергопотребления, FPS и игровой автопаузы. Для 0.6 отдельно нужны реальные контроллеры RGB и тестирование согласования с vendor SDK.

## Прогон без SDK на Windows 10 22H2 x64

На отдельной одноразовой ВМ Windows 10 22H2 x64 со снимком и интерактивной
сессией обычного пользователя запустить скрипт PowerShell 5.1/7:

    .\setup\accept-win10.ps1 -DisposableMachine -InstallerPath C:\QA\NEXORA-0.1.0-win-x64-setup.exe -ExpectedSha256 <SHA256_ИЗ_CI> -OutputDirectory C:\QA\evidence

Только установщик, SHA-256 и скрипт из доверенного приватного прогона.
Скрипт проверяет точный build клиента, отсутствие установленной NEXORA и профиля,
хэш артефакта, установку и запуск, сохраняет скриншот, снимок окна и показатели
60-секундного простоя, потом удаляет тестовое приложение и проверяет, что
его файлы и запись удаления исчезли. Нужен свежий каталог вне папки установленного
приложения. Хэш защищает от подмены относительно CI, но не заменяет подпись издателя.

**Граница:** этот прогон не проверяет жесты, подключение реальных мониторов,
смешанный DPI, восстановление Explorer/трея после перезапуска, автозагрузку
после входа и влияние на игры. Для повторяемой приёмки запускать UI-сценарии
из интерактивной сессии изолированной ВМ, сохранять отчёты и восстанавливать
снимок между кандидатами; физическое железо проверять отдельно.
Не запускать собственный постоянный runner для непроверенного PR.

## Wallpaper groundwork (draft 0.2)
- Navigate «Обзор» → «Библиотека обоев», import a local still PNG, select it, and verify the image and original pixel dimensions. Relaunch NEXORA and verify the same library item is present.
- Import the same bytes from a second filename; the library should contain one item. Remove a copy only after confirmation, and verify the source is unchanged. Check invalid PNG, bad checksum, APNG and excessive dimensions; none should be added.
- The installed WPF smoke uses an isolated generated PNG and checks navigation, the local copy, decoding and cleanup. Safe-mode UI has no import/delete; the synthetic smoke itself writes only to a new temporary test directory.
- Check keyboard and high DPI on client Windows. Default library and safe mode do not apply wallpaper. The opt-in experiment does not run in Server smoke or automatically on startup.
- Preview target selection uses attached displays only. Switch between landscape and portrait, try fit/fill, and detach a screen: the preview should fall back to the original proportions rather than select another screen silently. Native monitor discovery is not exercised by synthetic Server smoke; its portrait target is a fixture.

### Native experiment: apply and restore a static image
Use a disposable local Windows 10 desktop with one active screen and an existing static PNG/JPEG/BMP. Start the selected private build with `--experimental-wallpaper`; choose the actual screen and a managed PNG. The app preserves the original sizing mode. Check confirmation, visible change and restore after restarting NEXORA without the flag. Repeat after changing the Windows wallpaper independently (NEXORA must not overwrite it on restore) and after moving the original test file (the archive should be used and retained if Windows is displaying it). Verify that a solid color, slideshow, span, remote session and second active monitor do not allow unsafe writes.
Simulated transaction tests cover backup-before-write, stale state, changes outside the app, fallback to the saved copy, and recoverable partial failures. None substitutes for the native checks above. This uses the documented [Windows Desktop Wallpaper interface](https://learn.microsoft.com/windows/win32/api/shobjidl_core/nn-shobjidl_core-idesktopwallpaper).

### GIF preview
Windows smoke decodes two generated frames with distinct pixels, checks the delay floor, and exercises safe-mode lockout. On client Windows also try a GIF with transparency and partial updates, rapid frames, and a broken file. Playback is explicit; pause, minimize, close to tray and navigate away. The next open should not play in the background. MP4/WebM and moving wallpaper are not included.

### MP4 preview — native decoder is not verified by Server smoke
Structural fixtures exercise the silent AVC preflight, local sample offsets, data-reference refusal, frame limits and temporary copies. They are intentionally not decodable H.264. On client Windows use a short local, non-fragmented, silent H.264 test clip, verify frames actually advance, pause/resume, then minimize, leave the page and close to tray. Confirm original bytes unchanged, no background playback and no decoder use in safe mode. Test unavailable codecs and malformed inputs. No MP4 is applied to the desktop.

### Playback guard
Use the existing client harness with `-VerifyForegroundPolicy` in the disposable Windows 10 VM. It runs the GIF preview through the actual library twice with a separate synthetic borderless window (first smaller than the selected screen, then covering that screen). The harness independently requires the fixture's exact HWND and rectangle to own native foreground, checks the distinct UI reason and paused state before closing the fixture, and verifies playback stays paused after NEXORA regains focus. If a VM will not activate the test window automatically, click the blue fixture inside the VM; no confirmed foreground is a failed setup, not a feature pass. Omitting the switch records a skip. The report's `foregroundPolicyVerified` is separate from MP4 and ordinary library results. No other application's content or titles are captured.

Also test an overnight preview window, invalid or equal times and transition past the end while playing. It must pause without capturing any app titles or automatically resuming. This saved local rule controls previews only. Reopen the app and confirm the same hours are loaded without any automatic playback.

### Synthetic inputs for the next Windows 10 run
On a disposable Windows machine generate images without any personal media or downloads:

    powershell -NoProfile -File ./setup/New-WallpaperFixtures.ps1 -OutputDirectory C:\QA\NexoraFixtures

The destination must not exist. The script creates landscape and portrait PNGs, a two-frame GIF, a deliberately invalid PNG and a SHA-256 manifest. Supplying `-FfmpegPath` with a verified local executable optionally adds a silent H.264 test clip. It never installs or downloads a codec. These fixtures are also produced in private CI (without FFmpeg) for use in the client lab; a fixture file alone is not proof of playback.

- For an attached pair of displays, choose «Все экраны» in preview and compare both outlines against Windows arrangement; try negative coordinates and a detached display. This is a mock-up only, never an apply target.

### Repeatable client UI acceptance
Run `setup/accept-wallpaper-client.ps1` from Windows PowerShell 5.1 under a clean standard user on a disposable interactive Windows 10 22H2 x64 desktop. Pass the verified private installer path, exact SHA-256, fresh output directory and `-DisposableMachine`. It generates its own test files, checks the installed UI through the application-owned picker, does not change Windows wallpaper, and uninstalls afterward. It is parsed by CI but must actually run on the Windows 10 client before its results are claimed. Actual static desktop changes, hardware/topology, MP4 decoding and fullscreen pause remain separate acceptance steps.

- Normal restore does not write if Windows reports another path or the file at the applied path no longer matches the recorded SHA-256. A legacy journal without a digest keeps its snapshot and offers explicit recovery instead of an automatic write. Test a same-path replacement using only a synthetic managed copy in a disposable Windows VM; verify unchanged bytes while the other screen restores normally. The separate manual recovery asks for confirmation of the currently reported wallpaper path, and aborts if the reported path changes before the write.

- With a wallpaper recovery record pending, silent uninstall must leave the app, registry entry and snapshot intact. Interactive uninstall defaults to keeping NEXORA so the user can restore first; if removal is explicitly chosen, the uninstaller does not change Windows wallpaper or delete the recovery files. This guard uses Inno's documented [uninstall initialization event](https://jrsoftware.org/inno-setup/documentation/topic_scriptevents.htm).

- Set different images in the draft plan, restart, and reconnect monitors in a different arrangement. Assignments must follow the actual physical display identity, not its index or coordinates. Verify that detaching temporarily retains the plan, referenced image copies are not deletable, and explicit clearing removes assignments only. No draft may call the Windows setter.

### Optional GIF process baseline in the client VM

Add `-PerformanceSeconds 30` (range 15–120) to the same clean-client command to sample the installed process with a loaded and paused GIF, during explicit playback, and after leaving the library. Each phase has a short warm-up and records the actual interval, cumulative process CPU, working set and private bytes. The harness stops if the dedicated test app loses focus or changes playback state. It writes `gif-process-measurement.json` only after all three phases; partial progress in `checks.log` is not a complete result.

This is a before/playing/after diagnostic for the supplied two-frame 1×1 fixture. CPU is normalized by the VM's logical CPUs. Private bytes are not private working set. The test does not measure rendered frame changes, monitor refresh, GPU decode, energy, game frame times, long idle or sleep, and has no performance pass threshold. Keep these separate from true desktop animation acceptance.

### Native experiment: multiple displays in a Windows 10 VM
With two attached virtual displays and ordinary static backgrounds, populate the draft plan with one PNG for each display. Only an explicit `--experimental-wallpaper` launch and confirmation can apply it. Verify visual results on both displays, then disconnect one and restore the other without discarding the detached display's snapshot. Reconnect and finish recovery. Reconfigure one wallpaper outside NEXORA and verify default recovery does not overwrite it. Simulated tests must inject a partial write and show that all required copies existed before the first write. Neither CI nor a single virtual display verifies the two-display Windows behavior. No physical PC is used for acceptance.

The 0.2 draft package is named `NEXORA-0.2.0-win-x64-setup.exe` so it cannot be confused with the Foundation soak candidate. Package numbering does not tag or release the build. Always validate the exact installer SHA-256 from the private workflow.

- When a display's background was changed outside NEXORA, default batch recovery must not replace it. The separate manual action is available on the selected active display with a saved snapshot, requires confirming the current background, and must leave the other displays and unresolved snapshots unchanged.

- For an optional native MP4 decoder check, add `-SyntheticMp4Path` and `-ExpectedMp4Sha256`. Use the generated, silent 320×180 H.264 fixture (2 seconds), transferred from a trusted source into the isolated VM. The script requires the native player to announce 320×180, reach the end and clean up its temporary copy on navigation; the source hash must stay unchanged. Without the fixture the report explicitly records MP4 as skipped. This does not measure rendered frame changes, hardware decoding, or background wallpaper; observe those separately in the VM.

- When the display arrangement changes, Windows may briefly disagree internally about active screens. The library drops the old targets immediately on mismatch and retries the read at most three times without making a desktop write. Check that safe original preview remains usable during the transition and that screen-specific choices return when enumeration stabilizes; no different screen is automatically selected. An unresolved mismatch still prevents applying a plan.


### Isolated desktop GIF layer probe (not a product mode)

Windows exposes a static image-file API via [IDesktopWallpaper::SetWallpaper](https://learn.microsoft.com/windows/win32/api/shobjidl_core/nf-shobjidl_core-idesktopwallpaper-setwallpaper), not a GIF renderer. The disposable VM probe only observes the existing Explorer window hierarchy. If exactly one eligible layer is already present below the icons, it can create an owned, disabled, non-activating child in that layer for four to ten seconds. It never issues a shell message, spawns an Explorer layer, re-parents NEXORA, changes wallpaper settings, writes a registry value or accepts user media. Windows [DPI behavior for cross-process window relationships](https://learn.microsoft.com/windows/win32/high-dpi/high-dpi-desktop-application-development-on-windows) is a reason to keep the probe separate from NEXORA.

Run first from a clean standard local account on a disposable Windows 10 19045 x64 VM with one display and a VM snapshot. Use Windows PowerShell 5.1 in STA mode:

    powershell.exe -NoProfile -STA -File ./setup/probe-desktop-gif.ps1 -DisposableMachine

If inspection finds an eligible layer, repeat with `-ShowSyntheticGif` and visually observe the bounded animation, stationary desktop icons above it, input reaching the icons, no focus stolen, and the original wallpaper remaining unchanged after exit. A synthetic square is driven by two decoded GIF frames, with a limited change rate. Additional checks: close the probe, open a real fullscreen window, and separately restart Explorer or change topology while it runs; the probe must discard its own surface. Use only a separate VM, not the user's normal desktop. No eligible host or load failure is an unsupported setup; don't force Explorer to create one. Compiler success or paint counts alone never prove visual desktop layering or product readiness.
