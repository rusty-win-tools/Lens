use anyhow::{Context, Result, anyhow, bail, ensure};
use arboard::{Clipboard, SetExtWindows};
use base64::{Engine as _, engine::general_purpose::STANDARD};
use image::{
    ExtendedColorType, ImageEncoder, RgbaImage,
    codecs::png::{CompressionType, FilterType, PngEncoder},
    imageops,
};
use rusty_lens_engine::{capture, extract, local, ocr, source};
use serde::Deserialize;
use serde_json::{Value, json};
use std::{
    io::{self, Write},
    path::{Path, PathBuf},
};

#[derive(Deserialize)]
#[serde(rename_all = "snake_case")]
enum Format {
    Text,
    Table,
    Qr,
}

#[derive(Deserialize)]
#[serde(tag = "op", rename_all = "snake_case")]
enum Request {
    Open {
        path: PathBuf,
    },
    Import {
        paths: Vec<PathBuf>,
    },
    Paste,
    Region {
        hwnd: isize,
    },
    Copy {
        text: String,
    },
    Save {
        folder: PathBuf,
        name: Option<String>,
        format: Format,
        text: String,
    },
}

fn preview(image: &RgbaImage) -> Result<String> {
    let long = image.width().max(image.height());
    let small;
    let pixels = if long > 2400 {
        let scale = |side: u32| ((side * 2400 + long / 2) / long).max(1);
        small = imageops::thumbnail(image, scale(image.width()), scale(image.height()));
        &small
    } else {
        image
    };
    let mut bytes = vec![];
    PngEncoder::new_with_quality(&mut bytes, CompressionType::Fast, FilterType::Adaptive)
        .write_image(
            pixels,
            pixels.width(),
            pixels.height(),
            ExtendedColorType::Rgba8,
        )?;
    Ok(STANDARD.encode(bytes))
}

fn results(image: &RgbaImage, reading: Result<ocr::Readout>) -> Result<Value> {
    // Keep just row rectangles for comparison; the original bitmap is not retained.
    let bands: Vec<[u32; 4]> = reading
        .as_ref()
        .map(|result| {
            ocr::rows(&result.words)
                .into_iter()
                .map(|row| {
                    row.iter().fold(
                        [image.width(), image.height(), 0, 0],
                        |[left, top, right, bottom], word| {
                            let r = word.rect;
                            [
                                left.min(r.left),
                                top.min(r.top),
                                right.max(r.right),
                                bottom.max(r.bottom),
                            ]
                        },
                    )
                })
                .collect()
        })
        .unwrap_or_default();
    let (text, tsv, words, language, warning) = match reading {
        Ok(result) => (
            result.text,
            extract::table(&result.words),
            result.words.len(),
            result.language,
            None,
        ),
        Err(error) => (
            String::new(),
            String::new(),
            0,
            String::new(),
            Some(format!("Text and table unavailable: {error}")),
        ),
    };
    // A missing OCR language must not prevent local QR decoding.
    let codes = extract::qr(image);
    Ok(json!({
        "text":text, "table":tsv, "qr":codes.join("\n\n"), "codes":codes.len(),
        "width":image.width(), "height":image.height(), "words":words, "bands":bands,
        "language":language,"warning":warning,"preview":preview(image)?
    }))
}

fn save(folder: &Path, name: Option<&str>, format: Format, text: &str) -> Result<PathBuf> {
    local::folder(folder)?;
    let (default, ext) = match format {
        Format::Text => ("Text", "txt"),
        Format::Table => ("Table", "tsv"),
        Format::Qr => ("QR codes", "txt"),
    };
    let name = local::base_name(name.unwrap_or(default), ext)?;
    let mut staged = tempfile::NamedTempFile::new_in(folder)?;
    staged.write_all(text.as_bytes())?;
    staged.as_file().sync_all()?;
    for n in 1..=10_000 {
        let path = folder.join(if n == 1 {
            format!("{name}.{ext}")
        } else {
            format!("{name} ({n}).{ext}")
        });
        match staged.persist_noclobber(&path) {
            Ok(_) => return Ok(path),
            Err(e) if e.error.kind() == io::ErrorKind::AlreadyExists => staged = e.file,
            Err(e) => {
                return Err(e.error)
                    .context("Could not save a new file. Existing files were not replaced.");
            }
        }
    }
    bail!("Choose a folder with fewer existing copies.")
}

#[derive(Default)]
pub struct Engine;

