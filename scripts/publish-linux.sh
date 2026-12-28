#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
project=src/Sinh.Linux
mkdir -p artifacts
stage=$(mktemp -d "$PWD/artifacts/linux.XXXXXXXX")
trap 'rm -rf -- "$stage"' EXIT
app=$stage/SITHI
dotnet restore "$project" --locked-mode
dotnet publish "$project" --no-restore -c Release -r linux-x64 --self-contained true -p:DebugType=None -o "$app"
cp "$project/NOTICE.txt" "$app/"
cp "$project/Apache-2.0.txt" "$app/Licenses/"
cp docs/linux/README.md "$app/"
python3 - "$app" <<'PY'
from pathlib import Path
import json,shutil,struct,sys
app = Path(sys.argv[1])
assets = json.loads(Path("src/Sinh.Linux/obj/project.assets.json").read_text())
for name in ["Microsoft.NETCore.App.Runtime.linux-x64", "HarfBuzzSharp", "SkiaSharp"]:
    dep = next((p for p in assets["libraries"] if p.startswith(name + "/")), None)
    if not dep:
        dep = next(d["name"] + "/" + d["version"] for d in assets["project"]["frameworks"]["net10.0"]["downloadDependencies"] if d["name"]==name)
        dep = dep.split("/")[0]+"/"+dep.split("[")[1].split(",")[0]
    base = next(Path(root)/dep.lower() for root in assets["packageFolders"] if (Path(root)/dep.lower()).is_dir())
    files=[f for f in base.iterdir() if f.name.lower() in ["license.txt","third-party-notices.txt"]]
    if not files: raise RuntimeError(f"No license for {name}")
    dest = app/"Licenses"/name
    dest.mkdir(exist_ok=True)
    for f in files: shutil.copyfile(f,dest/f.name)
icon=Path("src/Sinh.App/Assets/sithi.ico").read_bytes()
count=struct.unpack_from("<H",icon,4)[0]
length,offset=struct.unpack_from("<II",icon,6+16*(count-1)+8)
assert icon[offset:offset+4]==b"\x89PNG"
(app/"sithi.png").write_bytes(icon[offset:offset+length])
PY
chmod -R u+rwX,go+rX "$app"
chmod 755 "$app/SITHI"
tar -C "$stage" --sort=name --owner=0 --group=0 -czf "$stage/SITHI-1.0-linux-x64.tar.gz" SITHI
mv "$stage/SITHI-1.0-linux-x64.tar.gz" artifacts/
(cd artifacts && sha256sum SITHI-1.0-linux-x64.tar.gz >SITHI-1.0-linux-x64.sha256 && sha256sum -c SITHI-1.0-linux-x64.sha256)
