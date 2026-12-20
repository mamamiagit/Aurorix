use eframe::egui;
use std::path::PathBuf;

#[derive(Default)]
struct AuroraApp {
    selected_file: Option<PathBuf>,
    status: String,
    slot_summary: Vec<String>,
}

impl eframe::App for AuroraApp {
    fn update(&mut self, ctx: &egui::Context, _frame: &mut eframe::Frame) {
        egui::TopBottomPanel::top("top").show(ctx, |ui| {
            ui.heading("Aurora Asset Tool");
            ui.label("Rust edition · Beta");
        });
        egui::CentralPanel::default().show(ctx, |ui| {
            ui.horizontal(|ui| {
                if ui.button("Open .asset file").clicked() {
                    if let Some(path) = rfd::FileDialog::new()
                        .add_filter("Aurora asset", &["asset"])
                        .pick_file()
                    {
                        match std::fs::File::open(&path)
                            .map_err(aurora_core::AssetError::from)
                            .and_then(aurora_core::AssetFile::read)
                        {
                            Ok(asset) => {
                                self.slot_summary = asset.slots().iter().map(|slot| {
                                    format!("Slot {:02}: {}", slot.index, if slot.has_image {
                                        format!("{}x{} · format 0x{:02X}", slot.texture.width, slot.texture.height, slot.texture.format)
                                    } else { "Empty".to_owned() })
                                }).collect();
                                self.status = format!("Loaded {}", path.display());
                                self.selected_file = Some(path);
                            }
                            Err(error) => self.status = format!("Could not open file: {error}"),
                        }
                    }
                }
                if ui.button("Save copy").clicked() {
                    if let Some(source) = &self.selected_file {
                        if let Some(destination) = rfd::FileDialog::new()
                            .set_file_name(source.file_name().unwrap_or_default())
                            .save_file()
                        {
                            match std::fs::copy(source, &destination) {
                                Ok(_) => self.status = format!("Saved copy to {}", destination.display()),
                                Err(error) => self.status = format!("Save failed: {error}"),
                            }
                        }
                    }
                }
            });
            ui.separator();
            ui.label(&self.status);
            if !self.slot_summary.is_empty() {
                ui.heading("Asset slots");
                egui::ScrollArea::vertical().show(ui, |ui| {
                    for line in &self.slot_summary { ui.label(line); }
                });
            } else {
                ui.label("Open an Aurora .asset file to inspect its 25 slots.");
            }
        });
    }
}

fn main() -> eframe::Result<()> {
    eframe::run_native(
        "Aurora Asset Tool",
        eframe::NativeOptions::default(),
        Box::new(|_cc| Ok(Box::<AuroraApp>::default())),
    )
}
