"""Compile the optional EGG and ALZ reader and collect dependency notices for Windows."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parent


def build():
    with tempfile.TemporaryDirectory() as stage:
        env = dict(os.environ, CARGO_TARGET_DIR=stage, CARGO_INCREMENTAL="0")
        subprocess.run(["cargo", "build", "--release", "--locked"], check=True, cwd=ROOT, env=env)
        result = subprocess.check_output(["cargo", "metadata", "--format-version=1", "--locked",
                                         "--filter-platform", "x86_64-pc-windows-msvc"], cwd=ROOT, env=env)
        output = ROOT / "bin"
        output.mkdir(exist_ok=True)
        notices = []
        for package in json.loads(result)["packages"]:
            if package["source"] is None:
                continue
            folder = Path(package["manifest_path"]).parent
            notices.append(f"{package['name']} {package['version']}    {package['license']}\n"
                           f"{package['repository'] or ''}\n{' '.join(package['authors'])}\n")
            licenses = sorted(p for p in folder.iterdir()
                              if p.is_file() and p.name.lower().startswith(("license", "copying", "notice")))
            licenses.extend(sorted((folder / "LICENSES").glob("*.txt")))
            if not licenses:
                raise SystemExit(f"Missing notices for {package['name']}")
            for file in licenses:
                notices.append(file.read_text(encoding="utf-8"))
        (output / "notices.txt").write_text("\n".join(notices), encoding="utf-8")
        shutil.copyfile(Path(stage) / "release/dancoolzip-egg.exe", output / "DanCoolZip.Egg.exe")


if __name__ == "__main__":
    build()
