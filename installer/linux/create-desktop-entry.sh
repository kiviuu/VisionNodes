#!/usr/bin/env bash
# Adds VisionNodes to the application menu of the current user (and opens .vnproj files with it).
# Run it from the unpacked folder; run it again after moving the folder. To remove the entry:
#   rm ~/.local/share/applications/visionnodes.desktop ~/.local/share/mime/packages/visionnodes.xml
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
apps="${XDG_DATA_HOME:-$HOME/.local/share}/applications"
mime="${XDG_DATA_HOME:-$HOME/.local/share}/mime"
mkdir -p "$apps" "$mime/packages"

# The project file type, so the file manager knows which files "VisionNodes project" means.
cat > "$mime/packages/visionnodes.xml" <<'EOF'
<?xml version="1.0" encoding="UTF-8"?>
<mime-info xmlns="http://www.freedesktop.org/standards/shared-mime-info">
  <mime-type type="application/x-visionnodes-project">
    <comment>VisionNodes project</comment>
    <glob pattern="*.vnproj"/>
  </mime-type>
</mime-info>
EOF

# Exec and Icon quoted: the folder may have spaces in its path. %f = the project file a double-click passes.
cat > "$apps/visionnodes.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=VisionNodes
Comment=Node-based image processing and analysis
Exec="$here/VisionNodes.App" %f
Icon=$here/visionnodes.png
Terminal=false
Categories=Graphics;Science;ImageProcessing;
MimeType=application/x-visionnodes-project;
EOF

command -v update-mime-database > /dev/null && update-mime-database "$mime" || true
command -v update-desktop-database > /dev/null && update-desktop-database "$apps" || true
echo "VisionNodes added to the application menu ($apps/visionnodes.desktop)."
