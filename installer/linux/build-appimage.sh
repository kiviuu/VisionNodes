#!/usr/bin/env bash
# Builds the Linux package: a self-contained linux-x64 publish of the app in one AppImage file - start it like a
# program, nothing to unpack or install. The menu entry and the .vnproj file type are inside it, for the tools that
# integrate AppImages into the desktop (AppImageLauncher, Gear Lever).
#
#   installer/linux/build-appimage.sh 1.0.0
#
# Result: artifacts/packages/VisionNodes-<version>-x86_64.AppImage. Uses appimagetool from $APPIMAGETOOL, or
# downloads it. The release workflow runs the same script.
#
# Both downloads - the tool, and the runtime that becomes the start of every AppImage users run - are fixed releases,
# checked against the SHA-256 GitHub lists for them. To update one, change its address and its checksum together.
set -euo pipefail

version="${1:?usage: build-appimage.sh <version>}"
root="$(cd "$(dirname "$0")/../.." && pwd)"
work="$root/artifacts/linux-x64"
appdir="$work/VisionNodes.AppDir"
bin="$appdir/usr/bin"
out="$root/artifacts/packages"
image="$out/VisionNodes-$version-x86_64.AppImage"

rm -rf "$work"
mkdir -p "$bin" "$out"

echo "Publishing VisionNodes $version (self-contained, linux-x64)..."
# Not trimmed and not single-file: nodes, parameters and help are found by reflection, and OpenCV is a native
# library next to the executable. English only (the app is), and no debug symbols - SkiaSharp's native ones alone
# are over 100 MB, and DebugType=None does not cover the ones that come with packages.
dotnet publish "$root/VisionNodes.App/VisionNodes.App.csproj" --configuration Release --runtime linux-x64 \
    --self-contained true --output "$bin" "-p:Version=$version" \
    -p:PublishTrimmed=false -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false \
    -p:SatelliteResourceLanguages=en
find "$bin" -name "*.pdb" -delete

for file in VisionNodes.App VisionNodes.App.dll VisionNodes.Core.dll libOpenCvSharpExtern.so LICENSE.md THIRD-PARTY-NOTICES.md; do
    [[ -f "$bin/$file" ]] || { echo "The publish is incomplete - missing: $file" >&2; exit 1; }
    echo "  OK: $file"
done
chmod +x "$bin/VisionNodes.App"

echo "Building the AppDir..."
# AppRun: what the AppImage starts. No cd: a project given as a relative path must stay relative to where the
# user started it (App.OpenStartupProjectAsync).
cat > "$appdir/AppRun" <<'EOF'
#!/bin/sh
here="$(dirname "$(readlink -f "$0")")"
exec "$here/usr/bin/VisionNodes.App" "$@"
EOF
chmod +x "$appdir/AppRun"

cp "$root/installer/linux/visionnodes.desktop" "$appdir/visionnodes.desktop"
cp "$root/installer/linux/visionnodes-256.png" "$appdir/visionnodes.png"
ln -s visionnodes.png "$appdir/.DirIcon"
mkdir -p "$appdir/usr/share/applications" "$appdir/usr/share/icons/hicolor/256x256/apps" "$appdir/usr/share/mime/packages"
cp "$root/installer/linux/visionnodes.desktop" "$appdir/usr/share/applications/"
cp "$root/installer/linux/visionnodes-256.png" "$appdir/usr/share/icons/hicolor/256x256/apps/visionnodes.png"
cp "$root/installer/linux/visionnodes-mime.xml" "$appdir/usr/share/mime/packages/visionnodes.xml"

# fetch <file> <sha256> <address>: downloads the file unless it is there already; ends the build when it is not the
# expected one.
fetch() {
    mkdir -p "$(dirname "$1")"
    [[ -f "$1" ]] || { echo "Downloading $3..."; curl -fsSL -o "$1" "$3"; }
    echo "$2  $1" | sha256sum --check --quiet || { rm -f "$1"; echo "Not the expected file: $3" >&2; exit 1; }
}

tools="$root/artifacts/tools"
tool="${APPIMAGETOOL:-}"
if [[ -z "$tool" ]]; then
    tool="$tools/appimagetool-1.9.1-x86_64.AppImage"
    fetch "$tool" ed4ce84f0d9caff66f50bcca6ff6f35aae54ce8135408b3fa33abfc3cb384eb0 \
        https://github.com/AppImage/appimagetool/releases/download/1.9.1/appimagetool-x86_64.AppImage
    chmod +x "$tool"
fi
runtime="$tools/runtime-20251108-x86_64"
fetch "$runtime" 2fca8b443c92510f1483a883f60061ad09b46b978b2631c807cd873a47ec260d \
    https://github.com/AppImage/type2-runtime/releases/download/20251108/runtime-x86_64

echo "Building the AppImage..."
# --appimage-extract-and-run: appimagetool is an AppImage itself, and build machines (CI) often have no FUSE.
# --runtime-file: without it the tool downloads the newest runtime itself, unchecked.
ARCH=x86_64 "$tool" --appimage-extract-and-run --no-appstream --runtime-file "$runtime" "$appdir" "$image"

echo ""
echo "AppImage: $image ($(du -h "$image" | cut -f1))"
sha256sum "$image"
