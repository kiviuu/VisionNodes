#!/usr/bin/env bash
# Builds the Linux package: a self-contained linux-x64 publish of the app in one AppImage file - start it like a
# program, nothing to unpack or install. The menu entry and the .vnproj file type are inside it, for the tools that
# integrate AppImages into the desktop (AppImageLauncher, Gear Lever).
#
#   installer/linux/build-appimage.sh 1.0.0
#
# Result: artifacts/packages/VisionNodes-<version>-x86_64.AppImage. Uses appimagetool from $APPIMAGETOOL, or
# downloads it. The release workflow runs the same script.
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

tool="${APPIMAGETOOL:-}"
if [[ -z "$tool" ]]; then
    tool="$root/artifacts/tools/appimagetool-x86_64.AppImage"
    if [[ ! -x "$tool" ]]; then
        echo "Downloading appimagetool..."
        mkdir -p "$(dirname "$tool")"
        curl -fsSL -o "$tool" https://github.com/AppImage/appimagetool/releases/download/continuous/appimagetool-x86_64.AppImage
        chmod +x "$tool"
    fi
fi

echo "Building the AppImage..."
# --appimage-extract-and-run: appimagetool is an AppImage itself, and build machines (CI) often have no FUSE.
ARCH=x86_64 "$tool" --appimage-extract-and-run --no-appstream "$appdir" "$image"

echo ""
echo "AppImage: $image ($(du -h "$image" | cut -f1))"
sha256sum "$image"
