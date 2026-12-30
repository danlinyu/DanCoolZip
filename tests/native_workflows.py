"""Run with Windows Python 3.14 and the published win-x64 DanCoolZip.exe."""
from hashlib import sha256
import os
from pathlib import Path
import random
import subprocess
import sys
import tarfile
import tempfile
import zipfile


def run(*args, native=False, error=False):
    result = subprocess.run([app, '--cli', *args], stdin=subprocess.DEVNULL, capture_output=True,
                            timeout=60, env=dict(os.environ, DCZ_TRACE='1'),
                            creationflags=subprocess.CREATE_NO_WINDOW)
    assert (result.returncode != 0) == error, (args, result.stderr)
    assert (b'DanCoolZip native' in result.stderr) == native, (args, result.stderr)
    return Path(result.stdout.decode('utf8').strip())


def check(folder):
    tree = folder / 'reports'
    (tree / 'empty').mkdir(parents=True)
    sample = random.Random(117).randbytes(13037)
    source = tree / '資料 θ.bin'
    source.write_bytes(sample * 810)
    digest = sha256(source.read_bytes()).digest()
    restore = folder / 'out'
    restore.mkdir()
    for preset, suffix in [('fast', '.zip'), ('balanced', '.tar.zst'), ('smart', '.tar.zst')]:
        path = run('create', '--preset', preset, folder / preset, tree, native=True)
        assert path == folder / (preset + suffix)
        name = 'reports/' + source.name
        if suffix == '.zip':
            with zipfile.ZipFile(path) as archive:
                restored = archive.read(name)
        else:
            with tarfile.open(path, 'r:zst') as archive:
                restored = archive.extractfile(name).read()
        assert sha256(restored).digest() == digest
        run('test', path)
        before = path.read_bytes()
        run('create', '--preset', preset, path, tree, error=True)
        assert path.read_bytes() == before
        output = run('extract', path, restore, native=True)
        assert (output / 'empty').is_dir()
        assert sha256((output / source.name).read_bytes()).digest() == digest
        print('PASS independent read, managed test, collision and native restore', preset)
    assert {p.name for p in restore.iterdir()} == {'reports', 'reports (1)', 'reports (2)'}
    # Test validation and rollback using a completely empty destination.
    dest = folder / 'invalid'
    dest.mkdir()
    invalid = folder / 'invalid.zip'
    for name in ['../invalid.txt', 'bad:stream', 'AUX.txt']:
        with zipfile.ZipFile(invalid, 'w') as archive:
            archive.writestr('ok.txt', 'ok')
            archive.writestr(name, 'bad')
        run('extract', invalid, dest, error=True)
        assert not any(dest.iterdir()) and not (folder / 'invalid.txt').exists()
    print('PASS three invalid Windows paths rejected')
    with zipfile.ZipFile(invalid, 'w') as archive:
        archive.writestr('ok.txt', 'ok')
        archive.writestr('invalid.txt', b'123456789')
    invalid.write_bytes(invalid.read_bytes().replace(b'123456789', b'123456788'))
    run('extract', invalid, dest, error=True)
    damaged = folder / 'damaged.tar.zst'
    data = bytearray((folder / 'balanced.tar.zst').read_bytes())
    data[-1] ^= 1
    damaged.write_bytes(data)
    run('extract', damaged, dest, error=True)
    assert not any(dest.iterdir())
    print('PASS bad ZIP CRC and bad frame checksum leave no output')
    with zipfile.ZipFile(invalid, 'w') as archive:
        with archive.open('legacy.txt', 'w', force_zip64=True) as stream:
            stream.write(b'fallback')
    output = run('extract', invalid, dest)
    assert (output / 'legacy.txt').read_bytes() == b'fallback'
    print('PASS ZIP64 fallback through the desktop runtime')


if __name__ == '__main__':
    app = Path(sys.argv[1]).resolve(strict=True)
    with tempfile.TemporaryDirectory(prefix='dcz-check-') as tmp:
        check(Path(tmp))
