# Исследование кадрового источника: PresentMon 2.6.1, отдельный v2 CSV
Это отдельный Windows-тест, не переключатель продукта. Обычная NEXORA сохраняет
v1 `MsBetweenPresents`. Запуск исследовательской сборки вне точной ветки hosted CI
отказывает. До появления успешных исходных замеров `displayed_fps` не квалифицирован.

Официальные источники: [CLI 2.6.1](https://github.com/GameTechDev/PresentMon/blob/v2.6.1/README-ConsoleApplication.md),
[описание колонок v2, на которое ссылается 2.6.1](https://github.com/GameTechDev/PresentMon/blob/v2.3.0/README-ConsoleApplication.md#csv-columns),
[исходный код версии](https://github.com/GameTechDev/PresentMon/tree/v2.6.1/PresentMon).
Используется тот же официальный x64 asset 980320 B, SHA-256
`809c339627136cb618b1c702a330045614d90bed42a9a4c74f0d817d8142845a`.
Путь, ACL, SHA и реальное состояние Authenticode проверяются на временном runner.
Не устанавливать на ПК пользователя. Драйверы, перехват игры, захват сетевых пакетов,
права администратора по запросу и сторонние сенсоры не нужны.

* `CPUStartQPC`: оценка начала работы CPU, а не момент вызова Present. Для одной
  собственной A/B-совместимой DXGI/WARP поверхности сравниваются количества строк
  и действительно успешных вызовов Present **только на общем подтверждённом
  интервале времени**, без заявления потактового соответствия.
* `FrameTime = CPUBusy + CPUWait` в данном формате, не продолжительность показа,
  не v1 интервал между Present. Источник может записывать 0 для отсутствующей
  CPU-метрики; тест не вычисляет из неё FPS. Кадры в raw сохраняют исходное значение.
* `DisplayLatency` — время от начала CPU-кадра до показа; валидное 0 не равно NA.
  Не input-to-photon, не серверный пинг и не отдельно измеренное время GPU.
* `DisplayedTime` — длительность показа. Честный обмен: если вывод не предоставляет
  времена показа, обе величины остаются null. FPS показанных кадров оценивается
  отдельно только если восстановлена плотная непрерывная цепочка ≥100
  полных интервалов (начало = CPUStartQPC + DisplayLatency). Даже при отдельных
  значениях длительности целая частота может оставаться недоступной.
* Строка `FrameType=Application` в функции `FrameTypeToString` release 2.6.1
  также используется при NotSet/Repeated. Счётчик таких строк не означает
  подтверждённые отрисованные игрой FPS или отсутствие генерации. Две явные
  маркировки Intel XeSS-FG/AMD AFMF считаются отдельно, не пересчитываются в
  темп генерации. Другие методы генерации, NV Overlay и физический экран не проверены.

Границы: эта проверка не признаёт вторую swapchain, неизвестный формат,
несовпадающий ID, состояние фокуса вне собственной игры-фикстуры, или
невоспроизводимый результат. Исследовательский процесс ограничен существующим
атомарным job/guard и обычным 30s ETW lease. Передача только числовых полей с
относительными QPC после независимой проверки; без абсолютных путей/ID/адресов.
В отчёте источники с разной семантикой никогда не подставляются друг за друга.

Воспроизведение: branch feature/gaming-hub-v2-metrics-qa, scoped Windows job
`nexora-gaming-v2-source-qa.yml`. Вне Windows доступны только таблицы разбора,
8 негативных/положительных сценариев независимого оракула, сборка Studio.
Отсутствие Data не означает нулевую нагрузку. Возможности аппаратной генерации,
реальных игр/VRR/мультимонитора, NVIDIA overlay и допустимый overhead — **NOT_RUN**.

**Initial hosted observation, not a feature claim.** In [the first source run](https://github.com/Forz1k/NEXORA/actions/runs/53130487560) the pinned provider started a real logger and exited normally after 30 seconds; exact query returned 0 while running and 4201 after exit. The Studio receipt said `v2-source-incomplete` with no header. The parser rejects any unrecognized first line as `v2-schema`, and the line reader rejects unterminated bytes. Therefore the original receipt proves **no complete CSV records reached the reader** in that specific run, not “0 FPS” or “the renderer was idle”. The pinned [2.6.1 writer](https://github.com/GameTechDev/PresentMon/blob/v2.6.1/PresentMon/CsvOutput.cpp) opens the output and emits its header on the first printable frame; [upstream frame processing](https://github.com/GameTechDev/PresentMon/blob/v2.6.1/PresentMon/OutputThread.cpp) computes V2 differently from V1. Missing display events on the hosted software renderer are one possible explanation, not a proven driver diagnosis. This change only distinguishes failure modes and preserves bounded same-HWND direct observer counts even if Intel emits no rows. The direct lifetime count is **not** a substitute for missing vendor measurements.
