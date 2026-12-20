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

impl eframe::App for Research {
    fn ui(&mut self, ui: &mut egui::Ui, _frame: &mut eframe::Frame) {
        if self.qa {
            // Render each page in order before closing. This does not claim user input or a screenshot.
            self.selection=self.rendered.min(self.fixture.pages.len()-1);
        }
        let accent=egui::Color32::from_rgb(180,161,255);
        egui::Frame::new().inner_margin(20.).show(ui, |ui| {
            ui.label(RichText::new("NEXORA · STUDIO RESEARCH V14").color(accent).strong().size(21.));
            ui.add_space(12.);
            ui.horizontal_wrapped(|ui| {
                for (i,p) in self.fixture.pages.iter().enumerate() {
                    if ui.selectable_label(i==self.selection,&p.title).clicked() { self.selection=i; }
                }
            });
            ui.separator();
            let page=&self.fixture.pages[self.selection];
            ui.add_space(14.);
            ui.label(RichText::new(&self.fixture.scope).color(accent).size(12.));
            ui.heading(RichText::new(&page.title).size(33.));
            ui.label(&page.summary);
            ui.add_space(16.);
            egui::ScrollArea::vertical().show(ui, |ui| {
                for row in &page.items {
                    egui::Frame::group(ui.style()).show(ui, |ui| {
                        ui.set_min_width((ui.available_width()-20.).max(0.));
                        ui.label(RichText::new(&row.label).color(accent));
                        ui.label(RichText::new(&row.value).strong().size(20.));
                        ui.label(&row.detail);
                    });
                    ui.add_space(8.);
                }
            });
        });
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
