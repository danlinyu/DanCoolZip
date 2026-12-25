"""Build the optional Windows x64 segment reader from a pinned upstream libzpaq release."""
import hashlib
import io
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import urllib.request
import zipfile

ROOT = Path(__file__).resolve().parent
URL = "https://mattmahoney.net/dc/zpaq715.zip"
SHA256 = "e85ec2529eb0ba22ceaeabd461e55357ef099b80f61c14f377b429ea3d49d418"


def build():
    vswhere = Path(os.environ["ProgramFiles(x86)"]) / "Microsoft Visual Studio/Installer/vswhere.exe"
    vs = subprocess.check_output([str(vswhere), "-latest", "-products", "*", "-requires",
                                  "Microsoft.VisualStudio.Component.VC.Tools.x86.x64",
                                  "-property", "installationPath"], text=True).strip()
    if not vs:
        raise SystemExit("Install the Visual Studio C++ x64 build tools.")
    with urllib.request.urlopen(URL, timeout=60) as stream:
        data = stream.read()
    if hashlib.sha256(data).hexdigest() != SHA256:
        raise SystemExit("Unexpected ZPAQ release digest.")
    with tempfile.TemporaryDirectory() as temp:
        work = Path(temp)
        with zipfile.ZipFile(io.BytesIO(data)) as package:
            for name in ("libzpaq.h", "libzpaq.cpp"):
                (work / name).write_bytes(package.read(name))
        shutil.copyfile(ROOT / "segments.cpp", work / "segments.cpp")
        env = Path(vs) / "VC/Auxiliary/Build/vcvars64.bat"
        (work / "compile.cmd").write_text(
            f'@call "{env}" >nul || exit /b 1\n'
            'cl /nologo /DNOJIT /O2 /MT /EHsc /std:c++17 /Fe:DanCoolZip.Zpaq.exe '
            'segments.cpp libzpaq.cpp advapi32.lib /link /DYNAMICBASE /NXCOMPAT /HIGHENTROPYVA\n'
        )
        subprocess.run(["cmd.exe", "/d", "/c", "compile.cmd"], cwd=work, check=True)
        out = ROOT / "bin"
        out.mkdir(exist_ok=True)
        source = (work / "libzpaq.cpp").read_text(encoding="latin1")
        start = source.index("Copyright (c) 2003-2008 Yuta Mori")
        (out / "libzpaq.txt").write_text(source[:source.index("LIBZPAQ is a C++")] +
                                          source[start:source.index("*/", start)], encoding="utf-8")
        shutil.copyfile(work / "DanCoolZip.Zpaq.exe", out / "DanCoolZip.Zpaq.exe")


if __name__ == "__main__":
    build()
