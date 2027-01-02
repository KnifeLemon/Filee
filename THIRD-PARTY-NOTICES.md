# Third-party notices

Filee is MIT-licensed. It uses and redistributes the following third-party software.
Each component remains under its own license.

## Libraries (NuGet)

| Component | License | Project |
|---|---|---|
| Avalonia UI | MIT | https://github.com/AvaloniaUI/Avalonia |
| NWayland (used by Avalonia.Wayland) | MIT | https://github.com/kekekeks/NWayland |
| CommunityToolkit.Mvvm | MIT | https://github.com/CommunityToolkit/dotnet |
| SharpHook (libuiohook) | MIT (libuiohook: GPL-3.0 with linking exception / LGPL-3.0) | https://github.com/TolikPylypchuk/SharpHook |
| Magick.NET / ImageMagick | Apache-2.0 / ImageMagick License | https://github.com/dlemstra/Magick.NET |
| ImageMagick delegate libraries (libheif, libde265, libwebp, libjpeg-turbo, libpng, libtiff, zlib, …) | Various (LGPL-2.1+, BSD, zlib) | bundled inside Magick.NET |
| PDFsharp | MIT | https://github.com/empira/PDFsharp |
| PDFtoImage | MIT | https://github.com/sungaila/PDFtoImage |
| PDFium (bblanchon.PDFium) | BSD-3-Clause / Apache-2.0 | https://pdfium.googlesource.com/pdfium |
| SkiaSharp | MIT | https://github.com/mono/SkiaSharp |
| Svg.Skia (incl. Svg, ShimSkiaSharp, ExCSS; text shaping in `Filee.Engines/Vector/OutlinedTextPlayback.cs` adapted from it) | MIT | https://github.com/wieslawsoltes/Svg.Skia |
| HarfBuzzSharp | MIT | https://github.com/mono/SkiaSharp |
| SharpCompress (zstd decompression for engine downloads; RAR, 7z and TAR comics) | MIT | https://github.com/adamhathcock/sharpcompress |
| LTRData.DiscUtils.Iso9660 and LTRData.DiscUtils.Udf (including Core and Streams; Joliet and UDF 2.01 image creation) | MIT | https://github.com/LTRData/DiscUtils |
| LTRData.Extensions 1.0.23 (dependency of LTRData.DiscUtils.Streams on .NET 10) | MIT | https://github.com/LTRData/Library |
| QRCoder | MIT | https://github.com/codebude/QRCoder |
| Unhwp | MIT | https://github.com/iyulab/unhwp |
| Markdig | BSD-2-Clause | https://github.com/xoofx/markdig |
| ExifTool (optional engine, downloaded on request: the Metadata tool reads and writes with it, and it copies a camera RAW file's EXIF into converted pictures) | Perl's licence (Artistic or GPL), separate program | https://exiftool.org |
| ExcelNumberFormat | MIT | https://github.com/andersnm/ExcelNumberFormat |
| ExcelDataReader | MIT | https://github.com/ExcelDataReader/ExcelDataReader |
| PdfPig (PDF text, layout and pictures) | Apache-2.0 | https://github.com/UglyToad/PdfPig |
| MimeKitLite (e-mail / MIME parsing) | MIT | https://github.com/jstedfast/MimeKit |
| MsgReader (Outlook .msg reading) | MIT, Copyright (c) Kees van Spelde | https://github.com/Sicos1977/MSGReader |
| OpenMcdf (OLE compound files, used by MsgReader) | MPL-2.0 (source: the project page) | https://github.com/openmcdf/openmcdf |
| RtfPipe (RTF → HTML, used by MsgReader) | MIT, Copyright (c) 2018 Eric Domke | https://github.com/erdomke/RtfPipe |
| UTF.Unknown (charset detection, used by MsgReader) | MPL-1.1 (source: the project page) | https://github.com/CharsetDetector/UTF-unknown |
| Microsoft.Maui.Graphics, Microsoft.IO.RecyclableMemoryStream (used by MsgReader) | MIT | https://github.com/dotnet/maui, https://github.com/microsoft/Microsoft.IO.RecyclableMemoryStream |
| YamlDotNet (YAML reading and writing) | MIT, Copyright (c) Antoine Aubry and contributors | https://github.com/aaubry/YamlDotNet |
| Tomlyn (TOML reading) | BSD-2-Clause, Copyright (c) Alexandre Mutel | https://github.com/xoofx/Tomlyn |
| ACadSharp (DWG/DXF reading and writing; includes CSMath and CSUtilities) | MIT, Copyright (c) Albert Domenech | https://github.com/DomCR/ACadSharp |
| SharpGLTF.Core (glTF / GLB reading and writing) | MIT, Copyright (c) Vicente Penades | https://github.com/vpenades/SharpGLTF |
| BouncyCastle.Cryptography 2.7.0 (scrypt, X25519 and ML-KEM-768 for age encryption) | MIT, Copyright (c) 2000–2027 The Legion of the Bouncy Castle Inc. | https://github.com/bcgit/bc-csharp |
| AngleSharp | MIT | https://github.com/AngleSharp/AngleSharp |
| pypandoc-hwpx (Pandoc AST mapping and package layout in `Filee.Engines/Hwp/Hwpx`, incl. the `blank.hwpx` reference document) | MIT, Copyright (c) 2024 pypandoc-hwpx Contributors | https://github.com/msjang/pypandoc-hwpx |
| Microsoft.Extensions.* | MIT | https://github.com/dotnet/runtime |
| System.Formats.Nrbf (reads Paint.NET .pdn files) | MIT | https://github.com/dotnet/runtime |
| cu2qu (fontTools): the cubic-to-quadratic approach followed by `Filee.Engines/Fonts/Cff/CubicToQuadratic.cs` | Apache-2.0, Copyright 2016 Google Inc. | https://github.com/fonttools/fonttools |

libuiohook (the native input hook inside SharpHook) is the fork https://github.com/TolikPylypchuk/libuiohook, licensed
under the GNU LGPL-3.0 (`COPYING.LESSER.md` in its repository). Filee loads SharpHook's unmodified build of it
dynamically; you may replace those libraries with your own build of libuiohook.

Used by the tests only (not redistributed): DocumentFormat.OpenXml (Open XML SDK, MIT, https://github.com/dotnet/Open-XML-SDK) validates the DOCX files Filee writes.

## Engines

Bundled with the installer:

| Component | License | Project |
|---|---|---|
| rhwp | MIT | https://github.com/edwardkim/rhwp |
| 7-Zip (console: `7z.exe`, `7z.dll`) | GNU LGPL-2.1-or-later; parts of `7z.dll`: LGPL with the unRAR license restriction, BSD-3-Clause, BSD-2-Clause | https://www.7-zip.org |
| Microsoft Visual C++ Redistributable (Windows: next to `Filee.exe` and `rhwp.exe`, conda-forge `vc14_runtime`) | Microsoft Visual C++ Redistributable license | https://github.com/conda-forge/vc-feedstock |

The Linux packages contain an rhwp built by Filee's CI from the unmodified source of the same release (tag `v0.8.7`,
commit `1a76570e833917d15817415a53c09ad61ab3203f`, `cargo build --release --locked --bin rhwp` on Ubuntu 22.04), so it
runs on older Linux systems than rhwp's own Linux build. The Windows ARM64 build contains an rhwp built the same way
on Windows ARM64 (with the C runtime linked statically), as rhwp has no ARM64 release. Both are under the same MIT
license; its `LICENSE` is next to them (`engines/rhwp`). Windows x64 and macOS use rhwp's release builds.

Unhwp's NuGet package has no native library for Linux ARM64 and Windows ARM64. Those builds contain one built by
Filee's CI from the unmodified source the package was built from (commit `405b17e137b3ca06299dcbc8a156599ac7027e91`,
`cargo build --release --locked -p unhwp --lib --features ffi`), under Unhwp's MIT license.

