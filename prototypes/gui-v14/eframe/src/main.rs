#![forbid(unsafe_code)]
use eframe::egui::{self, RichText};
use serde::Deserialize;

const SOURCE: &str = include_str!("../../fixture/dashboard.json");
const IDS: [&str; 6] = ["overview","system-care","gaming-boost","processes","widgets","settings"];

#[derive(Deserialize)]
struct Fixture { schema: String, scope: String, pages: Vec<Page> }
#[derive(Deserialize)]
struct Page { id:String, title: String, summary: String, items: Vec<Row> }
#[derive(Deserialize)]
struct Row { label:String, value:String, detail:String }

impl Fixture {
    fn load() -> Result<Self, Box<dyn std::error::Error>> {
        let data: Self = serde_json::from_str(SOURCE)?;
        if data.schema != "nexora.gui.fixture.v14" ||
            data.pages.iter().map(|p|p.id.as_str()).ne(IDS) ||
            data.pages.iter().any(|p|p.items.len()!=3) {
            return Err("invalid research fixture".into());
        }
        Ok(data)
    }
}

struct Research { fixture: Fixture, selection: usize, qa: bool, rendered: usize, readiness: u8, graphics: serde_json::Value }

// Keep foreground and surface colors paired. The host can report a light theme
// even when the framebuffer clears to black (notably on the Windows CI adapter).
use egui::Color32;
const GROUND: Color32 = Color32::from_rgb(20, 23, 33);
const PANEL: Color32 = Color32::from_rgb(34, 39, 54);
const SELECTED: Color32 = Color32::from_rgb(66, 54, 100);
const INK: Color32 = Color32::from_rgb(244, 246, 255);
const SECONDARY: Color32 = Color32::from_rgb(207, 213, 230);
const ACCENT: Color32 = Color32::from_rgb(201, 186, 255);

fn configure_appearance(ctx: &egui::Context) {
    ctx.set_theme(egui::ThemePreference::Dark);
    ctx.set_visuals_of(egui::Theme::Dark, egui::Visuals { panel_fill: GROUND, ..egui::Visuals::dark() });
}

impl Research {
    fn draw(&mut self, ui: &mut egui::Ui) {
        egui::Frame::new().fill(GROUND).inner_margin(20.).show(ui, |ui| {
            ui.set_min_size(ui.available_size());
            ui.label(RichText::new("NEXORA · STUDIO RESEARCH V14").color(ACCENT).strong().size(21.));
            ui.add_space(12.);
            ui.horizontal_wrapped(|ui| {
                for (i,p) in self.fixture.pages.iter().enumerate() {
                    let selected = i == self.selection;
                    let response = ui.add(egui::Button::selectable(selected, RichText::new(&p.title).color(INK))
                        .fill(if selected { SELECTED } else { PANEL }));
                    if response.has_focus() || response.hovered() {
                        ui.painter().rect_stroke(response.rect, 3., egui::Stroke::new(1.5, ACCENT), egui::StrokeKind::Inside);
                    }
                    if response.clicked() { self.selection = i; }
                }
            });
            ui.separator();
            let page=&self.fixture.pages[self.selection];
            ui.add_space(14.);
            ui.label(RichText::new(&self.fixture.scope).color(ACCENT).size(12.));
            ui.heading(RichText::new(&page.title).color(INK).size(33.));
            ui.label(RichText::new(&page.summary).color(SECONDARY));
            ui.add_space(16.);
            egui::ScrollArea::vertical().show(ui, |ui| {
                for row in &page.items {
                    egui::Frame::group(ui.style()).fill(PANEL).show(ui, |ui| {
                        ui.set_min_width((ui.available_width()-20.).max(0.));
                        ui.label(RichText::new(&row.label).color(ACCENT));
                        ui.label(RichText::new(&row.value).color(INK).strong().size(20.));
                        ui.label(RichText::new(&row.detail).color(SECONDARY));
                    });
                    ui.add_space(8.);
                }
            });
        });
    }
}

impl eframe::App for Research {
    fn ui(&mut self, ui: &mut egui::Ui, _frame: &mut eframe::Frame) {
        if self.qa {
            // Render each page in order before closing. This does not claim user input or a screenshot.
            self.selection=self.rendered.min(self.fixture.pages.len()-1);
        }
        self.draw(ui);
        if !self.qa && self.readiness < 2 {
            self.readiness += 1;
            if self.readiness == 2 {
                println!("NEXORA_GUI_READY v15 egui");
            } else {
                ui.ctx().request_repaint();
            }
        }
        if self.qa {
            self.rendered += 1;
            if self.rendered > self.fixture.pages.len() {
                println!("{}", serde_json::json!({"schema":"nexora.egui.ui.v14",
                    "outcome":"PASS", "pages":IDS, "graphics":self.graphics, "scope":"render callbacks on native eframe only; no physical/display performance claim"}));
                self.qa=false;
                self.readiness=2;
                ui.ctx().send_viewport_cmd(egui::ViewportCommand::Close);
            } else {
                ui.ctx().request_repaint_after(std::time::Duration::from_millis(100));
            }
        }
    }
}

