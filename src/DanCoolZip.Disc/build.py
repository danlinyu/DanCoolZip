"""Build the optional CompressionWorkbench DAA/GBI library and its source bundle."""
from concurrent.futures import ThreadPoolExecutor
import hashlib
from pathlib import Path
import shutil
import subprocess
import urllib.request
import zipfile

ROOT = Path(__file__).resolve().parent
REVISION = "fe7920a7bc8f3940093d1d1d155700b2cb6ff450"
PROJECT = "Hawkynt/CompressionWorkbench"
DISC = "Hawkynt.FileFormats.FileSystems/FileFormats/FileFormat.Daa/"
FILES = {
    DISC + "DaaImage.cs": "fac7cf0d25023e8a923ec0fe7dea65327985014e0f2fe7f783edece075b64c2d",
    DISC + "DaaVolumeStream.cs": "f710eea598a9519e27279348c8f5be791995a948eaf4cd844261faf121e0ff93",
    DISC + "DaaCipher.cs": "426dadab243b9f1d0e2463b478244978416ca6b3967717ad50f15d6bfa9548ee",
    "Compression.Registry/ArchivePasswordException.cs": "15ff6d8abd937056a3e6f5e2295d59738675133f293063d54bf88993543af6e0",
    "Compression.Core/Transforms/BcjFilter.cs": "4acd02326196072c4a72e7b7a3a43e5bee32539651201bcb162cd8bb8290b49c",
    "LICENSE": "da7eabb7bafdf7d3ae5e9f223aa5bdc1eece45ac569dc21b3b037520b4464768",
}


def download(path):
    url = f"https://raw.githubusercontent.com/{PROJECT}/{REVISION}/{path}"
    with urllib.request.urlopen(url, timeout=45) as response:
        data = response.read(1024 * 1024)
    if hashlib.sha256(data).hexdigest() != FILES[path]:
        raise ValueError("Unexpected digest for " + path)
    return Path(path).name, data


def build():
    with ThreadPoolExecutor(len(FILES)) as pool:
        files = dict(pool.map(download, FILES))
    vendor = ROOT / "obj/vendor"
    vendor.mkdir(parents=True, exist_ok=True)
    if any(file.name not in files for file in vendor.glob("*.cs")):
        raise ValueError("Unexpected source file in obj/vendor")
    for name, data in files.items():
        (vendor / name).write_bytes(data)
    subprocess.run(["dotnet", "build", "DiscReader.csproj", "-c", "Release", "-warnaserror"], cwd=ROOT, check=True)
    out = ROOT / "bin"
    with zipfile.ZipFile(out / "CompressionWorkbench-source.zip", "w", zipfile.ZIP_DEFLATED) as archive:
        for name, data in files.items():
            archive.writestr("obj/vendor/" + name, data)
        archive.write(ROOT / "DiscReader.csproj", "DiscReader.csproj")
        archive.write(ROOT / "build.py", "build.py")
        archive.writestr("README.txt", f"CompressionWorkbench DAA reader and codecs, LGPL-3.0-or-later.\n"
                         f"Source: https://github.com/{PROJECT}/tree/{REVISION}\n"
                         "Codec package source: https://github.com/Hawkynt/CompressionWorkbench/tree/v1.0.0.776\n"
                         "To rebuild, use dotnet build DiscReader.csproj -c Release with the .NET 10 SDK.\n")
    shutil.copyfile(vendor / "LICENSE", out / "CompressionWorkbench-LICENSE.txt")
    shutil.copyfile(out / "Release/net10.0/CompressionWorkbench.Daa.dll", out / "CompressionWorkbench.Daa.dll")


if __name__ == "__main__":
    build()
