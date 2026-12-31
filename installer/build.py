"""Package an already published Windows x64 build. Requires NSIS 3."""
import json
from pathlib import Path
import shutil
import subprocess
from xml.etree import ElementTree

root = Path(__file__).resolve().parents[1]
dist = root / "dist"
app = dist / "v3"
assert (app / "Podsvetka.exe").is_file()
licenses = app / "licenses"
licenses.mkdir(exist_ok=True)
shutil.copy(root / "README.md",app)
shutil.copy(root / "installer/MPL-2.0.txt",licenses)
assets = json.loads((root / "obj/project.assets.json").read_text())
cache = Path(next(iter(assets["packageFolders"])))
for package, files in {
    "microsoft.windowsdesktop.app.runtime.win-x64":["LICENSE"],
    "microsoft.netcore.app.runtime.win-x64":["LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT"],
    "microsoft.web.webview2":["LICENSE.txt","NOTICE.txt"],
    "hidsharp":["LICENSE.txt"],
}.items():
    version = next((p["path"].split("/")[-1] for p in assets["libraries"].values()
                    if p.get("path","").split("/")[0]==package), None)
    if not version:
        version = next(p["version"].strip("[]") for p in assets["project"]["frameworks"][next(iter(assets["project"]["frameworks"]))]["downloadDependencies"] if p["name"].lower()==package).split(",")[0]
    for name in files:
        shutil.copy(cache/package/version/name,licenses/(package+"-"+name))
sources = ["Unmodified MPL-2.0 dependencies. Source code is available at:"]
for package in ["librehardwaremonitorlib","blacksharp.core","diskinfotoolkit","ramspdtoolkit-ndd"]:
    path = next(x["path"] for x in assets["libraries"].values() if x.get("path","").startswith(package+"/"))
    repo = ElementTree.parse(cache/path/(package+".nuspec")).find(".//{*}repository")
    sources.append(f"{path}  {repo.get('url')}/tree/{repo.get('commit')}")
sources += ["PawnIO modules: https://github.com/namazso/PawnIO.Modules/releases/tag/0.1.6",
            "Mono.Posix.NETStandard: https://www.nuget.org/packages/Mono.Posix.NETStandard/1.0.0"]
(licenses/"Sources.txt").write_text("\n".join(sources),encoding="utf-8")
# Only remove files shipped by this installer, preserving user files and settings.
with (dist / "remove-files.nsh").open("w",encoding="utf-8-sig") as out:
    for path in sorted(app.rglob("*"),reverse=True):
        rel = str(path.relative_to(app)).replace("/", "\\")
        assert '"' not in rel and "$" not in rel and not path.is_symlink()
        print(('RMDir' if path.is_dir() else 'Delete')+' "$INSTDIR\\'+rel+'"',file=out)
subprocess.run(["makensis","-V2","-INPUTCHARSET","UTF8","setup.nsi"],cwd=root/"installer",check=True)
