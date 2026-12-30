# DanCoolZip compatibility

DanCoolZip runs on Windows x64. The comparison uses the [Bandizip for Windows format list](https://en.bandisoft.com/bandizip/), [edition table](https://en.bandisoft.com/bandizip/help/edition-comparison/) and [Windows help](https://en.bandisoft.com/bandizip/help/). Keep another reader for unsupported variants. For BlakHole, the table distinguishes producer samples from generated tests.

## Create

DanCoolZip writes 15 formats. A separate 7-Zip installation extracted matching bytes from 13 formats, including the EXE payload without launching it. Independent Python decoders verified all four BH compression levels.

| Format | What the writer produces |
| --- | --- |
| ZIP | Unicode names, optional AES-256 protection, numbered parts and traditional .z01 volumes |
| 7Z | LZMA2, optional solid compression, encrypted filenames with a password and numbered parts |
| ZIPX | XZ method 95 for files. Choose ZIP or 7z for 4 GiB or more or 65,535 entries or more |
| EXE | A Windows self-extractor with a 7z payload and no post-extraction command |
| TAR | An uncompressed file tree |
| TAR.ZST | A TAR stream with checksummed Zstandard frames. Fast uses level 1 and Maximum uses 19. Native Normal selects level 1, 3 or 5 per frame. Streaming Normal uses 3 |
| TGZ, TBZ2, TXZ | A TAR compressed with gzip, bzip2 or XZ |
| LZH | Level 0 headers, LH7 compression or stored files. ASCII paths up to 230 characters and files below 4 GiB |
| ISO | ISO 9660 with Joliet names |
| GZ, XZ, BZ2 | One input file |
| BH | Store writes method 0. Fast and Normal use Deflate (8). Maximum uses BZip2 (12). Incompressible entries use Store. UTF-8 paths up to 258 bytes. Files below 4 GiB. No password on creation |

## Read

The table groups all 48 input labels from Bandisoft, counting TBZ/TBZ2 once. Each row describes the samples tested and their limits. A successful sample does not establish support for every producer, compression method, password scheme or volume layout.

| Input labels | Evidence and limits |
| --- | --- |
| 7Z, TAR, ZIP, ZIPX, SFX(EXE) | Round trips, integrity checks and byte comparisons. The SFX test used a 7z payload. ZIPX used XZ |
| RAR, RAR5 | Read-only. Verified first and later parts of RAR 2, 4 and 5 sets. Rejects missing volumes indicated by split records or end markers. Older sets can lack a marker after a complete file |
| ARJ, CAB, DEB, WIM, XPI | External samples from ARJ, MakeCab, dpkg-deb, 7-Zip and a ZIP writer. Every DEB member matched ar |
| Compound(MSI), NSIS | Read streams from a Windows Installer database and files from a generated NSIS package. No installation or execution |
| GZ, XZ, BZ, BZ2, BR, LZ4, ZSTD | Single-stream tests. The original BZip and BZip2 readers use the file signature. Both BZip 0.15 and 0.21 sample pairs matched their reference outputs |
| LZ, LZMA, Z | External lzip, standalone LZMA and Unix compress samples |
| TBZ/TBZ2, TGZ, TLZ, TXZ | Extract the TAR tree in one step. Tests used bzip2, gzip, lzip and XZ respectively |
| LHA, LZH | jLHA and DanCoolZip samples. Windows-incompatible link entries are rejected |
| ISO, IMG, UDF | Joliet, ISO-compatible IMG and UDF samples. Other disk layouts remain unverified |
| BIN | Constructed raw CD track with a known ISO. Mode 1 and Mode 2 Form 1 sector tests. No audio or mixed tracks |
| DAA(1.0), ISZ | PowerISO DAA 1.0 and 1.1, gBurner GBI and UltraISO ISZ. Tests cover plain, split and password-protected images, including ISZ AES-128, AES-192 and AES-256. The optional disc reader handles DAA 1.1, protected DAA and GBI. Requires a supported ISO or UDF file system |
| AES | AES Crypt test with a supplied password. This is separate from ZIP and 7z encryption |
| ACE | Stored, ACE 1 and 2, solid compression, split sets and CP437 names. The extended reader opens known-password ACE, including a solid split WinAce set. Limits include 256 MiB per member, 10,000 entries and 4 GiB decoded. Protected views have a separate 128 MiB ZIP limit |
| PMA | Stored PM0, PM1 and PM2 from PMARC. Level 0 with ASCII names and no extensions. A CP/M name with an empty extension loses its trailing dot on Windows |
| ALZ, EGG | Tested 12 ALZ and 18 EGG archives, including split sets, empty files and non-English names. Built-in readers stream stored and Deflate data, plus EGG BZip2 and LZMA. The optional helper adds modified ALZ BZip2, AZO, solid EGG and split support. Eight more samples opened with known passwords. Protected views use up to 128 MiB of ZIP data. The helper times out after five minutes |
| UU, UUE, XXE | Known text encodings with begin and end markers |
| ASAR | Verified [Electron’s mixed package](https://github.com/electron/asar/tree/41df55fdda06f4b9241e5486b9ebbea173908c2f/test/expected) with embedded files, an empty file and an external .asar.unpacked file. Checks sizes and available SHA-256 hashes. Rejects links and Windows junctions |
| PEA | Little-endian PEA 1.x, single files and six-digit volume sets. Stored data and PCOMPRESS levels 1–3. Checks item, stream and volume tags when present. Reads 16 password-based modes and optional key files. Encrypted payload and unlocked view each have a 128 MiB limit. Read-only |
| ZPAQ | The optional reader opens streaming archives and journal snapshots. Tests include three revisions across three volumes and two protected revisions in both single and split backups. Select every numbered volume. The reader cannot always detect a missing last part. No index-only restoration. Limits include 256 MiB per segment, 512 MiB for the declared model and five minutes per read. Protected scratch and ZIP data each have a 128 MiB limit |
| BH | Original archives verified for Store, Deflate and BZip2. The same methods work with a supplied password on the tested PowerArchiver files. Protected views use up to 128 MiB. Methods 1 and 3 remain experimental |

[BZip 0.15](https://sourceware.org/pub/bzip2/bzip-0.15.tar.gz) and [0.21](https://sourceware.org/pub/bzip2/bzip-0.21.tar.gz) include the same two compressed streams. Both decoded to the original bytes. The [SharpCompress samples](https://github.com/adamhathcock/sharpcompress/tree/6dc071ecdd5ad2ae9a5c562e64260a3d590ce66f/tests/TestArchives/Archives) supplied the three RAR sets and seven legacy ZIPs. Removing each ZIP central directory left 21 recoverable files. All 21 matched the original sizes and checksums.

### BlakHole interoperability

The original [PACL 1.5](https://web.archive.org/web/20010509230116id_/http://www.powerarchiver.com/download/pacl15.exe), [PACL 2.0](https://web.archive.org/web/20010413222238id_/http://www.powerarchiver.com/download/pacl20.exe) and [PowerArchiver 6.11](https://web.archive.org/web/20010413121057id_/http://www.powerarchiver.com/download/powarc61.exe) produced 11 non-trial archives at the documented compression levels. Ten had distinct hashes. Their 28 records used Store (6) or Deflate (22). Each original reader and DanCoolZip restored both input files in all 11 runs. Two PACL 2.0 files repeated identical records. DanCoolZip accepts adjacent byte-for-byte repeats with the observed PACL header. It still rejects conflicting filenames.

[PowerArchiver PACL 7 and 9 Beta 5](https://www.powerarchiver.com/download-powerarchiver/) each produced genuine method 12 files with `-cb`. Tests ran PACL 7 x86 and PACL 9 x86 and x64. DanCoolZip restored the original bytes in all 45 unprotected runs across 15 settings and all nine protected runs. The 45 runs produced 11 distinct archive hashes. The installed Bandizip 8.3.0.1 reader passed 42 of 45 unprotected runs. It reported CRC errors for all three BZip2 outputs. Python verified the six BZip2 payloads and their CRCs. Use **Normal** when sharing with Bandizip users.

The 1999 [ArcComp 1.0b](https://web.archive.org/web/20010709141504id_/http://www.ziptv.com/en/addons/arcutil10b.exe) writer produced methods 0 and 8. All three outputs passed both readers. All four [FilZip 3.06](https://www.filzip.com/en/features.html) settings produced one identical plain Deflate archive. DanCoolZip recognizes that header and warns about missing checksums. Independent tests matched both original files. Repair skips entries without checksums.

The [ZipTV 1.0](https://web.archive.org/web/20030805005352id_/http://www.ziptv.com/download/ztvax01u.exe), [2.0](https://web.archive.org/web/20040204155504id_/http://www.ziptv.com/download/ZTVAX02U.EXE) and [3.0](https://web.archive.org/web/20040409035212id_/http://www.ziptv.com/download/ztvax03u.exe) ActiveX trials wrote method 3 with Fuse. The trials document incompatibility with other readers. ZipTV restored the original files in all three versions. The method 3 checksums differed from the inputs. DanCoolZip rejected those entries and Bandizip reported an unsupported method. **Repair archive** saved the independently verified stored file in each mixed test. A standard method 3 archive with matching checksums and an original method 1 archive are still needed.

The [PowerArchiver fixtures](https://github.com/RaulMerelli/Peare/blob/5b29cbe7688eaa51cb973b242b23e3bd0af8b0cb/tests/formats/blakhole/fixtures/README.md), [Lazarus Unpacker sample](https://github.com/PascalVault/Lazarus_Unpacker/blob/8687af6d692af46a0a73317a2046b22e4094259a/_TestFiles/packed.bh) and [Archive Team sample](https://sembiance.com/fileFormatSamples/archive/blakHole/) supplied the six distinct BH files. REA inventoried eight candidates in a ZIP. One was a duplicate and one was BinHex. The six unique BH files had four stored members and ten Deflate members. It could not parse BH directly. Bandizip and DanCoolZip produced identical paths and bytes on the four unprotected archives. DanCoolZip matched the original files on the two protected archives. On separate generated tests, Bandizip accepted method 1, rejected method 3 as unsupported and reported a CRC error for method 12. DanCoolZip runs independently of Bandizip.

A separate search checked [Batch Zip Toolkit](https://www.compression.ru/compression.ru/arctest/self/bztk.htm) 2.02, 2.04 and [3.00](https://www.sac.sk/files.php?d=7&l=B). REA inventoried the packages and their 63 extracted files. A byte search found no BH signatures. A search of 14 public repository trees found no additional samples. Neither search produced a non-trial method 1 or 3 file.

A further search found 21 matching downloads among 47 candidates. These included [ZipTV’s console tools](https://web.archive.org/web/20070822201517id_/http://www.ziptv.com/download/ZipTV_Console_Sources.zip), FilZip and IBExpert examples. REA inventoried the downloads. A separate check of 139 files and nested members found no valid BH record. The 2004 ArcComp source selects Store or Deflate for BH. The search remains incomplete.

The latest search read 73 of 78 public repository trees. The six BH downloads matched earlier samples by SHA-256. REA inventoried those files and the contents of four other packages. A separate header scan found no BH records among the 35 members of those packages. They included [ArcComp](https://www.madobe.net/archiver/lib/bh32.html), an [unpacking example](https://www.madobe.net/archiver/dev/unpacksample.lzh) and [PibARV and PibARX](https://www.sac.sk/files.php?d=7&l=P). The original ArcComp source maps its three BH settings to Store and two Deflate levels. Explorer can list BH names without decoding a member. Only a successful extraction with matching bytes can confirm support for a method.

Other samples came from [Peare](https://github.com/RaulMerelli/Peare/tree/5b29cbe7688eaa51cb973b242b23e3bd0af8b0cb/tests/formats), [CompressionWorkbench](https://github.com/Hawkynt/CompressionWorkbench/tree/fe7920a7bc8f3940093d1d1d155700b2cb6ff450/Compression.Tests/Ace/ReferenceVectors), [lhasa](https://github.com/fragglet/lhasa/tree/master/test/archives), [unarc-rs](https://github.com/mkrueger/unarc-rs), [unalz](https://github.com/alkegi/unalz) and [unegg](https://github.com/alkegi/unegg).

The disc readers follow the [ISZ specification](https://www.ezbsystems.com/isz/iszspec.txt) and [DAA 1.0 format description](https://isc.sans.edu/diary/rss/25246). The other readers use the [PEA specification](https://peazip.github.io/pea_help.pdf) and [ZPAQ level 2 specification](https://mattmahoney.net/dc/zpaq206.pdf).

### Additional reader checks

[PeaZip 11.5.0](https://github.com/peazip/PeaZip/releases/tag/11.5.0) produced 56 single archives and 20 split sets with 241 volumes. Each restored the original 364,000 bytes. The single-file cases cover every pairing of four compression levels with the 14 [integrity options](https://github.com/peazip/PeaZip/blob/f66634611dc81739ab3d066622f120c2c58ba110/peazip-sources/dev/pea_utils.pas#L1105). These include no checksum, Adler-32, CRC-32, CRC-64/WE, MD5, RIPEMD-160, SHA-1, SHA-256, SHA-512, Whirlpool, SHA3-256, SHA3-512, BLAKE2s and BLAKE2b. The reader uses [Bouncy Castle](https://www.nuget.org/packages/BouncyCastle.Cryptography/2.7.0) for some of these checks. All 56 copies with damaged trailers failed. The split tests also rejected a damaged, missing or extra part.

The [PEA reader](https://github.com/peazip/PeaZip/blob/f66634611dc81739ab3d066622f120c2c58ba110/peazip-sources/dev/pea.pas) supports AES-CTR with HMAC, AES, Twofish and Serpent EAX at both key sizes, and the nine TRI, SRI and HRI combinations. DanCoolZip verifies the authentication tag before reading entries. SRI and HRI accept cost levels 0–2 to bound memory use. TRI accepts levels 0–7. The desktop Open dialog accepts the original key file. PeaZip uses up to its first 2,048 bytes.

All 31 encrypted PeaZip samples passed preview, testing and extraction. Five were split sets and nine required key files. All 31 rejected an incorrect password and a modified authentication tag with a valid volume checksum. Three additional writer runs with long key files timed out and produced incomplete data. Those runs are excluded.

The [ACE samples](https://github.com/Hawkynt/CompressionWorkbench/blob/fe7920a7bc8f3940093d1d1d155700b2cb6ff450/Compression.Tests/Ace/ReferenceVectors/README.md), [DAA and GBI images](https://github.com/Hawkynt/CompressionWorkbench/blob/fe7920a7bc8f3940093d1d1d155700b2cb6ff450/Compression.Tests/Daa/ReferenceVectors/README.md) and [PowerISO and UltraISO fixtures](https://github.com/RaulMerelli/Peare/tree/5b29cbe7688eaa51cb973b242b23e3bd0af8b0cb/tests/formats) provide independent checks. Protected images use a memory mapping capped at 16 GiB or half the available memory reported by .NET, whichever is smaller. Windows can page memory to disk. **Save disc image as ISO** creates a new unencrypted copy and verifies its bytes against the decoded image. This comparison cannot detect all damage in the original.

A damaged ZPAQ backup can also trigger a password prompt. If your password fails, check the volume sequence and the original backup. The version picker reads and validates the journal before showing earlier files.

## Daily workflows and paid features

The classic Explorer menu and Everypane’s quick menu share a Windows shell extension. The Windows 11 menu offers the same commands. Quick ZIP, 7z and custom naming combine selected files and folders into one archive. ZIP repair accepts the first `.z01` or `.zip.001` volume.

When a selection exceeds the [Windows command line limit](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-createprocessw), the extension passes paths through the new process's environment. DanCoolZip clears those entries on receipt. This transfer accepts up to 100,000 paths in up to 1,024 groups. Windows and individual archive formats may impose lower limits.

| Task | DanCoolZip behavior | Remaining differences |
| --- | --- | --- |
| Explore and extract | Browse folders, search, preview, select, copy and open nested archives. Ctrl+drag sends up to 4,096 files totaling at most 16 MiB from memory to Explorer | Use ordinary drag for folders, larger groups, split sets and archives with download markers. Ordinary drag and nested browsing use temporary files |
| Extract here | Smart mode avoids an extra folder for a single file or shared top folder. Merge offers Keep both, Skip, Overwrite and a prompt per conflict with an option to repeat the choice | Overwrite stops on a file and folder type conflict |
| Recycle archive | Ask before moving a local archive to the Recycle Bin, either directly or after a successful full extraction | Excludes split archives, nested views, ASAR, ZPAQ, changed files and network drives |
| Process several archives | Test, scan, extract or convert up to three archives concurrently. Batch conversion writes separate ZIP or 7z files and numbers duplicate names. A single unencrypted ZIP can extract independent entries with up to four readers | Batch conversion declines encrypted sources. Other formats, encrypted ZIPs and split sets use one reader per archive |
| Modify an archive | Add, delete, rename, replace and create folders in a single unencrypted ZIP, 7z, TAR, TGZ, TBZ2, TXZ, TAR.ZST, checksummed BH, LZH or LHA. ZIP also supports comments and optional backups. Other edits use a verified rebuild and keep a dated backup | Rebuilding can change compression and metadata. Split sets and protected files require a new archive. Changed ZIPX entries can use Deflate |
| Edit a document | Edit UTF-8 text up to 4 MiB inside an editable archive. Edit a working copy or an inner ZIP, 7z, supported TAR, BH, LZH or LHA. Monitor saves and confirm changes before replacing an entry | The monitor runs while the dialog is open. Optional Notepad launch for .txt copies only |
| Names and details | ZIP64 and numbered ZIPs support manual code pages and verified Unicode fields. BH, ACE and ordinary ALZ offer code pages | Classic split ZIPs support directories across volumes. The ALZ helper uses its own name decoder |
| Compression | Choose Fast, Balanced, Maximum, Smart or manual settings. Fast ZIP uses up to 32 workers. Fast ZIP allows shared reads and checks size and timestamp changes | No snapshot of exclusively locked files. Large archive limits need load tests |
| Solid 7z extraction | One pass for multiple files in a single unencrypted LZMA or LZMA2 archive with file checksums | The standard reader handles split sets, encrypted data, missing checksums and other filter combinations |
| Split and join | Create numbered ZIP or 7z sets and traditional .z01 sets. Split and join raw files with a separate SHA-256 check | A classic ZIP directory can span volumes. Individual headers must fit on one volume. Minimum part size is 64 KiB. Use numbered parts for ZIP64 |
| Explorer | Classic submenu and optional native Windows 11 submenu, quick ZIP and 7z, automatic filenames, smart extraction, file splitting and joining, Open With and Send to. Everypane can enable DanCoolZip in **Right-click menu…** | The classic and preview handlers need a local fixed drive. Only the unsigned modern menu requires Developer Mode. Windows controls which menu appears and which app opens each format |
| Explorer Preview pane | Press **Alt+P** to list names and sizes for ZIP, ZIPX, 7z, RAR, TAR, CAB, CBZ, CBR, CB7, JAR, APK, WAR, NUPKG, XPI, BH, LZH, LHA, ARJ, CPIO, AR, DEB, ISO, UDF and WIM | Shows up to 200 entries from a single stream. The reader limits input to 64 MiB and checks time and operation limits between reads and seeks. It never asks for passwords. Hidden names, split sets and damaged headers can prevent a listing. A listing does not verify file contents |
| Scan for malware | Ask the Windows antimalware provider to scan contents. A reported threat blocks the open view | Requires a working provider. Manual scans and optional scans before browsing, batch extraction or batch conversion. A clean result cannot guarantee safety |
| Repair archive | Preview recoverable file counts or write verified records to a new ZIP. Read traditional and numbered split ZIPs across volume boundaries. ZIP and ZIPX support Store, Shrink, Reduce 1–4, Implode, Deflate, Deflate64, BZip2, LZMA, Zstandard and XZ. BH recovery checks each entry before including it | Keep all ZIP parts together. Shrink, Reduce and Implode require local sizes. Shrink limits input and output to 64 MiB each. Skips protected or unverifiable records. BH recovery stops at a broken record boundary. Cannot restore missing bytes |
| Manage passwords | Reveal saved passwords briefly, make an encrypted backup and recover one entry or restore the list with a new master password. Create a verified protected ZIP or 7z copy after unlocking the source | Recovery requires a saved entry or an earlier backup and its code. No guessing or reset of an unknown archive password |
| Images | Preview and browse the thumbnail gallery without launching members | File, pixel and supported-image limits apply |
| Preferences and automation | Accent colors, history, compression settings, JSON import and export, and a command-line mode | DanCoolZip uses its own switches and preference files. No settings migration, enterprise deployment tools or automatic updates |
