# Контроль зависимостей Rust

Стабильный Rust 1.100.1, Cargo.lock, edition 2024, Windows MSVC x64. Никаких AVX-512, ночных компиляторов, скачиваемых rule packs или новых сторонних crate. Cargo использует `--offline --locked` после получения зафиксированного компилятора. Граф `cargo metadata`: только внутренние crates проекта и стандартная библиотека toolchain; зависимости официального Windows API — системные библиотеки. Манифест компилятора и архивы SDK фиксируются в журналах проверки; проверка SHA-256 загрузок не равна подписи издателя.

Отдельный прогон cargo-audit/cargo-deny на registry graph не заявлен: registry crate отсутствуют. На первом добавлении внешней зависимости требуется записать SPDX, закреплённый источник/версию, транзитивный граф/размер и выполнить проверки advisories и лицензий; Rust, bindings, redistributable runtime и PresentMon рассматриваются раздельно. Тестовые программы и средства профилирования не попадают в обычный WPF-установщик.

Ссылки: [Cargo lockfile](https://doc.rust-lang.org/cargo/guide/cargo-toml-vs-cargo-lock.html), [RustSec/cargo-audit](https://github.com/RustSec/rustsec), [cargo-deny](https://github.com/EmbarkStudios/cargo-deny), [Rust license](https://www.rust-lang.org/policies/licenses).