impl Engine {
    pub fn handle(&mut self, request: &Value) -> Result<Value> {
        let command: Request = serde_json::from_value(request.clone())?;
        let mut image = match command {
            Request::Open { path } => source::load(&path).context("Could not read that image")?,
            Request::Import { paths } => {
                let [path] = paths.as_slice() else {
                    bail!("Choose exactly one local PNG, JPEG, BMP or WebP.")
                };
                source::load(path).context("Could not read that image")?
            }
            Request::Paste => source::paste()?,
            Request::Region { hwnd } => {
                let region = std::thread::Builder::new()
                    .name("Lens region".into())
                    .spawn(move || capture::select(hwnd))?
                    .join()
                    .map_err(|_| anyhow!("Region selection stopped unexpectedly."))??;
                let Some(image) = region else {
                    return Ok(json!({"cancelled":true}));
                };
                image
            }
            Request::Copy { text } => {
                ensure!(
                    !text.is_empty() && !text.contains('\0'),
                    "No valid result to copy."
                );
                Clipboard::new()?
                    .set()
                    .exclude_from_monitoring()
                    .text(text)?;
                return Ok(json!(true));
            }
            Request::Save {
                folder,
                name,
                format,
                text,
            } => {
                ensure!(
                    !text.is_empty() && !text.contains('\0'),
                    "No valid result to save."
                );
                return Ok(json!({"path":save(&folder, name.as_deref(),format, &text)?}));
            }
        };
        source::make_opaque(&mut image);
        results(&image, ocr::recognize(&image))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use image::{DynamicImage, Luma, Rgba};

    #[test]
    fn qr_survives_ocr_failure_and_preview_drops_hidden_colors() {
        let qr = qrcode::QrCode::new("lens:local-test")
            .unwrap()
            .render::<Luma<u8>>()
            .module_dimensions(5, 5)
            .build();
        let mut image = DynamicImage::ImageLuma8(qr).into_rgba8();
        image.put_pixel(0, 0, Rgba([20, 10, 0, 0]));
        source::make_opaque(&mut image);
        let result = results(&image, Err(anyhow!("missing recognizer"))).unwrap();
        assert_eq!(result["qr"], "lens:local-test");
        assert_eq!(result["codes"], 1);
        assert!(
            result["warning"]
                .as_str()
                .unwrap()
                .contains("missing recognizer")
        );
        let bytes = STANDARD
            .decode(result["preview"].as_str().unwrap())
            .unwrap();
        assert_eq!(
            image::load_from_memory(&bytes).unwrap().to_rgba8()[(0, 0)],
            Rgba([255; 4])
        );
    }

    #[test]
    fn table_bands_follow_physical_rows_even_when_ocr_is_out_of_order() -> Result<()> {
        let word = |text: &str, left, top| ocr::Word {
            text: text.into(),
            rect: ocr::PixelRect {
                left,
                top,
                right: left + 8,
                bottom: top + 10,
            },
        };
        let image = RgbaImage::from_pixel(120, 48, Rgba([255; 4]));
        let scan = ocr::Readout {
            language: "test".into(),
            text: "A B\nC".into(),
            words: vec![word("C", 5, 30), word("B", 90, 5), word("A", 5, 4)],
        };
        let output = results(&image, Ok(scan))?;
        assert_eq!(output["bands"], json!([[5, 4, 98, 15], [5, 30, 13, 40]]));
        assert_eq!(output["table"], "A\tB\nC\t");
        Ok(())
    }

    #[test]
    fn rejects_wrong_file_kinds_counts_and_export_paths() -> Result<()> {
        let root = tempfile::tempdir_in(env!("CARGO_MANIFEST_DIR"))?;
        let invalid = root.path().join("wrong.jpg");
        RgbaImage::new(10, 10).save_with_format(&invalid, image::ImageFormat::Png)?;
        let mut engine = Engine;
        for paths in [
            json!([]),
            json!([root.path()]),
            json!([invalid]),
            json!([invalid, invalid]),
        ] {
            assert!(
                engine
                    .handle(&json!({"op":"import","paths":paths}))
                    .is_err()
            );
        }
        for name in [r"..\escape", "NUL.txt", "bad:stream", "COM1"] {
            assert!(save(root.path(), Some(name), Format::Text, "test").is_err());
        }
        assert_eq!(
            save(root.path(), Some("Summary.TXT"), Format::Text, "local")?,
            root.path().join("Summary.txt")
        );
        Ok(())
    }

    #[test]
    fn new_tsv_preserves_utf8_tabs_and_never_clobbers_existing_files() {
        let folder = tempfile::tempdir_in(env!("CARGO_MANIFEST_DIR")).unwrap();
        let original = folder.path().join("Table.tsv");
        std::fs::write(&original, "original").unwrap();
        let text = "Price\tValue\nTea\t£3\n";
        let mut engine = Engine;
        let request = json!({"op":"save","format":"table","folder":folder.path(),"text":text});
        let output = engine.handle(&request).unwrap();
        assert_eq!(
            std::fs::read_to_string(output["path"].as_str().unwrap()).unwrap(),
            text
        );
        assert_eq!(std::fs::read_to_string(original).unwrap(), "original");
        assert!(
            engine
                .handle(&json!({"op":"save","format":"text","folder":folder.path(),"text":""}))
                .is_err()
        );
        assert_eq!(std::fs::read_dir(folder.path()).unwrap().count(), 2);
    }
}
