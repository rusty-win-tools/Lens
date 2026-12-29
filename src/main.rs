#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod app;
mod capture;
mod extract;
mod ocr;
mod source;

fn main() {
    pulse_ui::run("Lens", app::Lens::new);
}
