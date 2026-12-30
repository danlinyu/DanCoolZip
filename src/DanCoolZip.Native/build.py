"""Build the optional Windows x64 packer and application host with Visual Studio 2022."""
import argparse
import hashlib
from pathlib import Path
import shutil
import subprocess
import tarfile
import tempfile
import urllib.request
import xml.etree.ElementTree as ET

sources = {
    'zlib-ng': ('https://codeload.github.com/zlib-ng/zlib-ng/tar.gz/refs/tags/2.3.3',
                'f9c65aa9c852eb8255b636fd9f07ce1c406f061ec19a2e7d508b318ca0c907d1', 'LICENSE.md'),
    'libdeflate': ('https://codeload.github.com/ebiggers/libdeflate/tar.gz/refs/tags/v1.27',
                   'ba2050017be82bac2b18b0bb0e27f1991fc2365cbe5ad5582e05371c617ab1cb', 'COPYING'),
    'zstd': ('https://github.com/meta/zstd/releases/download/v1.6.0/zstd-1.6.0.tar.gz',
             '2ba599ae2a257976278e7e71e998433a387bfd18aa7b78678229fd5d84f5e9b8', 'LICENSE'),
}

def build(folder, cache):
    root = Path(__file__).resolve().parent
    app = root.parent / 'DanCoolZip'
    out = root / 'bin'
    out.mkdir(exist_ok=True)
    for name, (url, digest, license_file) in sources.items():
        source = folder / (name + '.tar.gz')
        cached = cache / source.name if cache else None
        if cached and cached.exists():
            shutil.copyfile(cached, source)
        else:
            urllib.request.urlretrieve(url, source)
        if hashlib.sha256(source.read_bytes()).hexdigest() != digest:
            raise ValueError(f'Source hash mismatch for {name}')
        if not (folder / name).exists():
            with tarfile.open(source) as tar:
                staging = folder / (name + '.tmp')
                tar.extractall(staging, filter='data')
                directory, = staging.iterdir()
                directory.rename(folder / name)
        shutil.copyfile(folder / name / license_file, out / (name + '.txt'))
    for f in [*root.glob('*.cpp'), *root.glob('*.h'), root / 'CMakeLists.txt', app / 'DanCoolZip.ico']:
        target = folder / f.name
        if not target.exists() or f.read_bytes() != target.read_bytes():
            shutil.copyfile(f, target)
    version = ET.parse(app / 'DanCoolZip.csproj').findtext('.//Version')
    (folder / 'Version.rc').write_text(f'''101 ICON "DanCoolZip.ico"
1 VERSIONINFO
FILEVERSION {version.replace('.', ',')},0
PRODUCTVERSION {version.replace('.', ',')},0
FILEOS 0x40004
FILETYPE 1
BEGIN
 BLOCK "StringFileInfo"
 BEGIN
  BLOCK "040904b0"
  BEGIN
   VALUE "FileDescription", "DanCoolZip"
   VALUE "FileVersion", "{version}"
   VALUE "OriginalFilename", "DanCoolZip.exe"
   VALUE "ProductName", "DanCoolZip"
   VALUE "ProductVersion", "{version}"
  END
 END
 BLOCK "VarFileInfo"
 BEGIN
  VALUE "Translation", 0x409, 1200
 END
END
''')
    script = r'''@echo off
setlocal
set "VS="
for /f "usebackq delims=" %%i in ('VS_PLACEHOLDER') do set "VS=%%i"
if not defined VS exit /b 1
call "%VS%\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
set "VS_CMAKE=%VS%\Common7\IDE\CommonExtensions\Microsoft\CMake"
set "PATH=%VS_CMAKE%\CMake\bin;%VS_CMAKE%\Ninja;%PATH%"
cmake -G Ninja -S . -B build -DCMAKE_BUILD_TYPE=Release || exit /b 1
cmake --build build --parallel 16 || exit /b 1
'''
    query = r'"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 Microsoft.VisualStudio.Component.VC.CMake.Project -property installationPath'
    script = script.replace("'VS_PLACEHOLDER'", chr(96) + query + chr(96))
    (folder / 'build.cmd').write_text(script, encoding='ascii')
    subprocess.run(['cmd.exe', '/d', '/c', 'build.cmd'], cwd=folder, check=True)
    for f in ['DanCoolZip.exe', 'DanCoolZip.Native.dll']:
        shutil.copyfile(folder / 'build' / f, out / f)

if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--cache', type=Path, help='Directory containing the three pinned source tarballs')
    options = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix='dcz-native-') as work:
        build(Path(work), options.cache)
