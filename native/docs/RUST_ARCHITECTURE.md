# NEXORA V10: нативный пилот, не новый продукт

WPF, .NET и C# System Care остаются главной реализацией. Обычная сборка и установщик не включают Rust DLL. Из отдельной сборки с явно заданным DLL и SHA-256 можно вручную запустить проверку в Diagnostics: два форматных примера сравниваются с C#, затем читаются показатели текущего процесса и ограниченная метаинформация собственного каталога предпросмотра. Нет сигнала запуска фонового процесса, записи в настройках или удаления. Неудачный пилот не отключает C#.

- `nexora-cleanup`: два валидатора диагностических форматов и наблюдение одного NTFS-каталога. Видимые результаты не являются утверждённым списком на удаление.
- `nexora-telemetry`: read-only Windows snapshot с монотонным временем, RAM, CPU и показателями текущего процесса. Нет независимого таймера на каждый виджет.
- `nexora-native-ffi`: небольшая версия C ABI с проверкой размеров, один пакет диагностических записей и структуры для сканирования/телеметрии.
- `nexora-host`: отдельный необязательный эксперимент с приватными наследуемыми каналами. Он читает показатели себя, не чужого процесса. Не связан с автозапуском Studio.
- `nexora-bench`: отдельный Release-стенд на тех же валидаторах, не тест игры или скорости WPF.

DLL выбрана для первого работающего интеграционного сценария: меньше отдельных компонентов доставки и пересечений IPC, прямой замер процесса NEXORA. Цена: DLL разделяет процесс и отказ с WPF, CLR всё равно запущен. Приватный дочерний Rust процесс уточняет протокол будущего внешнего сервиса, но пока не заменяет фоновый жизненный цикл Studio. Сравнить потребление процессов на физическом Windows предстоит отдельно.

## Источники и решения

- [Rust Book](https://doc.rust-lang.org/book/), [Nomicon](https://doc.rust-lang.org/nomicon/ffi.html), [Cargo Book](https://doc.rust-lang.org/cargo/): владение, C ABI, workspace и строгий lockfile.
- [Windows Rust](https://learn.microsoft.com/en-us/windows/dev-environment/rust/), [windows-rs](https://github.com/microsoft/windows-rs), [API rust bindings](https://microsoft.github.io/windows-docs-rs/), [Win32](https://learn.microsoft.com/en-us/windows/win32/): для небольшого пилота единственные зависимости внутренние; использовать официальные bindings для расширенного COM, когда их объём и поддерживаемые Windows API обоснованы.
- [.NET native interop](https://learn.microsoft.com/en-us/dotnet/standard/native-interop/) и [Native AOT](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/): отдельные хосты можно сравнить с функциональным C# Release/AOT; не считать перевод WPF на Native AOT автоматически поддержанным.
- [DLL loading](https://learn.microsoft.com/en-us/windows/win32/api/libloaderapi/nf-libloaderapi-loadlibraryexw): отдельный абсолютный путь и поиск зависимостей только в System32. Не меняем глобальный режим поиска.
