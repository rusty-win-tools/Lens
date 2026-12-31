#[path = r"..\..\..\src\capture.rs"]
pub mod capture;
#[path = r"..\..\..\src\extract.rs"]
pub mod extract;
pub mod local;
#[path = r"..\..\..\src\ocr.rs"]
pub mod ocr;

// The shared picker uses only window activation from the old shell.
extern crate self as pulse_ui;
pub mod native {
    pub fn activate(hwnd: isize) {
        unsafe { windows_sys::Win32::UI::WindowsAndMessaging::SetForegroundWindow(hwnd as _) };
    }
}

pub mod source {
    use anyhow::{Context, Result, ensure};
    use image::{DynamicImage, ImageDecoder, ImageReader, Limits, RgbaImage};
    use std::{io::BufReader, path::Path};

    pub fn check_size(width: u32, height: u32) -> Result<()> {
        ensure!(
            width.min(height) != 0
                && width.max(height) <= 32_768
                && u64::from(width) * u64::from(height) <= 40_000_000,
            "Choose an image or region up to 40 megapixels and 32,768 px per side."
        );
        Ok(())
    }

    pub fn load(path: &Path) -> Result<RgbaImage> {
        let (file, format) = crate::local::image(path)?;
        let mut reader = ImageReader::new(BufReader::new(file)).with_guessed_format()?;
        ensure!(
            reader.format() == Some(format),
            "The file contents do not match the image extension."
        );
        let mut limits = Limits::default();
        limits.max_alloc = Some(256 << 20);
        limits.max_image_width = Some(32768);
        limits.max_image_height = Some(32768);
        reader.limits(limits);
        let mut decoder = reader.into_decoder()?;
        let (w, h) = decoder.dimensions();
        check_size(w, h)?;
        ensure!(
            decoder.total_bytes() <= 256 << 20,
            "Decoded image exceeds 256 MiB."
        );
        let orientation = decoder.orientation()?;
        let mut image = DynamicImage::from_decoder(decoder)?;
        image.apply_orientation(orientation);
        Ok(image.into_rgba8())
    }

    pub fn paste() -> Result<RgbaImage> {
        let data = arboard::Clipboard::new()?
            .get_image()
            .context("Copy a snip or bitmap to the clipboard first.")?;
        let (w, h) = (data.width.try_into()?, data.height.try_into()?);
        check_size(w, h)?;
        ensure!(
            data.bytes.len() == data.width * data.height * 4,
            "Invalid clipboard image."
        );
        RgbaImage::from_raw(w, h, data.bytes.into_owned()).context("Invalid bitmap")
    }

    pub fn make_opaque(image: &mut RgbaImage) {
        for p in image.as_mut().as_chunks_mut::<4>().0 {
            let a = u16::from(p[3]);
            if a != 255 {
                for channel in &mut p[..3] {
                    *channel = ((u16::from(*channel) * a + 255 * (255 - a) + 127) / 255) as u8;
                }
                p[3] = 255;
            }
        }
    }
}
