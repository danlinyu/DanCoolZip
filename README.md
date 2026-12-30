# DanCoolZip

DanCoolZip is an ad-free archive manager for Windows x64. Drop an archive on the window to browse it. Drop files or folders on Home to create an archive. Drop them on an editable archive to add them. Hold Ctrl to start a new archive instead.

See the [format and workflow comparison](COMPATIBILITY.md) before switching your default archive app.

## Get started

Use the .NET 10 SDK on Windows x64. For all readers, build the five optional helpers before building the app. The sixth helper adds Explorer previews, multi-selection commands and support for Everypane’s quick menu. The helpers require Python 3 and Visual Studio C++ x64 build tools. ACE and EGG also require the stable Windows MSVC Rust toolchain.

For faster ZIP and TAR.ZST operations, also build the optional native engine with Windows Python 3.12 or later. Install the Visual Studio C++ CMake tools with the x64 compiler. The script verifies pinned sources for [zlib-ng](https://github.com/zlib-ng/zlib-ng), [libdeflate](https://github.com/ebiggers/libdeflate) and [Zstandard](https://github.com/facebook/zstd). A self-contained win-x64 publish includes a launcher that handles supported command-line operations without starting the desktop runtime.

The scripts check pinned [ZPAQ](https://mattmahoney.net/dc/zpaq.html) and [unarc-rs](https://crates.io/crates/unarc-rs/0.8.1) downloads. The main ACE reader uses three Rust compression modules. The extended reader uses [acefile](https://pypi.org/project/acefile/0.6.14/) for protected archives, solid archives and additional filters. Build it with 64-bit Windows Python 3.14. It uses a temporary virtual environment. The EGG build uses Cargo.lock for [unegg](https://docs.rs/unegg/0.3.0/) and [unalz](https://docs.rs/unalz/0.3.0/). The disc build verifies pinned [CompressionWorkbench](https://github.com/Hawkynt/CompressionWorkbench/tree/fe7920a7bc8f3940093d1d1d155700b2cb6ff450) sources. It links [Hawkynt.Compression.Core](https://www.nuget.org/packages/Hawkynt.Compression.Core/1.0.0.776). Keep the helper binaries, licenses and disc reader source bundle together. Rebuild the ACE and ZPAQ helpers when upgrading from 0.5.1. The current helpers read a supplied password from a private input pipe.

```powershell
python src/DanCoolZip.Zpaq/build.py
python src/DanCoolZip.Ace/build.py
python src/DanCoolZip.Ace/build_filters.py
python src/DanCoolZip.Egg/build.py
python src/DanCoolZip.Disc/build.py
python src/DanCoolZip.Shell/build.py
python src/DanCoolZip.Native/build.py
```

Build and start the app from the repository root in PowerShell.

```powershell
dotnet build DanCoolZip.slnx -c Release
dotnet run --project src/DanCoolZip -c Release --no-build
```

To make a portable build that includes its own .NET runtime, run the following command.

```powershell
dotnet publish src/DanCoolZip/DanCoolZip.csproj -r win-x64 --self-contained true -c Release -p:DebugType=None -p:DebugSymbols=false -o artifacts/DanCoolZip-win-x64
```

Keep the entire output folder together. Start `artifacts/DanCoolZip-win-x64/DanCoolZip.exe`. The app uses [SharpSevenZip](https://www.nuget.org/packages/SharpSevenZip/2.0.137), [7-Zip](https://www.7-zip.org/), [Magick.NET](https://www.nuget.org/packages/Magick.NET-Q8-x64/15.1.2) and [System.IO.Hashing](https://www.nuget.org/packages/System.IO.Hashing/10.0.1).

## Use File Explorer and Everypane

1. Keep the app in a permanent folder. Choose **Tools → Enable Explorer integration**.
2. Select one or more files or folders. Right-click the selection and choose **DanCoolZip**. For the classic menu on Windows 11, use **Show more options** or press **Shift+F10**.
3. Choose **Create ZIP here** or **Create 7z here** to pack the selection into one archive. Choose **Compress with DanCoolZip** to set a destination, format or password.

For several items, the quick commands use the first item's parent folder for the location and name. Selecting two files in `Reports` creates `Reports.zip` in that folder. If that name exists, DanCoolZip creates `Reports (1).zip`. At a drive root, the default name is `Archive`.

The classic menu uses `DanCoolZip.Shell.dll` on a local fixed drive. Select several archives to extract, test, scan or convert them together. Builds without this extension provide a basic single-item menu. **Send to → DanCoolZip** also accepts multiple items.

To see what an archive contains, select it in Explorer and press **Alt+P** to show the Preview pane. The pane lists names, folders and unpacked sizes for up to 200 entries. The heading gives the total count. Open DanCoolZip to search the whole list, enter a password or check the files.

The [preview handler](https://learn.microsoft.com/en-us/windows/win32/shell/building-preview-handlers) reads metadata without extracting files or starting the app. It leaves existing preview handlers and Windows preview settings in place. Windows runs the reader in its separate preview host. Registration copies the reader and its archive library to `%LOCALAPPDATA%\DanCoolZip\Preview` so the Windows 11 menu package can stay registered. Removal clears these copies when Windows releases them. If a file is still in use, the next registration or removal retries cleanup.

In Everypane for Windows, open **Settings → Right-click menu…** and enable **DanCoolZip**. If Everypane was already running during registration, reopen it to reload its list of extensions. The quick menu and **More Windows options** use the same commands for local files and folders.

The optional [Windows 11 menu](https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/integrate-packaged-app-with-file-explorer) uses the same action list. If Windows always shows the classic menu, the modern extension steps aside to avoid a duplicate submenu.

The personal build registers an [unsigned development package](https://learn.microsoft.com/en-us/windows/apps/develop/testing/loose-file-registration) from a local folder when Developer Mode is already enabled. It leaves Windows security settings and your menu preference unchanged. The classic extension works without Developer Mode.

To name archives automatically, choose **Tools → Settings → Custom archive filename**. Right-click the selection and choose **DanCoolZip → Compress with custom name**. The default `${NAME}_%Y%m%d.zip` uses the item or parent folder name and today's date. Use `%y` for a two-digit year and `%H%M%S` for the time.

The extension selects ZIP, 7z, TAR, TGZ, TBZ2, TXZ, TAR.ZST, ISO, ZIPX, LZH or BH. The pattern accepts one filename. It cannot redirect output to another folder.

On an archive, the menu also offers **Open**, **Extract**, **Extract here (smart)**, **Test** and **Scan**. **Repair ZIP archive** appears for ZIP, ZIPX and first `.z01` or `.zip.001` volumes. Keep all parts together. For BH, choose **Recover BH files to ZIP**. Choose **Split file** on a file or **Join parts** on the first `.001` part. Explorer extraction creates a new folder beside the archive. DanCoolZip preserves nested paths and numbers the folder if its name already exists.

Registration applies only to your Windows account. To open a format by double-clicking, choose **Tools → Choose default apps** and select its extension in Windows Settings. To remove the commands, choose **Tools → Remove Explorer integration** before moving or deleting the app. The executable also accepts `--register` and `--unregister`.

## Create and split archives

In **New archive**, choose a **Preset**. Check the format beside it before choosing **Create**. The dialog starts in **Custom** with your preferred format.

| Preset | Output | When to use it |
| --- | --- | --- |
| Fast | ZIP | Share an ordinary ZIP. DanCoolZip compresses files and large blocks in parallel with DEFLATE. |
| Balanced | TAR.ZST | Back up a folder with Zstandard. Use a compatible reader. This format cannot encrypt or split the archive. |
| Maximum | 7z | Compress files together with LZMA2. This can take more time and memory. |
| Smart | ZIP or TAR.ZST | Let DanCoolZip sample your files and show the chosen format. Choose Fast for guaranteed ZIP compatibility. |

Smart checks up to 128 paths and samples up to 32 KiB from each of 16 files. It chooses Balanced when those files total at least 1 MiB or number at least eight, and the sample shrinks by at least 10%. Otherwise it chooses Fast. Password protection or splitting already selected in the dialog keeps Smart on ZIP.

In **Custom**, choose ZIP, 7z, ZIPX, self-extracting EXE, TAR, TGZ, TBZ2, TXZ, TAR.ZST, LZH, ISO, BH, GZ, XZ or BZ2. The last three take a single file. Select **Solid compression** for 7z or EXE to compress files together. Clear it for independent access.

For **BH (BlakHole)**, choose **Normal** for compatibility with Bandizip. **Maximum** writes BZip2 when it saves space. Bandizip 8.3.0.1 reported CRC errors on method 12 files from PowerArchiver and DanCoolZip. Choose ZIP or 7z to protect a new archive with a password.

Fast ZIP uses parallel DEFLATE. The native writer reuses the previous 32 KiB at block boundaries and stores a file if compression would make it larger. For a smaller ZIP, try **Custom → ZIP → Normal**. Protected ZIP uses the AES writer. Large ZIP64 jobs use a streaming writer. Close editors before archiving important work.

The native engine handles up to 16,000 entries and 512 MiB of input or expanded data, including TAR headers. It needs at least 2 GiB of free memory. Balanced samples each 8 MiB frame to choose a Zstandard level. Each frame has its own checksum. Readers must support concatenated frames. For ZIP, full extraction reads the directory once and checks each restored file's length and CRC. Larger jobs, partial selections, downloaded archives with Windows zone information and unsupported layouts use the general engine.

When extracting multiple files from a solid 7z archive, DanCoolZip can decode the data once. It checks each file's size and checksum. Encrypted, split or unsupported archives use the standard reader.

ZIP and 7z support password protection, compression levels and a thread limit of 1 to 64. Auto leaves the choice to the compression engine. The codec, workload and hardware determine how many threads run. Encrypted 7z archives also hide file names.

For ZIP and 7z, enter a whole number under **Split size (MiB)** or use a preset. For example, enter `25` for parts of at most 25 MiB. Copy all the parts together. Open `name.zip.001` or `name.7z.001` to browse, test or extract the set. Use **None** to create a single file.

- The default is numbered parts. Select **WinZip parts (.z01)** for a traditional split ZIP. If the archive fits one part, you get one ordinary ZIP. Allow space for the full archive and the parts while writing.
- **Tools → File parts** splits or joins any file without compression. Keep the generated `.dcz.sha256` checksum beside the parts. Joining verifies it when present. Without it, a missing last part or damaged bytes can go undetected.
- To open a WinZip-style set with `.z01`, `.z02` and `.zip` files, open the final `.zip` or the first `.z01`. The directory of a traditional split ZIP can span several parts. Use numbered parts for ZIP64. Split archives are read-only.
- Use distinct top-level names. DanCoolZip rejects links, conflicting paths and names that Windows cannot store.
- Combining inputs from different locations may temporarily copy unencrypted files into the Windows temp folder. Native compression and testing may finish a call before cancellation takes effect.

## Work with archives

- Press **Ctrl+B** to test, scan, extract or convert several archives. For conversion, choose **Convert to ZIP** or **Convert to 7z** and a destination folder. DanCoolZip numbers duplicate names and keeps existing files. It skips conversion if it would remove encryption. Hover over a result to see its full path.
- **Tools → Extract here (smart)** extracts a single top-level file directly. Existing files stay intact. To use smart mode by default, choose **Tools → Settings**.
- **Tools → Move archive to Recycle Bin** lets you recycle a local archive now or after extracting **all** files. The second command ignores any selection. DanCoolZip asks before moving the original. Choose **No** to keep it. Split sets, read-only views and changed files are excluded.
- **Tools → Extract into existing folder** merges matching folders. Choose **Keep both** to number duplicate names, **Skip** to leave existing files alone, or **Overwrite** to replace matching files. Choose **Ask for each conflict** to decide as you go or apply one answer to the remaining conflicts. Overwrite stops on file and folder type conflicts.
- **Tools → Convert archive** writes a new archive from all files. Conversion uses temporary disk space and can lose format-specific metadata. For an encrypted input, use **Change password or encrypt a copy** after unlocking it.
- Right-click a member of an editable ZIP, 7z, TAR, TGZ, TBZ2, TXZ, TAR.ZST, BH, LZH or LHA to rename it, replace it or edit text. Choose **Edit a working copy** for an external editor. DanCoolZip can open a saved `.txt` copy in Notepad with your permission. When the monitor detects a saved change, choose **Review change** and confirm replacement. DanCoolZip checks the file again before importing it. The working copy stays in your chosen folder.
- Choose **Edit nested archive** for a ZIP, 7z, supported TAR, BH, LZH or LHA inside another editable archive. Close the inner window after editing. DanCoolZip tests the edited archive before saving it back.
- Drag files to Explorer to copy them. To transfer up to 4,096 files totaling at most 16 MiB from memory, hold Ctrl while dragging. This requires a single archive without a Windows download marker. Ordinary drag uses temporary files and preserves download information.
- Under **Tools → Settings**, enable ZIP backups to keep a dated `.bak` beside the original. Optionally send that backup to the Windows Recycle Bin after a successful edit on a fixed drive. The same window controls the default format, threads, color, history and preferences import or export. Preferences exclude passwords.
- Use **Tools → Filename encoding** to reopen ZIP, BH, ACE or standard ALZ filenames with a different code page. **Tools → Archive information** shows details and available comments.
- Double-click a nested archive to open a read-only copy. Drag files to Explorer or copy and paste them before closing the window. These operations and compressed TAR browsing can use temporary disk space.

## Browse, scan and repair

- For encrypted PEA, open the archive and enter its password. If the creator also used a key file, click **Choose optional PEA key file** and select the original file. The key file is used for this open operation only. Use the desktop window for key-file archives.
- For a split PEA archive, keep the six-digit volumes together. Open any part, such as `photos.000002.pea`. DanCoolZip starts at the first part and verifies the checksums that PeaZip recorded.

- Open **BlakHole (.bh)** archives directly. Stored, Deflate and BZip2 entries passed tests on original PowerArchiver archives. Enter a known password for protected entries. Use **Tools → Inspect BH methods** to count each compression method across selected archives without unpacking them. This reads headers only. Use **Test** to check contents. Methods 1 and 3 remain experimental. [See the interoperability results](COMPATIBILITY.md#blakhole-interoperability).
- Keep all parts of a RAR archive together. Open the first volume or a later `.part02.rar` or `.r00` file. DanCoolZip checks that the selected part belongs to the set.
- For Electron ASAR packages, keep the matching `.asar.unpacked` folder beside the archive. Reopen the archive to refresh the files in that folder.
- Original BZip (`BZ0`) and BZip2 (`BZh`) both open with the `.bz` extension.
- Keep split ACE, DAA, GBI and ISZ files together. Open the first file, such as `photos.ace`, `disc.part01.daa` or `disc.isz`. For protected files, enter the known password in the desktop dialog.
- To keep a complete image, open a supported DAA, GBI, ISZ or raw BIN. Choose **Tools → Save disc image as ISO**. DanCoolZip compares the new ISO against the decoded image and keeps the original. **The saved ISO is unencrypted.**
- For a numbered ZPAQ backup, choose **Tools → File parts → Open ZPAQ volumes**. Select all volumes from the same backup, starting with 01 or 001. A missing final update can leave a readable but older backup. Verify the latest files after extraction.
- For a ZPAQ journal, use **Tools → File parts → ZPAQ version history** to open an earlier version. Extract the files you need. F5 reloads that version. The backup stays unchanged. Protected ZPAQ journals require the original password.
- For split ALZ and EGG sets, keep all the parts together and open the .alz or .vol1.egg file. Enter a known password in the desktop dialog for protected files. The unlocked view uses memory and has a 128 MiB limit including the temporary ZIP directory.
- **Browse** opens ZIP, 7z, TAR and RAR archives, among others. RAR is read-only. Search across folders and extract all or selected entries. Add or delete files in single, unencrypted ZIPs. DanCoolZip tests the edited copy before replacement. Editing a single unencrypted 7z, TAR, TGZ, TBZ2, TXZ, TAR.ZST, checksummed BH, LZH or LHA rebuilds the archive after confirmation. This can reset compression settings and metadata. DanCoolZip checks the file contents and keeps the prior archive as a dated backup.
- **Preview** displays text and images without launching the files. **Gallery** shows JPEG, BMP, GIF, PNG, TIFF, PSD and WebP thumbnails. Click a thumbnail to enlarge it. Use the arrow keys to move between images. Previews are limited to 16 MiB per file, 50 megapixels and 65,536 characters of text.
- **Test** checks whether the archive can be read without errors.
- **Scan** sends nonempty file contents in memory to the Windows Antimalware Scan Interface (AMSI). You need a compatible antivirus provider. Large files use 8 MiB chunks. Scan results depend on the provider. A detection stops the scan and disables extraction, previews and editing in the current view.
- In **Tools → Settings**, select **Scan before opening, batch extraction or batch conversion** to scan automatically. This setting starts off. Opening large archives can take longer. If Windows cannot complete the scan, DanCoolZip stops the operation.
- **Tools → Test repair** counts recoverable files and skipped entries without writing files. Choose **No** to stop after the check.
- **Tools → Repair archive** accepts ZIP, ZIPX, split ZIP and BH files even if they fail to open. For a split ZIP, keep all parts together. Select the first `.z01` or `.zip.001` file, or use the final `.zip` of a traditional set. Choose a new ZIP name. DanCoolZip checks sizes and CRC-32 checksums, then tests the recovered ZIP. The original stays unchanged. ZIP recovery supports Store, Shrink, Reduce, Implode, Deflate, Deflate64, BZip2, LZMA, Zstandard and XZ. Shrink, Reduce and Implode need sizes in the local header. Shrink accepts up to 64 MiB each for compressed and uncompressed data. BH recovery stops if a damaged header prevents locating the next record. Protected entries and entries without checksums are skipped. The skipped count covers recognized records only.

## Saved passwords and history

1. To remember a password, choose **Tools → Save this archive’s password**. DanCoolZip tests the archive first. You can also save a password when creating a protected archive.
2. To retrieve one, open **Tools → Saved passwords**, select its label and choose **Show for 15 seconds**. Select **Saved** in an unlock dialog to use it without displaying it.
3. To prepare for a forgotten master password or a new computer, choose **Back up** in Saved passwords. Save the encrypted `.dczkeys` file. DanCoolZip displays its recovery code once. Store the code separately. Anyone with both can read the list. Make a new backup after changing entries.
4. To recover a password, use **Tools → Recover saved passwords**. Choose the backup and enter its code. View one entry, or choose **Restore list** to replace the whole list and set a new master password. DanCoolZip keeps the previous encrypted list in a separate `.bak` file.

Windows protects the local list in `%LOCALAPPDATA%\DanCoolZip\passwords.dat` for your account. You can add a master password. A backup contains the entries saved when you made it. Changing the master password leaves archive passwords unchanged. If you never saved the password, check your password manager, the sender or an unencrypted backup.

To change an archive password, unlock the original and choose **Tools → Change password or encrypt a copy**. Pick a new file name. Choose 7z to hide file names or ZIP for visible names. DanCoolZip checks the contents of the new encrypted copy and keeps the original. If the source contains empty folders or exceeds 256 MiB uncompressed, DanCoolZip asks before writing temporary unencrypted files. A crash can leave these files behind.

Home keeps the last ten archive paths in `%LOCALAPPDATA%\DanCoolZip\recent.json`. Choose **Clear list** to forget them. Entered passwords stay out of history.

## Keyboard shortcuts

| Action | Keys |
| --- | --- |
| Batch operations | Ctrl+B |
| Archive information | Alt+Enter |
| Copy files or copy a path | Ctrl+Shift+C or Ctrl+C |
| Drag files from memory | Ctrl+drag |
| Rename or edit text | F2 or F4 |
| New folder in an editable archive | Ctrl+Shift+N |
| Open or create | Ctrl+O or Ctrl+N |
| Find a file or folder | Ctrl+F |
| Extract selection, or all if nothing is selected | Ctrl+E |
| Test the archive | Ctrl+T |
| Scan with antivirus | Ctrl+Shift+S |
| Toggle preview | Space |
| Image gallery | Ctrl+G |
| Go up one folder or go back | Backspace or Alt+Left |
| Add or delete in an editable archive | Insert or Delete |
| Return home | Ctrl+W |
| List all shortcuts | F1 |

## Run without a window

Use `--cli` for scripts. For `create --preset`, use a name without an extension. DanCoolZip prints the full path it created. In PowerShell, pipe output to `Out-Host` to wait for this Windows desktop executable. Supply an existing destination folder for extraction. For split archives, specify the part size in bytes.

```powershell
$app = ".\DanCoolZip.exe"
& $app --cli create --preset fast share "Field notes" | Out-Host
& $app --cli create --preset balanced backup "Field notes" | Out-Host
& $app --cli create --preset maximum longterm "Field notes" | Out-Host
& $app --cli create --preset smart automatic "Field notes" | Out-Host
& $app --cli create notes.zip "Field notes" | Out-Host
& $app --cli list notes.zip | Out-Host
& $app --cli test notes.zip | Out-Host
& $app --cli scan notes.zip | Out-Host
& $app --cli extract notes.zip . | Out-Host
& $app --cli extract-zpaq . backup001.zpaq backup002.zpaq | Out-Host
& $app --cli zpaq-history backup001.zpaq backup002.zpaq | Out-Host
& $app --cli extract-revision 1 . backup001.zpaq backup002.zpaq | Out-Host
& $app --cli bh-methods first.bh second.bh | Out-Host
& $app --cli create --level normal notes.bh "Field notes" | Out-Host
& $app --cli export-iso disc.isz copy.iso | Out-Host
& $app --cli smart notes.zip . | Out-Host
& $app --cli convert notes.zip notes.tar.gz | Out-Host
& $app --cli split notes.7z 26214400 "Field notes" | Out-Host
& $app --cli span volumes.zip 26214400 "Field notes" | Out-Host
& $app --cli split-file video.mp4 video.part 26214400 | Out-Host
& $app --cli join-file video.part.001 joined.mp4 | Out-Host
& $app --cli merge keep-both notes.zip . | Out-Host
& $app --cli repair-test damaged.zip | Out-Host
& $app --cli repair damaged.zip recovered.zip | Out-Host
```

Use `merge keep-both`, `merge skip` or `merge overwrite`. The last option replaces matching files without a prompt. Use a new name for every other output.

Exit code 0 means success, 1 means failure, 2 means invalid usage and 3 means a blocked scan or skipped recovery records. Use the desktop dialogs for passwords. Use `--batch-test`, `--batch-scan`, `--batch-extract`, `--batch-zip` or `--batch-7z` with archive paths to open the batch window. Review the selection and click **Start**.

## Verify changes

Build the solution first. Run the desktop checks in a Windows desktop session. They use temporary archives, a disposable test password file and an isolated registry key. Window captures go to `artifacts/screens`.

```powershell
dotnet test tests/DanCoolZip.Tests -c Release --no-build
dotnet run --project tests/DanCoolZip.Smoke -c Release --no-build
python tests/native_workflows.py artifacts/DanCoolZip-win-x64/DanCoolZip.exe
dotnet format DanCoolZip.slnx --verify-no-changes --no-restore
```

`src/DanCoolZip.Core` handles archive operations. `src/DanCoolZip` contains the WPF application, Windows integration and original vector artwork.
