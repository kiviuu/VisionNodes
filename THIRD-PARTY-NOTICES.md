# Third-party notices

VisionNodes uses the open-source components listed below. Each is the property of its authors and is used under its
own license; the full license texts are in the [`licenses/`](licenses) folder. Nothing in VisionNodes' own license
limits the rights these licenses give you for the respective components.

The versions are those of the current source code (see the `.csproj` files). This file and the `licenses/` folder are
shipped with every binary distribution of VisionNodes.

## Components shipped with the application

| Component | Version | License | Copyright | Source |
| --- | --- | --- | --- | --- |
| Avalonia (UI framework, incl. Avalonia.Fonts.Inter, Themes.Fluent2, platform backends) | 12.2.0 | MIT | Copyright 2013-2026 © The AvaloniaUI Project | https://github.com/AvaloniaUI/Avalonia |
| Inter typeface (embedded, unmodified, in Avalonia.Fonts.Inter) | 3.019 | SIL Open Font License 1.1 (the fonts carry the license notice in their metadata) | Copyright (c) The Inter Project Authors | https://github.com/rsms/inter |
| ANGLE (OpenGL ES on Direct3D, Windows) | 2.1 | BSD-3-Clause | Copyright 2018 The ANGLE Project Authors | https://chromium.googlesource.com/angle/angle |
| SkiaSharp and Skia (2D graphics) | 3.119.4 | MIT (SkiaSharp), BSD-3-Clause (Skia) and others | © Microsoft Corporation; © Google Inc. | https://github.com/mono/SkiaSharp |
| HarfBuzzSharp and HarfBuzz (text shaping) | 8.3.1.3 | MIT (HarfBuzzSharp), Old MIT (HarfBuzz) | © Microsoft Corporation; HarfBuzz authors | https://github.com/mono/SkiaSharp |
| MicroCom.Runtime | 0.11.7 | MIT | Copyright 2021 © Nikita Tsukanov | https://github.com/kekekeks/MicroCom |
| Tmds.DBus.Protocol (Linux) | 0.94.1 | MIT | Copyright Tom Deseyn | https://github.com/tmds/Tmds.DBus |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | (c) .NET Foundation and Contributors | https://github.com/CommunityToolkit/dotnet |
| AvaloniaEdit (code editor of the Python node), a port of AvalonEdit | 12.0.0 | MIT | Copyright (c) 2017 Eli Arbel; AvalonEdit: Copyright (c) AlphaSierraPapa for the SharpDevelop Team | https://github.com/AvaloniaUI/AvaloniaEdit |
| Python logo ("two snakes", marks Python nodes; unaltered, from python-logo-only.svg) | 2022 file | Trademark of the Python Software Foundation, used under the PSF Trademark Usage Policy to indicate that these nodes run Python | "Python" and the Python logos are trademarks or registered trademarks of the Python Software Foundation. VisionNodes is not affiliated with or endorsed by the PSF. | https://www.python.org/community/logos/ |
| Nodify.Avalonia (node editor), a port of Nodify | 2.0.0 | MIT | Copyright (c) Rahul TR; Nodify: Copyright (c) Miroslav Nicoara | https://github.com/trrahul/nodify-avalonia |
| OpenCvSharp (OpenCV wrapper and native runtimes) | 4.14.0.20261127 | Apache-2.0 | Copyright 2008-2026 shimat | https://github.com/shimat/opencvsharp |
| OpenCV and opencv_contrib (built into OpenCvSharpExtern) | 4.14 | Apache-2.0 | Copyright the OpenCV authors and contributors | https://github.com/opencv/opencv |
| FFmpeg (video decoding, see below) | 7.1 (Windows, Linux), 8.0.1 (macOS) | LGPL-2.1-or-later | Copyright the FFmpeg developers | https://ffmpeg.org |

The SkiaSharp / HarfBuzzSharp native libraries contain further components (Skia, HarfBuzz, libpng, zlib, expat,
FreeType, libjpeg-turbo, libwebp and others); their notices are in
[`licenses/SkiaSharp-HarfBuzzSharp-THIRD-PARTY-NOTICES.txt`](licenses/SkiaSharp-HarfBuzzSharp-THIRD-PARTY-NOTICES.txt).
CommunityToolkit.Mvvm's own notices: [`licenses/CommunityToolkit-ThirdPartyNotices.txt`](licenses/CommunityToolkit-ThirdPartyNotices.txt).

