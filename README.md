<p align="center"><img src="docs/images/banner.svg" width="100%" alt="Rusty Lens: Capture text, tables and QR codes offline"></p>
<h1 align="center"><img src="docs/images/icon.svg" width="40" height="40" align="middle" alt=""> Rusty Lens</h1>
<p align="center"><a href="#windows-downloads">Install</a> &middot; <a href="#read-a-region">Read a region</a> &middot; <a href="#accuracy-and-privacy">Privacy</a> &middot; <a href="#build">Build</a> &middot; <a href="https://github.com/rusty-win-tools/Lens/blob/main/docs/images/icon.ico?raw=true">Windows icon</a></p>

Extract text, tables and QR payloads from a screen region or local image. Lens runs on Windows 10/11 (x64 and ARM64) without an account, cloud OCR or a separate capture tool.

## Windows downloads

Choose the download that matches **Settings > System > About > System type**. No GitHub account is required.

| Your PC | Installer | Portable |
| --- | --- | --- |
| Intel or AMD (x64) | [Install x64](https://github.com/rusty-win-tools/Lens/releases/latest/download/Lens-windows-x64.msi) | [x64 ZIP](https://github.com/rusty-win-tools/Lens/releases/latest/download/Lens-windows-x64.zip) |
| Windows on Arm (ARM64) | [Install ARM64](https://github.com/rusty-win-tools/Lens/releases/latest/download/Lens-windows-arm64.msi) | [ARM64 ZIP](https://github.com/rusty-win-tools/Lens/releases/latest/download/Lens-windows-arm64.zip) |

- **Installer:** Close the app before updating. Run the MSI, then open **Rusty Lens** from Start. It installs for your account only. Uninstall in **Settings > Apps** without removing your data or portable copies.
- **Portable:** Extract the ZIP to a folder and run `Lens.exe`. No setup is required.

The [latest release](https://github.com/rusty-win-tools/Lens/releases/latest) includes standalone executables and checksums.
To verify an MSI, ZIP or EXE, open PowerShell in your download folder and run
`Get-FileHash .\Lens-windows-x64.msi -Algorithm SHA256`, replacing the filename with yours.
Compare the hash with the entry for that filename in `SHA256SUMS.txt` from the same release.

## Read a region

1. Run `Lens.exe`. Choose **Capture region**, press **F8** in Lens, or use **Ctrl+Alt+L** globally while Lens is running. If another program owns that shortcut, use the button or F8.
2. Drag in either direction, including across displays. Lens hides its window and freezes the virtual desktop. Release to capture; **Esc** or right-click cancels. Alternatively, use **Open image** (**Ctrl+O**) or drop a PNG, JPEG, BMP or WebP file.
3. Switch views with **Ctrl+1 / 2 / 3**. **Show source** displays an in-memory reference. Each view has an independent editable result.
   - **Text:** correct the Windows OCR transcription. Normal selection and editing shortcuts work.
   - **Table:** review the inferred grid. Turn off **Grid view** to edit TSV with tabs between cells and newlines between rows. Copy into a spreadsheet or save a UTF-8 `.tsv` file.
   - **QR codes:** read decoded payloads as plain text. Multiple codes are separated by a blank line. Non-UTF-8 and NUL-containing payloads are displayed in hexadecimal. Lens does not open links or execute payloads.
4. **Ctrl+Shift+C** copies the entire current result. **Ctrl+S** saves it as a new UTF-8 text or TSV file; existing files are never overwritten. The editor also has a right-click menu. **Ctrl+B** collapses the sidebar.

## Accuracy and privacy

- Windows Media OCR uses a language installed for the current Windows profile. If unavailable, install OCR support for the desired language in Windows Settings. QR decoding uses the Rust `rqrr` library and works independently of Windows OCR.
- Use sharp, upright text and tightly cropped tables with visible gaps. Rows are grouped by physical position; word spacing and alignment estimate cell boundaries. Merged cells, wrapping, tight spacing and complex layouts may need correction. Treat decoded links and spreadsheet formulas as untrusted.
- Include the whole QR code and its quiet margin. Glare, distortion and very small codes can prevent decoding. Protected windows may appear blank. The frozen desktop is limited to 80 megapixels; selected regions and images to 40 megapixels and 32,768 pixels per side. Large images may be reduced for OCR or preview. Transparent inputs are composited over white.
- Processing is local. No screenshot, OCR output, image path or history is written by Lens automatically. The desktop bitmap is released after selection. Only the current result and preview are kept in memory until replacement, **Clear** or exit. The app stores appearance preferences and a session lock in `%LOCALAPPDATA%\Lens`. Explicit saves and clipboard copies leave the app; other programs can read them. Clearing Lens does not erase those exports.

## Worksets and offline guide

Open **Worksets** from the sidebar or press **Ctrl+Alt+J**. Search page names,
saved worksets and the built-in guide. Press Enter to open the first matching page.
Choose **Build**, add pages in the order you use them, rearrange the steps and
save a named workset. Reopen it under **Saved** and choose a step to go there.
Press **Ctrl+Alt+J** again to pick up at the next step. A step changes the view;
it never automatically runs a command. Up to 24 worksets are stored locally in
`worksets.txt` alongside appearance settings.

To reuse inputs, drop them into the app first. **Attach last drop** adds up to
64 local paths to a draft. Saving records the paths in plain text, not the files
or unsaved changes. Review the list and use **Open inputs in this view** to send
it through the normal drop handler. Existing format and item limits still apply.
Removing a workset never removes source files.

From Hub or a shortcut, `Lens.exe --handoff "C:\Example\input"` routes local
paths through the same import flow at startup. Use supported input types only.

## WinUI 3 preview

The optional WinUI 3 interface uses a local Rust engine. It stores its own settings
and Worksets under `%LOCALAPPDATA%\Rusty\Lens.WinUI`. The release downloads
still use the original interface; some features and shortcuts differ.

From the repository root, with the .NET 10 SDK, Windows App Runtime 2, stable Rust
for MSVC, Visual C++ tools and the Windows SDK:

```powershell
dotnet build .\winui\RustyLens.csproj -c Release -r win-x64
cargo test --locked --release --manifest-path .\winui\engine\Cargo.toml
```

Open `RustyLens.exe` in the build output. Keep `rusty-lens-engine.exe` and
the other output files beside it. Press **Ctrl+Alt+J** for Worksets and help.

## Build

Use current stable Rust for the Windows MSVC toolchain, Visual Studio C++ build tools and the Windows SDK. The UI, picker and OCR adapter are vendored in this repository. Cargo resolves the remaining dependencies using `Cargo.lock`.

```powershell
cargo test --locked
cargo clippy --locked --all-targets -- -D warnings
.\release.ps1
```

Use `.\release.ps1 -Architecture arm64` with the corresponding Rust target and MSVC libraries for ARM64. To include the optional in-memory GDI-to-Windows-OCR test, run `cargo test --locked -- --include-ignored` with a recognizer that reads Latin digits installed.

### Build the Windows installer

From the repository root in PowerShell 7.3 or later, with the .NET 8 SDK or newer:

```powershell
.\release.ps1 -Architecture x64
.\installer\build.ps1 -Architecture x64
```

Use `arm64` in both commands for Windows on Arm. The installer script restores WiX 5.0.2
in a temporary folder and checks the packaged executable against the ZIP before writing
the MSI to `dist`.
