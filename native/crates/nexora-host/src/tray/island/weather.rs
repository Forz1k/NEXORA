//! Island never uses the network. It shows the last reading Studio saved after the owner picked a
//! city there: temperature, code, day flag, time and the city name. An old reading is dropped.
use super::Data;
use std::time::{Duration, Instant};

const HEAD: &str = "nexora-island-weather 1";
const MAX_AGE_MINUTES: u64 = 180;

#[derive(Clone, Debug, Eq, PartialEq)]
pub(super) struct Reading {
    pub(super) degrees: i32,
    pub(super) code: u32,
    pub(super) day: bool,
    pub(super) minutes: u64,
    pub(super) city: String,
}
#[derive(Default)]
pub(super) struct Cache {
    read: Option<Instant>,
    value: Option<Reading>,
}
impl Reading {
    /// "<head> <unix seconds> <degrees> <code> <day> <city>"; anything else is no reading.
    pub(super) fn parse(text: &str, now: u64) -> Option<Self> {
        let mut parts = text
            .trim_end()
            .strip_prefix(HEAD)?
            .strip_prefix(' ')?
            .splitn(5, ' ');
        let at: u64 = parts.next()?.parse().ok()?;
        let degrees: i32 = parts.next()?.parse().ok()?;
        let code: u32 = parts.next()?.parse().ok()?;
        let day = match parts.next()? {
            "0" => false,
            "1" => true,
            _ => return None,
        };
        let city = parts.next()?.trim().to_owned();
        // A small clock correction may put the reading slightly ahead of now.
        let minutes = (now + 120).checked_sub(at)?.saturating_sub(120) / 60;
        (minutes <= MAX_AGE_MINUTES
            && (-90..=70).contains(&degrees)
            && code <= 99
            && !city.is_empty()
            && city.chars().count() <= 80
            && !city.chars().any(char::is_control))
        .then_some(Self {
            degrees,
            code,
            day,
            minutes,
            city,
        })
    }
    pub(super) fn temperature(&self) -> String {
        let sign = if self.degrees < 0 { "−" } else { "" };
        format!("{sign}{}°", self.degrees.abs())
    }
    pub(super) fn detail(&self) -> String {
        let text = match self.code {
            0 => "Ясно",
            1 => "Малооблачно",
            2 => "Переменная облачность",
            3 => "Пасмурно",
            45 | 48 => "Туман",
            51..=57 => "Морось",
            61..=67 => "Дождь",
            71..=77 => "Снег",
            80..=82 => "Ливень",
            85 | 86 => "Снегопад",
            95.. => "Гроза",
            _ => "Нет данных",
        };
        if self.minutes < 20 {
            text.to_owned()
        } else {
            format!("{text} · {} мин назад", self.minutes)
        }
    }
}

impl Data {
    /// Called from a Home paint; the small file is looked at once a minute at most.
    pub(super) fn home_weather(&self) -> Option<Reading> {
        let mut cache = self.weather.borrow_mut();
        if self.frame.get().is_some_and(|g| g.morph) {
            return cache.value.clone();
        }
        if cache
            .read
            .is_none_or(|at| at.elapsed() >= Duration::from_secs(60))
        {
            cache.read = Some(Instant::now());
            let now = std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .map_or(0, |v| v.as_secs());
            cache.value = super::look::profile_text("island-weather.txt")
                .and_then(|text| Reading::parse(&text, now));
        }
        cache.value.clone()
    }
    #[cfg(all(test, feature = "gsmtc-media"))]
    pub(super) fn seed_weather(&self, value: Option<Reading>) {
        *self.weather.borrow_mut() = Cache {
            read: Some(Instant::now()),
            value,
        };
    }
}

#[cfg(test)]
mod tests {
    use super::Reading;
    #[test]
    fn a_saved_reading_is_bounded_and_expires() {
        let good = "nexora-island-weather 1 10000 -8 3 1 Нижний Новгород\n";
        let reading = Reading::parse(good, 10_600).unwrap();
        assert_eq!(reading.temperature(), "−8°");
        assert_eq!(reading.detail(), "Пасмурно");
        assert_eq!(reading.city, "Нижний Новгород");
        assert_eq!(
            Reading::parse(good, 13_000).unwrap().detail(),
            "Пасмурно · 50 мин назад"
        );
        assert_eq!(Reading::parse(good, 40_000), None);
        for bad in [
            "",
            "nexora-island-weather 1",
            "nexora-island-weather 1 10000 -8 3 1",
            "nexora-island-weather 1 10000 -8 3 2 City",
            "nexora-island-weather 1 10000 900 3 1 City",
            "nexora-island-weather 1 90000 -8 3 1 City",
            "nexora-island-weather 1 10000 -8 3 1 Ci\u{7}ty",
        ] {
            assert_eq!(Reading::parse(bad, 10_600), None, "{bad:?}");
        }
    }
}
