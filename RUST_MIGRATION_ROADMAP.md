# Переход на Rust только при паритете и выигрыше

| Этап | Что переносим | Условие продолжения |
|---|---|---|
| V10 | Сканер без удаления, форматные валидаторы, телеметрия и отдельный эксперимент FFI | Идентичность форматов и права доступа; сравнение Release на том же входе и компьютере, отдельно оверхед ABI |
| V11 | System Care | Паритет безопасности: reparse, ссылки, ADS, устойчивость к гонкам, гарантии очереди планов. До допуска, только managed-исполнение |
| V12 | Gaming Boost, Recovery, Networking | Бounded privileges, восстановление после смены PID и сбоя, точность источников метрик без настройки чужого трафика |
| V13 | Wallpaper и Widgets | Реальный DXGI/WPF сравнительный прогон, кадры PresentMon, частота/DPI/отключение монитора и сохранность памяти |
| V14 | Самостоятельный Background Host | Подтверждённое снижение памяти/CPU при закрытом WPF, ACL, отзыв доступа, Windows/Sleep и аварийные сценарии |
| V15+ | Исследование полной замены UI | Отдельное решение, только после замеров, функционального паритета и приёмки |

UI-ветку не выбираем в V10: Slint, egui, iced, Tauri, WinUI/Win32 и собственный Direct2D/D3D сравниваем на одной реальной панели с треем, несколькими экранами и анимацией. Решение зависит от RAM/CPU/GPU, DPI, клавиатуры/UI Automation, многоэкранности, лицензирования, встроенного WebView и стоимости сопровождения. Минимальный пример сам по себе нерепрезентативен.

Сравниваем обычные Release-профили с одинаковыми правами и ограничениями. [Cargo profiles](https://doc.rust-lang.org/cargo/reference/profiles.html), [PGO](https://doc.rust-lang.org/rustc/profile-guided-optimization.html) и LLVM допускают тест LTO, codegen-units, opt-level и PGO отдельными перестройками; не включаем их без сравнения размера, времени запуска и стабильности выборки. Никаких AVX-512 на целевом ПК. WPR/WPA и ETW пригодны для GC/пробуждений/диска; PresentMon фиксирует внешний тайминг презентации, а не самим приложением подсчитанные кадры. [WPR](https://learn.microsoft.com/windows-hardware/test/wpt/windows-performance-recorder), [WPA](https://learn.microsoft.com/windows-hardware/test/wpt/windows-performance-analyzer), [PresentMon](https://github.com/GameTechDev/PresentMon).
