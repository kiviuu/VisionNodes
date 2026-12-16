#!/usr/bin/env bash
# Builds the Linux package: a self-contained linux-x64 publish of the app in a .tar.gz, with the icon and a script
# that adds VisionNodes to the desktop's application menu.
#
#   installer/linux/build-tarball.sh 1.0.0
#
# Result: artifacts/packages/VisionNodes-<version>-linux-x64.tar.gz. The release workflow runs the same script.
set -euo pipefail

version="${1:?usage: build-tarball.sh <version>}"
root="$(cd "$(dirname "$0")/../.." && pwd)"
name="VisionNodes-$version-linux-x64"
work="$root/artifacts/linux-x64"
target="$work/$name"
out="$root/artifacts/packages"

rm -rf "$work"
mkdir -p "$target" "$out"

echo "Publishing VisionNodes $version (self-contained, linux-x64)..."
# Not trimmed and not single-file: nodes, parameters and help are found by reflection, and OpenCV is a native
# library next to the executable. English only (the app is), and no debug symbols - SkiaSharp's native ones alone
# are over 100 MB, and DebugType=None does not cover the ones that come with packages.
dotnet publish "$root/VisionNodes.App/VisionNodes.App.csproj" --configuration Release --runtime linux-x64 \
    --self-contained true --output "$target" "-p:Version=$version" \
    -p:PublishTrimmed=false -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false \
    -p:SatelliteResourceLanguages=en
find "$target" -name "*.pdb" -delete

for file in VisionNodes.App VisionNodes.App.dll VisionNodes.Core.dll libOpenCvSharpExtern.so LICENSE.md THIRD-PARTY-NOTICES.md; do
    [[ -f "$target/$file" ]] || { echo "The publish is incomplete - missing: $file" >&2; exit 1; }
    echo "  OK: $file"
done

chmod +x "$target/VisionNodes.App"
cp "$root/installer/visionnodes-icon-1024.png" "$target/visionnodes.png"
cp "$root/installer/linux/create-desktop-entry.sh" "$target/"
chmod +x "$target/create-desktop-entry.sh"

echo "Packing..."
# Packed on Linux, so the executable bits stay in the archive.
tar -C "$work" -czf "$out/$name.tar.gz" "$name"

echo ""
echo "Archive: $out/$name.tar.gz ($(du -h "$out/$name.tar.gz" | cut -f1))"
sha256sum "$out/$name.tar.gz"
