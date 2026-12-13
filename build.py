"""Publish a self-contained Windows x64 ZIP from .NET 10, Python and uv."""

import argparse
import hashlib
import json
import shutil
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory
from urllib.request import urlretrieve
from zipfile import ZIP_DEFLATED, ZipFile


ROOT = Path(__file__).resolve().parent
PYTHON_VERSION = "3.14.11"
PYTHON_ARCHIVE = f"https://www.python.org/ftp/python/{PYTHON_VERSION}/python-{PYTHON_VERSION}-embed-amd64.zip"
PYTHON_SHA256 = "52b9775fe08eb7344068fb2ea161482cd78fdccbbe921603271cd60aaaec5964"


def copy_dotnet_notices(app):
    assets = json.loads((ROOT / "obj" / "project.assets.json").read_text(encoding="utf-8-sig"))
    framework = next(iter(assets["project"]["frameworks"].values()))
    names = {"Microsoft.NETCore.App.Host.win-x64", "Microsoft.NETCore.App.Runtime.win-x64",
             "Microsoft.WindowsDesktop.App.Runtime.win-x64"}
    for dep in framework["downloadDependencies"]:
        if dep["name"] not in names:
            continue
        version = dep["version"].lstrip("[").split(",", 1)[0]
        for folder in assets["packageFolders"]:
            vendor = Path(folder) / dep["name"].lower() / version
            if not vendor.is_dir():
                continue
            destination = app / "licenses" / dep["name"]
            destination.mkdir(parents=True, exist_ok=True)
            for notice in vendor.iterdir():
                if notice.name.upper().startswith(("LICENSE", "THIRD-PARTY-NOTICES")):
                    shutil.copy2(notice, destination / notice.name)
            break


def package(options, stage):
    app = stage / "BatteryCard"
    subprocess.run([options.dotnet, "publish", str(ROOT / "BatteryCard.csproj"), "-c", "Release",
                    "-r", "win-x64", "--self-contained", "true", "-o", str(app)], check=True)
    copy_dotnet_notices(app)

    python_zip = options.python_zip
    if python_zip is None:
        python_zip = stage / "python-embed.zip"
        urlretrieve(PYTHON_ARCHIVE, python_zip)
    if hashlib.sha256(python_zip.read_bytes()).hexdigest() != PYTHON_SHA256:
        raise RuntimeError("CPython embedded ZIP checksum mismatch")
    runtime = app / "runtime"
    with ZipFile(python_zip) as archive:
        archive.extractall(runtime)
    (runtime / "python314._pth").write_text("python314.zip\n.\nsite-packages\nimport site\n", encoding="ascii")
    subprocess.run([options.uv, "pip", "install", "--target", str(runtime / "site-packages"),
                    "--python-version", "3.14", "--python-platform", "x86_64-pc-windows-msvc",
                    "--no-deps", "--only-binary", ":all:", "-r", str(ROOT / "requirements-win.txt")], check=True)
    # Script launchers from resolved wheels aren't needed by the embedded worker.
    for launchers in (runtime / "site-packages" / "bin", runtime / "site-packages" / "Scripts"):
        if launchers.exists():
            shutil.rmtree(launchers)
    (app / "BatteryCard.pdb").unlink(missing_ok=True)

    shutil.copyfile(ROOT / "README.md", app / "使用说明.txt")
    (app / "使用说明.txt").write_bytes(b"\xef\xbb\xbf" + (app / "使用说明.txt").read_bytes())
    shutil.copyfile(ROOT / "THIRD-PARTY-NOTICES.txt", app / "THIRD-PARTY-NOTICES.txt")
    shutil.copyfile(ROOT / "requirements-win.txt", app / "requirements-win.txt")

    options.output.parent.mkdir(parents=True, exist_ok=True)
    temporary = options.output.with_suffix(".zip.tmp")
    try:
        with ZipFile(temporary, "w", ZIP_DEFLATED, compresslevel=6) as archive:
            for path in sorted(app.rglob("*")):
                if path.is_file():
                    archive.write(path, path.relative_to(stage).as_posix())
        temporary.replace(options.output)
    finally:
        temporary.unlink(missing_ok=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=ROOT / "dist" / "BatteryCard-Windows-x64.zip")
    parser.add_argument("--dotnet", default="dotnet")
    parser.add_argument("--uv", default="uv")
    parser.add_argument("--python-zip", type=Path)
    options = parser.parse_args()
    with TemporaryDirectory(prefix="batterycard-") as folder:
        package(options, Path(folder))
    print(options.output.resolve())
