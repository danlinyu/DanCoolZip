"""Build only the three LZ77 decoding modules of unarc-rs, without its archive parser."""
import hashlib
import io
from pathlib import Path
import shutil
import subprocess
import tarfile
import tempfile
import urllib.request

ROOT = Path(__file__).resolve().parent
CRATE = "unarc-rs-0.8.1"
SHA256 = "76dbdf523293e3ebd5ebc20c62dabd76a10f2288ad33b6a5fb3c112d91924e18"


def build():
    with urllib.request.urlopen(f"https://static.crates.io/crates/unarc-rs/{CRATE}.crate", timeout=60) as response:
        archive = response.read()
    if hashlib.sha256(archive).hexdigest() != SHA256:
        raise SystemExit("Unexpected unarc-rs release digest.")
    with tempfile.TemporaryDirectory() as work:
        folder = Path(work)
        with tarfile.open(fileobj=io.BytesIO(archive), mode="r:gz") as package:
            for module in ("bitstream", "huffman", "lz77"):
                source = package.extractfile(f"{CRATE}/src/ace/{module}.rs").read().decode()
                if module == "lz77":
                    # Upstream skips mode switches. A filter needs a different decoder.
                    marker = "let _mode = bs.read_bits(8)?;"
                    if source.count(marker) != 1:
                        raise SystemExit("Unexpected ACE decoder revision.")
                    source = source.replace(marker, 'return Err(ArchiveError::decompression_failed("ACE", "unsupported filter"));')
                (folder / f"{module}.rs").write_text(source, encoding="utf-8")
            license_text = package.extractfile(f"{CRATE}/LICENSE").read()
        shutil.copyfile(ROOT / "reader.rs", folder / "reader.rs")
        subprocess.run(["rustc", "--edition=2021", "-O", "-C", "panic=abort", "reader.rs",
                        "-o", "DanCoolZip.Ace.exe"], cwd=work, check=True)
        out = ROOT / "bin"
        out.mkdir(exist_ok=True)
        shutil.copyfile(folder / "DanCoolZip.Ace.exe", out / "DanCoolZip.Ace.exe")
        (out / "unarc-rs.txt").write_bytes(
            b"unarc-rs 0.8.1 by Mike Krueger, https://github.com/mkrueger/unarc-rs\n"
            b"Apache-2.0. DanCoolZip changes ACE mode switches to report unsupported filters.\n\n" + license_text)


if __name__ == "__main__":
    build()
