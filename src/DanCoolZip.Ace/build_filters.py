"""Build the optional ACE solid and media decoder in an isolated Windows environment."""
import hashlib
import io
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tarfile
import tempfile
import urllib.request
import venv

ROOT = Path(__file__).resolve().parent
VERSION = "0.6.14"
DIGEST = "96957fd167136ef5bc1c133fe74da2453229ad19308d6b986cbcc3c76ed5511d"


def build():
    if sys.platform != "win32" or sys.maxsize <= 2**32:
        raise SystemExit("Use 64-bit Python on Windows.")
    with tempfile.TemporaryDirectory() as work:
        folder = Path(work)
        env = dict(os.environ, PYINSTALLER_CONFIG_DIR=str(folder / "cache"))
        venv.create(folder / "env", with_pip=True)
        python = folder / "env/Scripts/python.exe"

        def run(*args):
            subprocess.run([python, "-I", "-m", *args], cwd=folder, env=env, check=True)

        run("pip", "install", "--disable-pip-version-check", "--only-binary=:all:",
            "--require-hashes", "-r", ROOT / "requirements-lock.txt")
        package = f"acefile-{VERSION}"
        with urllib.request.urlopen(f"https://files.pythonhosted.org/packages/source/a/acefile/{package}.tar.gz",
                                    timeout=60) as response:
            payload = response.read()
        if hashlib.sha256(payload).hexdigest() != DIGEST:
            raise SystemExit("Unexpected acefile digest.")
        with tarfile.open(fileobj=io.BytesIO(payload), mode="r:gz") as archive:
            (folder / "acefile.py").write_bytes(archive.extractfile(f"{package}/acefile.py").read())
            license_text = archive.extractfile(f"{package}/LICENSE.md").read()
        shutil.copyfile(ROOT / "filters.py", folder / "filters.py")
        run("PyInstaller", "--onedir", "--console", "--noupx", "--name", "AceFilters", "filters.py")
        dist = folder / "dist/AceFilters"
        (dist / "ACEFILE-LICENSE.txt").write_bytes(license_text)
        shutil.copyfile(Path(sys.base_prefix) / "LICENSE.txt", dist / "PYTHON-LICENSE.txt")
        license_path, = (folder / "env/Lib/site-packages").glob("pyinstaller-*.dist-info/licenses/COPYING.txt")
        shutil.copyfile(license_path, dist / "PYINSTALLER-COPYING.txt")
        out = ROOT / "bin/AceFilters"
        if out.exists():
            shutil.rmtree(out)
        shutil.copytree(dist, out)


if __name__ == "__main__":
    build()