fn main() -> Result<(), Box<dyn std::error::Error>> {
    let args: Vec<_> = std::env::args_os().skip(1).collect();
    let fixture=Fixture::load()?;
    match args.as_slice() {
        [one] if one=="--validate-fixture" => { println!("{}",fixture.schema); return Ok(()); }
        [one] if one=="--qa-native" => {}
        [] => {}
        _ => return Err("expected no flag, --validate-fixture or --qa-native".into())
    }
    let options=eframe::NativeOptions {
        viewport:egui::ViewportBuilder::default().with_inner_size([1024.,720.]).with_min_inner_size([360.,400.]),
        ..Default::default()
    };
    #[cfg(windows)]
    let options = {
        let mut options = options;
        let mut config = eframe::egui_wgpu::WgpuSetupCreateNew::without_display_handle();
        config.instance_descriptor.backends = eframe::wgpu::Backends::DX12;
        options.renderer = eframe::Renderer::Wgpu;
        options.wgpu_options.wgpu_setup = config.into();
        options
    };
    let qa=!args.is_empty();
    eframe::run_native("NEXORA GUI Research • egui",options,
        Box::new(move |_cc| {
            configure_appearance(&_cc.egui_ctx);
            #[cfg(windows)]
            let graphics = _cc.wgpu_render_state.as_ref().map(|state| {
                let info = state.adapter.get_info();
                serde_json::json!({"backend": format!("{:?}", info.backend), "adapter": info.name,
                                   "device_type": format!("{:?}", info.device_type)})
            }).unwrap_or(serde_json::Value::Null);
            #[cfg(not(windows))]
            let graphics = serde_json::json!({"backend": "OpenGL"});
            Ok(Box::new(Research {fixture,selection:0,qa,rendered:0,readiness:0,graphics}))
        }))?;
    Ok(())
}

#[cfg(test)]
mod tests {
    #[test]
    fn exact_order_has_three_read_only_items_each() {
        let data=super::Fixture::load().expect("valid contract");
        assert!(data.scope.contains("No live system telemetry"));
    }
}

#[cfg(test)]
mod contrast {
    use super::*;
    fn luminance(c: Color32) -> f64 {
        let s = |n: u8| { let n = f64::from(n) / 255.; if n <= 0.04045 { n / 12.92 } else { ((n + 0.055) / 1.055).powf(2.4) } };
        s(c.r()) * 0.2126 + s(c.g()) * 0.7152 + s(c.b()) * 0.0722
    }

    #[test]
    fn text_colors_and_focus_clearly_separate_from_all_surfaces() {
        for surface in [GROUND, PANEL, SELECTED] {
            for text in [INK, SECONDARY, ACCENT] {
                assert!((luminance(text) + 0.05) / (luminance(surface) + 0.05) >= 4.5);
            }
        }
    }

    #[test]
    fn each_page_paints_explicit_text_and_surfaces_even_on_a_light_host() {
        let ctx = egui::Context::default();
        ctx.set_theme(egui::ThemePreference::Light);
        configure_appearance(&ctx);
        let mut app = Research { fixture: Fixture::load().unwrap(), selection: 0, qa: false,
            rendered: 0, readiness: 0, graphics: serde_json::Value::Null };
        for i in 0..IDS.len() {
            app.selection = i;
            let mut output = ctx.run_ui(egui::RawInput { screen_rect: Some(egui::Rect::from_min_size(
                egui::Pos2::ZERO, egui::vec2(1024., 720.))), ..Default::default() }, |ui| app.draw(ui));
            output.textures_delta.clear(); // headless draw-list test, no renderer owns the texture deltas
            let shapes: Vec<_> = output.shapes.iter().map(|x| &x.shape).collect();
            for surface in [GROUND, PANEL, SELECTED] {
                assert!(shapes.iter().any(|s| matches!(s, egui::Shape::Rect(r) if r.fill == surface)), "missing surface");
            }
            let page = &app.fixture.pages[i];
            let has = |label: &str, color| shapes.iter().any(|s| matches!(s, egui::Shape::Text(t)
                if t.galley.text() == label && t.opacity_factor == 1.0 && t.galley.job.sections.iter().all(|section| {
                    let foreground = t.override_text_color.unwrap_or_else(|| if section.format.color == Color32::PLACEHOLDER {
                        t.fallback_color
                    } else { section.format.color });
                    foreground == color
                })));
            assert!(has(&page.summary, SECONDARY));
            for nav in &app.fixture.pages { assert!(has(&nav.title, INK)); }
            for row in &page.items {
                assert!(has(&row.label, ACCENT) && has(&row.value, INK) && has(&row.detail, SECONDARY));
            }
        }
    }
}
