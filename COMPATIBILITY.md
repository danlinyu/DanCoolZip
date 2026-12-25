# DanCoolZip 0.3.0 compatibility

DanCoolZip runs on Windows x64. The comparison uses the [Bandizip for Windows format list](https://en.bandisoft.com/bandizip/), [edition table](https://en.bandisoft.com/bandizip/help/edition-comparison/) and [Windows help](https://en.bandisoft.com/bandizip/help/). Keep another reader for BH and for variants outside the limits below.

## Create

A separate 7-Zip installation tested and extracted a sample of each of the 13 outputs. The extracted bytes matched the source. The EXE check read its payload without launching the executable.

| Format | What the writer produces |
| --- | --- |
| ZIP | Unicode names, optional AES-256 protection and numbered parts |
| 7Z | LZMA2, optional solid compression, encrypted filenames with a password and numbered parts |
| ZIPX | XZ method 95 for files. Choose ZIP or 7z for 4 GiB or more or 65,535 entries or more |
| EXE | A Windows self-extractor with a 7z payload and no post-extraction command |
| TAR | An uncompressed file tree |
| TGZ, TBZ2, TXZ | A TAR compressed with gzip, bzip2 or XZ |
| LZH | Level 0 headers, LH7 compression or stored files. ASCII paths up to 230 characters and files below 4 GiB |
| ISO | ISO 9660 with Joliet names |
| GZ, XZ, BZ2 | One input file |

## Read

The table groups all 48 input labels from Bandisoft, counting TBZ/TBZ2 once. Each row describes the samples tested and their limits. A successful sample does not establish support for every producer, compression method, password scheme or volume layout.

| Input labels | Evidence and limits |
| --- | --- |
| 7Z, TAR, ZIP, ZIPX, SFX(EXE) | Round trips, integrity checks and byte comparisons. The SFX test used a 7z payload. ZIPX used XZ |
| RAR, RAR5 | Two external RAR samples matched 7-Zip. Read-only. Other RAR methods, comments and multipart layouts need more testing |
| ARJ, CAB, DEB, WIM, XPI | External samples from ARJ, MakeCab, dpkg-deb, 7-Zip and a ZIP writer. Every DEB member matched ar |
| Compound(MSI), NSIS | Read streams from a Windows Installer database and files from a generated NSIS package. No installation or execution |
| GZ, XZ, BZ, BZ2, BR, LZ4, ZSTD | Single-stream tests. BZ uses the bzip2 decoder. Original bzip1 streams remain unverified |
| LZ, LZMA, Z | External lzip, standalone LZMA and Unix compress samples |
| TBZ/TBZ2, TGZ, TLZ, TXZ | Extract the TAR tree in one step. Tests used bzip2, gzip, lzip and XZ respectively |
| LHA, LZH | jLHA and DanCoolZip samples. Windows-incompatible link entries are rejected |
| ISO, IMG, UDF | Joliet, ISO-compatible IMG and UDF samples. Other disk layouts remain unverified |
| BIN | Constructed raw CD track with a known ISO. Mode 1 and Mode 2 Form 1 sector tests. No audio or mixed tracks |
| DAA(1.0), ISZ | Constructed images of a known ISO. Single-volume unencrypted DAA 1.0 with standard 76-byte header or ISZ with 2048-byte sectors and a chunk table. Vendor-produced images still need testing |
| AES | AES Crypt test with a supplied password. This is separate from ZIP and 7z encryption |
| ACE, PMA | Stored entries only. Constructed ACE and external PMA level 0 samples. Compressed entries are unsupported |
| ALZ, EGG | Constructed stored and Deflate samples with CRC checks. Single unencrypted archives. Limit of 64 MiB per ALZ entry or EGG block. No solid EGG |
| UU, UUE, XXE | Known text encodings with begin and end markers |
| ASAR | Constructed Electron package with embedded files and SHA-256 checks. No links or external unpacked files |
| PEA | Eight PeaZip samples. Single-volume, little-endian PEA 1.x with stored or PCOMPRESS data. Supports no checksum, CRC-32, SHA-256 and SHA-512. No encrypted streams |
| ZPAQ | Requires the optional reader. External unencrypted single and multi-revision backups matched the latest live files. No rollback. Limits of 256 MiB per segment, 512 MiB for the declared model and five minutes per read |
| BH | Unsupported. No verified BlakHole decoder or compatible reference sample |

The disc readers follow the [ISZ specification](https://www.ezbsystems.com/isz/iszspec.txt) and [DAA 1.0 format description](https://isc.sans.edu/diary/rss/25246). The other readers use the [PEA specification](https://peazip.github.io/pea_help.pdf) and [ZPAQ level 2 specification](https://mattmahoney.net/dc/zpaq206.pdf).

## Daily workflows and paid features

| Task | DanCoolZip behavior | Remaining differences |
| --- | --- | --- |
| Explore and extract | Browse folders, expand the selected path, search, preview, select, drag out, copy files and open nested archives | Drag-out and nested browsing use temporary files. Nested copies are read-only. No direct streaming to a drop target |
| Extract here | Smart mode avoids an extra folder for one file or one shared top folder. Collisions receive numbers | No merge, overwrite or interactive conflict rules |
| Process several archives | Test, scan or extract up to three archives concurrently. Each has its own result | No parallel extraction of separate entries within one archive |
| Modify an archive | A single unencrypted ZIP can add, delete, rename, replace, create folders and update comments. Test the copy before replacement. Optional dated backup | Other containers, split sets and encrypted archives need a new archive. Changed ZIPX members can use Deflate. Backups stay beside the original. No automatic Recycle Bin operation |
| Edit a document | Edit UTF-8 text up to 4 MiB inside a ZIP. For other files, save a working copy and confirm the import | No automatic editor launch, change watcher or save-back from nested archives |
| Names and details | Automatic detection and manual code pages for ordinary ZIP names. Show available comments, method, CRC and sizes | The code page override excludes ZIP64 and split directories. Other formats depend on native metadata |
| Compression | Choose levels, thread limits up to 64, solid 7z and Fast ZIP sampling. Fast ZIP allows shared reads and checks size and timestamp changes | No snapshot of exclusively locked files. No claim of matching another app's speed. Large archive limits need load tests |
| Split and join | Create numbered ZIP or 7z sets. Read the parts together. Also read traditional split ZIP sets | No writer for traditional .z01 sets or separate raw file splitter |
| Explorer | Per-user classic submenu, quick ZIP and 7z, smart extraction, Open With and Send to | Windows 11 may require Show more options. Windows controls default apps. No Explorer preview extension |
| Scan for malware | Ask the Windows antimalware provider to scan contents. A reported threat blocks the open view | Requires a working provider. Scans are on demand. A clean result cannot guarantee safety |
| Repair ZIP | Recover intact, unencrypted stored and Deflate records with usable metadata to a new file | No repair of other formats, encrypted records or missing payload bytes |
| Manage passwords | Save known passwords under the Windows account with an optional master password. Select one in the dialog | No forgotten-password recovery |
| Images | Preview and browse the thumbnail gallery without launching members | File, pixel and supported-image limits apply |
| Preferences and automation | Accent colors, history, compression settings, JSON import and export, and a command-line mode | DanCoolZip uses its own switches and preference files. No settings migration, enterprise deployment tools or automatic updates |
