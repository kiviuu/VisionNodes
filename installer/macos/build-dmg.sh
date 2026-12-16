#!/usr/bin/env bash
# Builds the macOS disk image: a self-contained publish of the app wrapped in VisionNodes.app, signed ad hoc,
# in a .dmg with a link to Applications. Runs on a Mac (sips, iconutil, codesign, hdiutil).
#
#   installer/macos/build-dmg.sh 1.0.0 osx-arm64     (Apple Silicon)
#   installer/macos/build-dmg.sh 1.0.0 osx-x64       (Intel)
#
# Result: artifacts/packages/VisionNodes-<version>-<rid>.dmg. The release workflow runs the same script.
set -euo pipefail

version="${1:?usage: build-dmg.sh <version> <osx-arm64|osx-x64>}"
rid="${2:?usage: build-dmg.sh <version> <osx-arm64|osx-x64>}"
case "$rid" in osx-arm64|osx-x64) ;; *) echo "Unknown runtime: $rid" >&2; exit 1 ;; esac

root="$(cd "$(dirname "$0")/../.." && pwd)"
work="$root/artifacts/macos-$rid"
publish="$work/publish"
app="$work/staging/VisionNodes.app"
out="$root/artifacts/packages"
dmg="$out/VisionNodes-$version-$rid.dmg"

rm -rf "$work"
mkdir -p "$publish" "$app/Contents/MacOS" "$app/Contents/Resources" "$out"

echo "Publishing VisionNodes $version (self-contained, $rid)..."
# Not trimmed and not single-file: nodes, parameters and help are found by reflection, and OpenCV is a native
# library next to the executable. English only (the app is), and no debug symbols - SkiaSharp's native ones alone
# are over 100 MB, and DebugType=None does not cover the ones that come with packages.
dotnet publish "$root/VisionNodes.App/VisionNodes.App.csproj" --configuration Release --runtime "$rid" \
    --self-contained true --output "$publish" "-p:Version=$version" \
    -p:PublishTrimmed=false -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false \
    -p:SatelliteResourceLanguages=en
find "$publish" \( -name "*.pdb" -o -name "*.dSYM" \) -prune -exec rm -rf {} +

for file in VisionNodes.App VisionNodes.App.dll VisionNodes.Core.dll libOpenCvSharpExtern.dylib LICENSE.md THIRD-PARTY-NOTICES.md; do
    [[ -f "$publish/$file" ]] || { echo "The publish is incomplete - missing: $file" >&2; exit 1; }
    echo "  OK: $file"
done

echo "Building VisionNodes.app..."
# The whole publish goes to Contents/MacOS: the executable finds its libraries next to itself.
cp -R "$publish/." "$app/Contents/MacOS/"
chmod +x "$app/Contents/MacOS/VisionNodes.App"
sed -e "s/@VERSION@/${version%%-*}/" -e "s/@BUILD@/$version/" "$root/installer/macos/Info.plist" > "$app/Contents/Info.plist"

# The icon: every size macOS asks for, from the square 1024 px picture.
iconset="$work/VisionNodes.iconset"
mkdir -p "$iconset"
for size in 16 32 128 256 512; do
    sips -z "$size" "$size" "$root/installer/visionnodes-icon-1024.png" --out "$iconset/icon_${size}x${size}.png" > /dev/null
    double=$((size * 2))
    sips -z "$double" "$double" "$root/installer/visionnodes-icon-1024.png" --out "$iconset/icon_${size}x${size}@2x.png" > /dev/null
done
iconutil -c icns "$iconset" -o "$app/Contents/Resources/VisionNodes.icns"

# Ad hoc signature (no Apple developer certificate yet): Apple Silicon runs no unsigned code at all, and a bundle
# changed after the SDK signed the executable would count as damaged. Gatekeeper still asks on the first start.
codesign --force --deep --sign - "$app"
codesign --verify --deep --strict "$app"

echo "Building the disk image..."
ln -s /Applications "$work/staging/Applications"
rm -f "$dmg"
hdiutil create -volname "VisionNodes $version" -srcfolder "$work/staging" -ov -format UDZO "$dmg" > /dev/null

echo ""
echo "Disk image: $dmg ($(du -h "$dmg" | cut -f1))"
shasum -a 256 "$dmg"
