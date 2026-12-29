"""Build and test the optional x64 Explorer extension using Visual Studio."""
import os
from pathlib import Path
import re
import shutil
import struct
import subprocess
import tempfile
from xml.etree import ElementTree

root = Path(__file__).resolve().parent
app = root.parent / 'DanCoolZip'
manifest = ElementTree.parse(root / 'AppxManifest.xml')
version = ElementTree.parse(app / 'DanCoolZip.csproj').findtext('.//Version')
if manifest.find('{*}Identity').get('Version') != version + '.0':
    raise ValueError('Match the package version to DanCoolZip.csproj before building.')

# Use the same set of extensions as the classic submenu.
cs = (root.parent / 'DanCoolZip.Core' / 'ArchiveFormats.cs').read_text()
section = cs.split('string[] Extensions = [', 1)[1].split('];', 1)[0]
extensions = re.findall(r'"(\.[a-z0-9]+)"', section)
if '.zip' not in extensions or '.pea' not in extensions:
    raise ValueError('Could not read archive extensions.')

# Reuse the existing largest PNG frame without resampling the application icon.
ico = (app / 'DanCoolZip.ico').read_bytes()
frames = [struct.unpack_from('<II', ico, 14 + 16*i) for i in range(struct.unpack_from('<H', ico, 4)[0])]
size, offset = max(frames)
png = ico[offset:offset + size]
if not png.startswith(b'\x89PNG\r\n\x1a\n'):
    raise ValueError('The icon must include a PNG frame.')

wsl = os.name != 'nt'
base = '/mnt/c/Windows/Temp' if wsl else None
with tempfile.TemporaryDirectory(prefix='dancoolzip-shell-', dir=base) as folder:
    work = Path(folder)
    for name in ('Command.cpp', 'test.cpp', 'Preview.cpp', 'Listing.cpp', 'Listing.h', 'testpreview.cpp'):
        shutil.copyfile(root / name, work / name)
    (work / 'DanCoolZip.ico').write_bytes(ico)
    (work / 'Shell.rc').write_text('101 ICON "DanCoolZip.ico"\n')
    (work / 'Extensions.inc').write_text(', '.join(f'L"{s}"' for s in extensions))
    (work / 'Shell.def').write_text('EXPORTS\n DllGetClassObject=ShellGetClassObject PRIVATE\n DllCanUnloadNow=ShellCanUnloadNow PRIVATE\n')
    (work / 'Preview.def').write_text('EXPORTS\n DllGetClassObject PRIVATE\n DllCanUnloadNow PRIVATE\n')
    script = r'''@echo off
setlocal
set "DIR="
for /f "usebackq delims=" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "DIR=%%i"
if not defined DIR exit /b 1
call "%DIR%\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
rc /nologo Shell.rc || exit /b 1
cl /nologo /std:c++17 /EHsc /W4 /WX /O2 /MT /LD Command.cpp Shell.res /link /def:Shell.def /out:DanCoolZip.Shell.dll || exit /b 1
cl /nologo /std:c++17 /EHsc /W4 /WX /O2 /MT /LD Preview.cpp Listing.cpp /link /def:Preview.def /out:DanCoolZip.Preview.dll || exit /b 1
cl /nologo /std:c++17 /EHsc /MT test.cpp /Fe:test.exe || exit /b 1
test.exe "%CD%\DanCoolZip.Shell.dll" || exit /b 1
cl /nologo /std:c++17 /EHsc /W4 /WX /MT testpreview.cpp Listing.obj /Fe:testpreview.exe || exit /b 1
testpreview.exe "%CD%\DanCoolZip.Preview.dll"
exit /b %errorlevel%
'''
    (work / 'build.cmd').write_bytes(script.replace('\n', '\r\n').encode('ascii'))
    subprocess.run(['cmd.exe', '/d', '/c', 'build.cmd'], cwd=work, check=True)
    out = root / 'bin'
    out.mkdir(exist_ok=True)
    (out / 'DanCoolZip.png').write_bytes(png)
    shutil.copyfile(work / 'DanCoolZip.Shell.dll', out / 'DanCoolZip.Shell.dll')
    shutil.copyfile(work / 'DanCoolZip.Preview.dll', out / 'DanCoolZip.Preview.dll')