7-Zip is Copyright (C) 1999-2026 Igor Pavlov; its `License.txt` is installed next to it (`engines/7zip`). The RAR
decompression code in `7z.dll` is under the unRAR license restriction: it may be used to unpack RAR archives, but not
to develop a RAR (WinRAR) compatible archiver or to re-create the RAR compression algorithm. Filee only reads RAR
files. Source code: https://github.com/ip7z/7zip.

Downloaded from their official release pages when the user chooses to install them
(pinned in `src/Filee.Engines/Infrastructure/engines.json`):

| Component | License | Project |
|---|---|---|
| LibreOffice | MPL-2.0 | https://www.libreoffice.org |
| H2Orestart (HWP/HWPX import for LibreOffice) | GPL-3.0 | https://github.com/ebandal/H2Orestart |
| Eclipse Temurin JRE (for H2Orestart) | GPL-2.0 with Classpath Exception | https://adoptium.net |
| Pandoc | GPL-2.0-or-later | https://github.com/jgm/pandoc |
| Ghostscript (conda-forge build) | AGPL-3.0 | https://www.ghostscript.com, https://github.com/conda-forge/ghostscript-feedstock |
| Microsoft Visual C++ Redistributable (for Ghostscript and Upscayl, conda-forge `vc14_runtime` and `vcomp14`) | Microsoft Visual C++ Redistributable license | https://github.com/conda-forge/vc-feedstock |
| FFmpeg 9.1 (gyan.dev "full_build-shared" Windows build; ffmpeg.exe, ffprobe.exe and their libraries, incl. x264, x265, libvpx, LAME, Opus, Vorbis, Theora, OpenCORE AMR) | GPL-3.0-or-later (the build is configured with `--enable-gpl --enable-version3`); FFmpeg itself LGPL-2.1-or-later | https://ffmpeg.org, build: https://www.gyan.dev/ffmpeg/builds/ (source: https://github.com/GyanD/codexffmpeg) |
| calibre (ebook-convert) | GPL-3.0 | https://calibre-ebook.com |
| Mayo 0.10.0 (Windows x64) | BSD-2-Clause (Mayo) | [Mayo download and bundled component notices](#mayo-windows-x64-download) |
| Mayo 0.10.0 AppImages (Linux x64 and ARM64) | BSD-2-Clause (Mayo) | [Mayo download and bundled component notices](#mayo-linux-appimage-downloads) |
| WeasyPrint 70.0 (Windows "onedir" build, `weasyprint-windows-onedir.zip`: `weasyprint.exe` with its `_internal` folder, built with PyInstaller on MSYS2 UCRT64; it embeds Python 3.14, Pango, HarfBuzz, FreeType, Fontconfig, FriBidi, GLib, libthai, Pillow, fontTools, Pyphen, pydyf, tinycss2, cssselect2, Brotli, Zopfli, OpenSSL, zlib, libpng, Expat and the MinGW runtime) | BSD-3-Clause (WeasyPrint); PSF-2.0 (Python); LGPL-2.1-or-later (Pango, GLib, FriBidi, libthai); MIT (HarfBuzz, Fontconfig, fontTools, Brotli, Expat); FreeType License; HPND (Pillow); GPL/LGPL/MPL tri-licence (Pyphen); BSD-3-Clause (pydyf, tinycss2, cssselect2); Apache-2.0 (Zopfli, OpenSSL); GCC Runtime Library Exception (MinGW runtime); zlib and libpng licences | https://github.com/Kozea/WeasyPrint |
| Tesseract OCR 5.4 (UB Mannheim Windows build, with Leptonica and the MinGW libraries it ships; their notices are in its `doc` folder) | Apache-2.0 (Tesseract); Leptonica BSD-2-Clause; others as listed in the build | https://github.com/tesseract-ocr/tesseract, build: https://github.com/UB-Mannheim/tesseract |
| Tesseract language data (tessdata_fast 4.1.0), downloaded per language when used | Apache-2.0 | https://github.com/tesseract-ocr/tessdata_fast |
| whisper.cpp (whisper-cli.exe Windows build) | MIT | https://github.com/ggml-org/whisper.cpp |
| ggml Whisper base model (`ggml-base.bin`) | MIT | https://huggingface.co/ggerganov/whisper.cpp |
| upscayl-bin (AI super-resolution binary) | AGPL-3.0 | https://github.com/upscayl/upscayl-ncnn |
| NMKD Siax (`4x_NMKD-Siax_200k`, nmkd) | WTFPL | https://github.com/upscayl/custom-models |
| NMKD Superscale (`4x_NMKD-Superscale-SP_178000_G`, nmkd) | WTFPL | https://github.com/upscayl/custom-models |
| RealESRGAN General (`RealESRGAN_General_x4_v3`, Xintao Wang) | BSD-3-Clause | https://github.com/xinntao/Real-ESRGAN |
| RealESRGAN General WDN (`RealESRGAN_General_WDN_x4_v3`, Xintao Wang) | BSD-3-Clause | https://github.com/xinntao/Real-ESRGAN |
| RealESRGAN Anime Video v3 (`realesr-animevideov3-x4`, Xintao Wang) | BSD-3-Clause | https://github.com/xinntao/Real-ESRGAN |
| 4xLSDIR (`4xLSDIR`, Philip Hofmann / Phhofm) | CC-BY-4.0 | https://github.com/upscayl/custom-models, https://openmodeldb.info/models/4x-LSDIR |
| 4xLSDIRplusC (`4xLSDIRplusC`, Philip Hofmann / Phhofm) | CC-BY-4.0 | https://github.com/upscayl/custom-models, https://openmodeldb.info/models/4x-LSDIRplusC |
| 4xLSDIRCompactC3 (`4xLSDIRCompactC3`, Philip Hofmann / Phhofm) | CC-BY-4.0 | https://github.com/upscayl/custom-models, https://openmodeldb.info/models/4x-LSDIRCompactC3 |
| 4xNomos8kSC (`4xNomos8kSC`, Philip Hofmann / Phhofm) | CC-BY-4.0 | https://github.com/upscayl/custom-models, https://openmodeldb.info/models/4x-Nomos8kSC |
| 4xHFA2k (`4xHFA2k`, Philip Hofmann / Phhofm) | CC-BY-4.0 | https://github.com/upscayl/custom-models, https://openmodeldb.info/models/4x-HFA2k |

These programs run as separate processes. Their source code is available from the linked projects.

### Mayo Windows x64 download

This inventory covers the `Mayo-0.10.0-win64-binaries.zip` downloaded for STEP conversion. The original archive
contains no standalone licence texts.

| Files or component | Licence and source |
| --- | --- |
| Mayo 0.10.0 (`mayo.exe`, `mayo-conv.exe`, application resources and package configuration `qt.conf` and `opencascade.conf`) | [BSD-2-Clause](https://github.com/fougue/mayo/blob/v0.10.0/LICENSE.txt), Fougue SAS |
| Mayo source dependencies in the executables | fast_float (Apache-2.0), fmt (MIT with its compilation exception), GSL, KDBindings, magic_enum and miniply (MIT), and code from occt-samples-qt (MIT). [Mayo's third-party notices](https://github.com/fougue/mayo/blob/v0.10.0/doc/3rdparty_licenses.md) |
| Open CASCADE Technology 7.9.3 (`TK*.dll`, `OpenCascade/` shaders, messages, resource tables, textures and XML schemas) | LGPL-2.1 with the [Open CASCADE exception](https://github.com/Open-Cascade-SAS/OCCT/blob/V7_9_3/OCCT_LGPL_EXCEPTION.txt). `TKDEGLTF.dll` embeds [RapidJSON](https://github.com/Tencent/rapidjson/blob/master/license.txt) (MIT) and [Draco](https://github.com/google/draco/blob/main/LICENSE) (Apache-2.0). |
| Qt 5.15.18 (`Qt5Core.dll`, `Qt5Gui.dll`, `Qt5Svg.dll`, `Qt5Widgets.dll`, `Qt5WinExtras.dll`, and `QtPlugins/` with `qsvgicon.dll`, `qsvg.dll`, `qwindows.dll`) | LGPL-3.0. Confirmed embedded components include zlib (Zlib), PCRE2 10.44 (BSD-3-Clause with the binary-like packages exception), HarfBuzz and TinyCBOR (MIT), libpng (libpng licence), and the sRGB profile (International Color Consortium licence). [Qt 5.15 notices](https://doc.qt.io/archives/qt-5.15/licenses-used-in-qt.html) |
| FreeImage 3.18.0 (`FreeImage.dll`, `FreeImagePlus.dll`) | [FreeImage Public License (FIPL) 1.0](https://freeimage.sourceforge.io/freeimage-license.txt), the licence relied on for this download. [Source and component notices](https://freeimage.sourceforge.io/download.html) |
| FreeImage's embedded image codecs | IJG libjpeg (Independent JPEG Group licence), libpng (libpng licence), zlib (Zlib), libtiff (libtiff licence), OpenEXR with IlmBase (BSD-3-Clause), OpenJPEG (BSD-2-Clause), libwebp (BSD-3-Clause), LibJXR (BSD-2-Clause) and LibRawLite ([LGPL-2.1 or CDDL-1.0](https://github.com/LibRaw/LibRaw/blob/0.19.0/COPYRIGHT)). The LibRaw notices also credit dcraw, DCB and FBDD (BSD-style three-clause), X3F (BSD-style), and code from Adobe DNG SDK (MIT). See the [FreeImage release and sources](https://freeimage.sourceforge.io/download.html). |
| FFmpeg 3.3.4 (`avcodec-57.dll`, `avdevice-57.dll`, `avfilter-6.dll`, `avformat-57.dll`, `avutil-55.dll`, `swscale-4.dll`) | [LGPL-2.1-or-later](https://ffmpeg.org/legal.html), as reported by the DLLs. [FFmpeg 3.3.4 source](https://ffmpeg.org/releases/ffmpeg-3.3.4.tar.xz) |
| FreeType 2.13.3 (`freetype.dll`) | [FreeType License](https://freetype.org/license.html) |
| oneTBB 2021.13.0 (`tbb12.dll`, `tbbmalloc.dll`, `tbbmalloc_proxy.dll`) | [Apache-2.0](https://github.com/oneapi-src/oneTBB/blob/v2021.13.0/LICENSE.txt) |
| jemalloc (`jemalloc.dll`) | [BSD-2-Clause](https://github.com/jemalloc/jemalloc/blob/dev/COPYING) |
| OpenVR 1.14.15 (`openvr_api.dll`) | [BSD-3-Clause](https://github.com/ValveSoftware/openvr/blob/v1.14.15/LICENSE) |
| Assimp 6.0.5 (`assimp-vc143-mt.dll`) | [BSD-3-Clause](https://github.com/assimp/assimp/blob/v6.0.5/LICENSE). Confirmed embedded components include [Clipper](https://github.com/assimp/assimp/blob/v6.0.5/contrib/clipper/License.txt) (Boost Software License 1.0), [Poly2Tri](https://github.com/assimp/assimp/blob/v6.0.5/contrib/poly2tri/LICENSE) (BSD-3-Clause), [RapidJSON](https://github.com/assimp/assimp/blob/v6.0.5/contrib/rapidjson/license.txt) and [OpenDDLParser](https://github.com/assimp/assimp/blob/v6.0.5/contrib/openddlparser/LICENSE) and [pugixml](https://github.com/assimp/assimp/blob/v6.0.5/contrib/pugixml/LICENSE.md) (MIT), and [zlib and Minizip](https://github.com/assimp/assimp/tree/v6.0.5/contrib/zlib) (Zlib with MiniZip attribution). |
| Microsoft Visual C++ runtime (`concrt140.dll`, `msvcp140*.dll`, `vccorlib140.dll`, `vcomp140.dll`, `vcruntime140*.dll`) | [Microsoft Software License Terms for Visual C++ redistributable files](https://learn.microsoft.com/en-us/cpp/windows/redistributing-visual-cpp-files) |

### Mayo Linux AppImage downloads

This inventory covers `MayoConv-0.10.0-x86_64.AppImage` and `MayoConv-0.10.0-aarch64.AppImage`. Both have the
same bundled library names and copyright files. Filee installs the extracted `usr/` tree. The copyright files
below are under `usr/share/doc/<package>/copyright` in both AppImages.

| Files or component | Licence or packaged notice |
| --- | --- |
| Mayo 0.10.0 (`usr/bin/mayo-conv`, desktop entry and icon) | [BSD-2-Clause](https://github.com/fougue/mayo/blob/v0.10.0/LICENSE.txt) |
| AppStream metadata (`usr/share/metainfo/pro.fougue.mayoconv.appdata.xml`) | FSFAP, as declared in the file |
| AppImage runtime (the start of each file; Filee neither runs nor installs it) | [MIT](https://github.com/AppImage/AppImageKit/blob/5735cc5/LICENSE), with [squashfuse](https://github.com/vasi/squashfuse/blob/0.1.100/LICENSE) (BSD-2-Clause) |
| FreeImage (`libfreeimage.so.3`) | FreeImage Public License (FIPL) 1.0, the licence relied on for this download. The alternatives are listed in `libfreeimage3/copyright`. |
| JBIG-KIT (`libjbig.so.0`) | GPL-2.0-or-later, `libjbig0/copyright`. |
| GLib (`libglib-2.0.so.0`) | LGPL-2.1-or-later, with packaged notices in `libglib2.0-0/copyright`. |
| GNU OpenMP runtime (`libgomp.so.1`) | GPL-3.0-or-later with the GCC Runtime Library Exception 3.1, `libgomp1/copyright`. |
| ICU (`libicu{data,i18n,uc}.so.66`), libbsd (`libbsd.so.0`), Xau (`libXau.so.6`) and Xdmcp (`libXdmcp.so.6`) | See the packaged notices for `libicu66`, `libbsd0`, `libxau6` and `libxdmcp6`. |
| IlmBase (`libHalf.so.24`, `libIex-2_3.so.24`, `libIlmThread-2_3.so.24`) and OpenEXR (`libIlmImf-2_3.so.24`) | See the packaged notices for `libilmbase24` and `libopenexr24`. |
| libjpeg-turbo (`libjpeg.so.8`), JPEG XR (`libjpegxr.so.0`, `libjxrglue.so.0`), Little CMS (`liblcms2.so.2`), OpenJPEG (`libopenjp2.so.7`), libpng (`libpng16.so.16`), LibRaw (`libraw.so.19`), LibTIFF (`libtiff.so.5`) and WebP (`libwebp.so.6`, `libwebpmux.so.3`) | See the packaged notices for `libjpeg-turbo8`, `libjxr0`, `liblcms2-2`, `libopenjp2-7`, `libpng16-16`, `libraw19`, `libtiff5`, `libwebp6` and `libwebpmux3`. libjpeg-turbo includes work by the Independent JPEG Group. |
| PCRE2 (`libpcre2-16.so.0`) and Zstandard (`libzstd.so.1`) | See the packaged notices for `libpcre2-16-0` and `libzstd1`. |
| Open CASCADE Technology 7.9.3 (`libTK*.so.7.9`) | LGPL-2.1 with the [Open CASCADE exception](https://github.com/Open-Cascade-SAS/OCCT/blob/V7_9_3/OCCT_LGPL_EXCEPTION.txt) |
| Qt 5.15.18 (`libQt5Core.so.5` and `usr/translations/`) | LGPL-3.0 |
| Assimp (`libassimp.so.6`) | [BSD-3-Clause](https://github.com/assimp/assimp/blob/v6.0.5/LICENSE) |
| PCRE (`libpcre.so.3`) | [BSD-3-Clause](https://github.com/PCRE2Project/pcre1/blob/master/LICENCE) |
| liblzma (`liblzma.so.5`) | [Public domain](https://tukaani.org/xz/) |

Neither AppImage contains a copyright file for the last five rows. Mayo's source dependencies, and the components
embedded in Open CASCADE, Qt and Assimp, are listed under [the Windows download](#mayo-windows-x64-download).

## Windows 11 Explorer menu (FileeExplorerMenu.dll)

The DLL is Filee's own C code, compiled with the Zig toolchain (a build tool, not shipped) against the mingw-w64
Windows headers, without a C runtime. Pieces of these projects that can end up in the binary:

| Component | License | Project |
|---|---|---|
| Zig compiler_rt (compiler support routines) | MIT | https://github.com/ziglang/zig |
| mingw-w64 Windows headers and import library definitions | Public domain / ZPL-2.1 | https://www.mingw-w64.org |

## Installer

`Filee-<version>-win-Setup.exe` is Filee's own installer (`src/Filee.Setup`, MIT like the app). It contains the
.NET runtime, Avalonia, SkiaSharp, HarfBuzzSharp, CommunityToolkit.Mvvm and SharpCompress (LZMA) listed in this file,
the x86 branch filter of the LZMA SDK (public domain, Igor Pavlov, https://www.7-zip.org/sdk.html), and the published
app as its payload. Filee 1.x's installer was built with Inno Setup, which is no longer used.

## Data from other projects

| Component | License | Project |
|---|---|---|
| Janome thread chart (the 78 thread colours in `Filee.Engines/Vector/JefEmbroidery.cs`, from `EmbThreadJef.py`), from pyembroidery | MIT | https://github.com/EmbroidePy/pyembroidery |
| Brother PEC thread chart (the 64 thread colours in `Filee.Engines/Vector/PesEmbroidery.cs`, from `EmbThreadPec.py`), from pyembroidery | MIT | https://github.com/EmbroidePy/pyembroidery |
| Janome JEF and Brother PES/PEC writers (hoop sizes and PEC header layout in `Filee.Engines/Vector/JefWriter.cs` and `PesWriter.cs`, from `JefWriter.py` and `PecWriter.py`), adapted from pyembroidery | MIT | https://github.com/EmbroidePy/pyembroidery |

## Fonts and icons

| Component | License | Project |
|---|---|---|
| Noto Sans, Noto Sans Arabic, Noto Sans JP, Noto Sans KR, Noto Sans SC, Noto Sans Devanagari, Noto Sans Thai, Noto Sans Bengali | SIL Open Font License 1.1 | https://github.com/notofonts |
| Test fonts in `tests/Filee.Engines.Tests/Fonts` (subsets of Noto Sans and Noto Sans KR; not shipped) | SIL Open Font License 1.1 | see `OFL.txt` in that folder |
| Material Design Icons (Pictogrammers) | Apache-2.0 | https://pictogrammers.com |
| Lucide (the System, Light and Dark icons on the Theme page) | ISC | https://lucide.dev |
| Simple Icons 16.35.0 (GitHub Sponsors, Patreon, Ko-fi and PayPal logos in the Sponsor window) | CC0-1.0 | https://simpleicons.org |

The GitHub Sponsors, Patreon, Ko-fi and PayPal names and logos are trademarks of their owners and are used only to link
to each service.

Sponsors' names and logos (`src/Filee.App/Assets/Sponsors`, such as OneMira's) belong to their owners. They are shown to
credit the sponsor and aren't covered by Filee's license.

## Documentation theme examples

The optional JSON recipes in `docs/themes/` adapt palette data from Catppuccin, Nord, Dracula and VS Code's classic
Monokai theme. Their source links, colour adjustments and copyright/license notices are in
[docs/themes/NOTICE.md](docs/themes/NOTICE.md). These are documentation examples, not runtime dependencies.
