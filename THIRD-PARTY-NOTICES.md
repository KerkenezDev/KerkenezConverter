# Third-Party Notices & Attributions

Kerkenez Converter (`KerkenezConverter.exe` and `kconv.exe`) is licensed under the MIT License (see `LICENSE`).

## Dependency Licensing Policy

- Only **MIT**, **Apache-2.0**, and **BSD** licensed NuGet packages are permitted in this repository.
- Explicitly prohibited packages: GPL/AGPL libraries, `SixLabors.*`, `EPPlus`, `QuestPDF`, `iText*`, `Syncfusion.*`, `Aspose.*`, and `empira.License`.
- External tools with separate licenses (`ffmpeg`, `ffprobe`, Microsoft Edge/Chrome/Brave headless, `ocrmypdf`, LibreOffice, `faster-whisper`, `whisper-cli`) are invoked strictly **out-of-process** and are not bundled into release executables.

## Runtime & Platform SDKs

- **.NET 10 / Windows Desktop SDK** — MIT License (Copyright (c) .NET Foundation and Contributors)
- **Windows App / WinRT SDK References (`Microsoft.Windows.SDK.NET.Ref`)** — MIT / Microsoft Software License Terms

## Production NuGet Packages

- **`Magick.NET-Q8-x64` (`15.1.2`)** & **`Magick.NET.Core`** — Apache-2.0 License — used by `src/Kerkenez.Converter.Core`
  - **Bundled Native Delegate Audit Notes:**
    - `ImageMagick` — Apache-2.0
    - `libjpeg-turbo` — BSD / IJG
    - `libpng` — libpng license
    - `libwebp` — BSD-3-Clause
    - `libaom` — BSD-2-Clause
    - `lcms2` — MIT
    - `libxml2` — MIT
    - `freetype` — FreeType License (FTL)
    - `libheif` / `libde265` (HEIC) and `librsvg` (SVG) — carry LGPL notices in the upstream Windows `Magick.NET` native build. Windows WIC remains an alternative fallback if a strict zero-LGPL build is ever required.
- **`PDFsharp` (`6.2.4`)** — MIT License — used by `src/Kerkenez.Converter.Core` (core build, no WPF/GDI dependency; intentionally pinned below `6.5.0`, which relicensed to AGPL-3.0-only)
- **`System.Security.Cryptography.Pkcs` (`10.0.16`)** — MIT License — patched version lifted directly in `src/Kerkenez.Converter.Core`
- **`Docnet.Core` (`2.6.0`)** — MIT License wrapper bundling **PDFium** (Apache-2.0 / BSD-3-Clause) — used by `src/Kerkenez.Converter.Core` (avoids redundant `SkiaSharp` binaries)
- **`PdfPig` (`0.1.16`)** — Apache-2.0 License — used by `src/Kerkenez.Converter.Core`
- **`Markdig` (`1.8.0`)** — BSD-2-Clause License — used by `src/Kerkenez.Converter.Core`
- **`Whisper.net` (`1.9.6`)** — MIT License — managed bindings only; native `Whisper.net.Runtime` (CPU/Vulkan/CUDA) binaries and GGML models are **not** bundled and are downloaded on-demand to `%LOCALAPPDATA%\Kerkenez\Converter\`
- **`CsvHelper` (`34.1.0`)** — MS-PL OR Apache-2.0 License (used under Apache-2.0) — used by `src/Kerkenez.Converter.Core`
- **`DocumentFormat.OpenXml` (`3.5.1`)** & **`DocumentFormat.OpenXml.Framework` (`3.5.1`)** & **`System.IO.Packaging` (`10.0.2`)** — MIT License — used by `src/Kerkenez.Converter.Core` for `.xlsx` read/write (chosen over `ClosedXML`, which transitively pulls `SixLabors.Fonts`)
- **`YamlDotNet` (`18.1.2`)** — MIT License — used by `src/Kerkenez.Converter.Core`
- **`QRCoder` (`1.10.0`)** — MIT License — used by `src/Kerkenez.Converter.Core` (uses pure-managed `PngByteQRCode` and `SvgQRCode`; transitive `System.Drawing.Common` `8.0.34` and `Microsoft.Win32.SystemEvents` `8.0.0` are MIT)
- **`SharpCompress` (`1.0.0`)** — MIT License — used by `src/Kerkenez.Converter.Core` (`.rar` extraction is read-only)
- **`System.CommandLine` (`2.0.16`)** — MIT License — used by `src/Kerkenez.Converter.Cli`
- **`CommunityToolkit.Mvvm` (`8.4.2`)** — MIT License — used by `src/Kerkenez.Converter.App`

## Test-Only Packages (`tests/Kerkenez.Converter.Tests`)

- **`Microsoft.NET.Test.Sdk` (`17.13.0`)** — MIT License
- **`xunit` (`2.9.3`)** — Apache-2.0 License
- **`xunit.runner.visualstudio` (`2.8.2`)** — Apache-2.0 License

Test-only packages are never bundled into release artifacts.