### Libraries built into the native OpenCV runtime

`OpenCvSharpExtern` (`.dll` / `.so` / `.dylib`) contains OpenCV together with these libraries (found in the binaries
of OpenCvSharp 4.14.0.20261127; not every platform has every one):

| Library | License |
| --- | --- |
| libjpeg-turbo | IJG, BSD-3-Clause, zlib |
| libpng | libpng License |
| libtiff | libtiff License (BSD-style) |
| zlib | zlib License |
| libwebp | BSD-3-Clause |
| OpenJPEG | BSD-2-Clause |
| OpenEXR | BSD-3-Clause |
| Protocol Buffers | BSD-3-Clause |
| FlatBuffers | Apache-2.0 |
| Intel IPP ICV (x64) | Intel Simplified Software License |
| Intel ITT API | BSD-3-Clause |
| Carotene (ARM) | BSD-3-Clause |
| FFmpeg (Linux, macOS: built in statically) | LGPL-2.1-or-later |
| libvpx, libaom, OpenH264 (in the Windows FFmpeg wrapper) | BSD-3-Clause, BSD-2-Clause, BSD-2-Clause |

The license texts of these libraries, as collected by the OpenCV project for the same OpenCV version, are in
[`licenses/OpenCV-bundled-libraries.txt`](licenses/OpenCV-bundled-libraries.txt).

## FFmpeg (LGPL)

The Video node reads video files through OpenCV's FFmpeg backend. FFmpeg is licensed under the
**GNU Lesser General Public License 2.1 or later** ([`licenses/LGPL-2.1.txt`](licenses/LGPL-2.1.txt)). The builds
VisionNodes uses are LGPL builds: they are configured without `--enable-gpl` and `--enable-nonfree` (on macOS also
explicitly without x264 / x265).

* **Windows**: FFmpeg is a separate library, `opencv_videoio_ffmpeg4140_64.dll`, loaded at run time. You may replace
  it with your own build of the same interface (OpenCV's FFmpeg wrapper).
* **Linux and macOS**: FFmpeg is linked statically into `libOpenCvSharpExtern`, which VisionNodes loads at run time as
  a separate library. That library is built from open source only (OpenCvSharp, OpenCV, FFmpeg), so you may rebuild it
  - also with a modified FFmpeg - and replace it.

Source code: FFmpeg at https://ffmpeg.org/download.html and https://git.ffmpeg.org/ffmpeg.git; the build of OpenCV's
FFmpeg wrapper at https://github.com/opencv/opencv_3rdparty (ffmpeg branches); the native OpenCvSharp builds at
https://github.com/shimat/opencvsharp. VisionNodes itself does not modify FFmpeg.

Patent note: some video formats (e.g. H.264, decoded by FFmpeg / OpenH264) are covered by patents in some countries.
Copyright licenses do not grant patent rights; users who need certainty for commercial use should check this for
their country.

## Not shipped with the application

* **AvaloniaUI.DiagnosticsSupport** - developer tools, referenced in Debug builds only; excluded from Release builds.
* **xUnit, Microsoft.NET.Test.Sdk, coverlet** - used by the tests only.
* **Python packages** (`numpy`, `opencv-contrib-python`) - needed by scripts exported to Python; installed by the user
  (`pip`), never distributed with VisionNodes. Exported scripts are the user's own output.
* **Example data** (`examples/nuclei/images`, `examples/nuclei/ground-truth`) - 20 images and masks from the
  image set BBBC039 of the Broad Bioimage Benchmark Collection, CC0 1.0; source, citation and changes in
  [examples/nuclei/DATA-LICENSE.md](examples/nuclei/DATA-LICENSE.md). Part of the repository, not of the application.
* **Example data** (`examples/galaxies/hubble_deep_field.jpg`) - the Hubble eXtreme Deep Field (NASA / ESA, public
  domain), from scikit-image's sample data; credit in [examples/galaxies/DATA-LICENSE.md](examples/galaxies/DATA-LICENSE.md).
  Part of the repository, not of the application. (The fingerprint example's image is synthetic, generated by its
  own script.)
* **System libraries on Linux** (GTK 3, FreeType, HarfBuzz, X11...) - provided by the operating system.
* **.NET runtime** - installed separately today; a self-contained build would include it under the MIT license with
  its own third-party notices (https://github.com/dotnet/runtime/blob/main/THIRD-PARTY-NOTICES.TXT).
