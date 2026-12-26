"""Stream ACE entries to DanCoolZip without extracting them to the filesystem."""
import codecs
import re
import struct
import sys
import zlib
import acefile

MAX_MEMBER = 256 * 1024 * 1024
MAX_MEMBERS = 10000
RESERVED = re.compile(r'^(con|prn|aux|nul|com[1-9]|lpt[1-9])(?:\.|$)', re.I)


def valid_name(raw, encoding, directory):
    name = raw.decode(encoding, 'strict').replace('\\', '/')
    if directory:
        name = name.rstrip('/')
    if not name or name.startswith('/') or len(name.encode('utf-8')) > 65535:
        raise ValueError('invalid ACE path')
    for part in name.split('/'):
        if (not part or part in ('.', '..') or part[-1] in ' .' or RESERVED.match(part)
                or any(ord(c) < 32 or ord(c) == 127 or c in ':<>"|?*' for c in part)):
            raise ValueError('invalid ACE path')
    return name


def run():
    if len(sys.argv) not in (2, 3, 4):
        raise ValueError('expected archive path and optional code page')
    raw_password = sys.stdin.buffer.read()
    if len(raw_password) > 65536:
        raise ValueError('password too long')
    password = raw_password.decode('utf-8', 'strict') if raw_password else None
    encoding = codecs.lookup(sys.argv[2] if len(sys.argv) >= 3 else 'cp437').name
    probe = len(sys.argv) == 4 and sys.argv[3] == 'probe'
    with acefile.open(sys.argv[1]) as archive:
        if archive.volume != 0:
            raise ValueError('open first ACE volume')
        members = archive.getmembers()
        if len(members) > MAX_MEMBERS:
            raise ValueError('too many ACE members')
        encrypted = any(m.is_enc() or any(h.flag(acefile.Header.FLAG_PASSWORD) for h in m._headers) for m in members)
        if encrypted and password is None:
            sys.stdout.buffer.write(b'DCACEREQ')
            sys.stdout.buffer.flush()
            return
        if probe:
            sys.stdout.buffer.write(b'DCACENON')
            sys.stdout.buffer.flush()
            return
        names, files, entries = set(), set(), []
        for member in members:
            # Reject Windows reparse points/devices and Unix symbolic links.
            if any(h.attribs & (0x400 | 0x40) or ((h.attribs >> 16) & 0xf000) == 0xa000 for h in member._headers):
                raise ValueError('ACE link or device')
            if not (0 <= member.size <= MAX_MEMBER and 0 <= member.packsize <= MAX_MEMBER):
                raise ValueError('ACE member exceeds size limit')
            if member.is_dir() and member.size:
                raise ValueError('invalid ACE directory size')
            name = valid_name(member.raw_filename, encoding, member.is_dir())
            folded = name.casefold()
            if folded in names:
                raise ValueError('duplicate ACE path')
            names.add(folded)
            if not member.is_dir():
                files.add(folded)
            entries.append((member, name))
        if sum(member.size for member, _ in entries) > 4 * 1024**3:
            raise ValueError('ACE file set exceeds 4 GiB')
        for name in names:
            parts = name.split('/')
            if any('/'.join(parts[:i]) in files for i in range(1, len(parts))):
                raise ValueError('ACE file is a parent path')
        out = sys.stdout.buffer
        out.write(b'DCACE01\x00' + struct.pack('<I', len(entries)))
        for member, name in entries:
            name_bytes = name.encode('utf-8')
            out.write(struct.pack('<IBQI', len(name_bytes), int(member.is_dir()), member.size, member.crc32))
            out.write(name_bytes)
            count, crc = 0, 0
            for block in archive.readblocks(member, pwd=password):
                count += len(block)
                if count > member.size or count > MAX_MEMBER:
                    raise ValueError('ACE output exceeds declared size')
                crc = zlib.crc32(block, crc)
                out.write(block)
            if count != member.size or ((~crc) & 0xffffffff) != member.crc32:
                raise ValueError('ACE content size or CRC mismatch')
        out.write(b'DONE')
        out.flush()


if __name__ == '__main__':
    try:
        run()
    except Exception as error:
        print('ACE decoder failed', file=sys.stderr)
        sys.exit(1)
