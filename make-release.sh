#!/bin/bash
# Packs the zip players download: dist/FightNRage-RG353V-<version>.zip, unzipped straight into a ports folder:
#   Fight'N Rage.sh, fightnrage/ (setup, patcher, the port's code, libraries, runtime images, licences, readme, VERSION),
#   images/Fight'N Rage.png (the Ports menu picture). No game files: players copy their own into fightnrage/gamedata/.
# The version is port/fightnrage/VERSION; CHANGELOG.md needs a section for it.
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"
VERSION=$(tr -d '\r\n' < "$HERE/port/fightnrage/VERSION")
grep -q "^## $VERSION " "$HERE/CHANGELOG.md" || { echo "CHANGELOG.md has no $VERSION section"; exit 1; }
mkdir -p "$HERE/dist"
ZIP="$HERE/dist/FightNRage-RG353V-$VERSION.zip"
rm -f "$ZIP"
PY=""; for p in python3 python; do "$p" -c "import zipfile" >/dev/null 2>&1 && { PY=$p; break; }; done; [ -n "$PY" ] || { echo "no working python"; exit 1; }
(cd "$HERE/port" && "$PY" - "$ZIP" <<'PY'
import os, sys, zipfile, stat
out = sys.argv[1]
EXEC = {"opt", "llc", "as", "ld"}
with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
    for root, dirs, files in os.walk("."):
        dirs.sort()
        for name in sorted(files):
            path = os.path.join(root, name)[2:].replace(os.sep, "/")
            data = open(path, "rb").read()
            if name.endswith((".sh", ".txt", ".xml", ".config", ".md5")) or name == "VERSION":
                data = data.replace(b"\r\n", b"\n")
            info = zipfile.ZipInfo(path, (2026, 12, 16, 0, 0, 0))
            mode = 0o755 if name.endswith(".sh") or name in EXEC else 0o644
            info.create_system = 3  # Unix: unzip applies the permissions
            info.external_attr = (stat.S_IFREG | mode) << 16
            info.compress_type = zipfile.ZIP_DEFLATED
            z.writestr(info, data)
PY
)
echo "$ZIP ($(du -h "$ZIP" | cut -f1))"
