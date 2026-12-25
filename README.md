# DanCoolZip

DanCoolZip is an ad-free archive manager for Windows x64. Drop an archive on the window to browse it. Drop files or folders on Home to create an archive. Drop them on an editable ZIP, 7z or TAR to add them. Hold Ctrl to start a new archive instead.

See the [format and workflow comparison](COMPATIBILITY.md) before switching your default archive app.

## Get started

Use the .NET 10 SDK on Windows x64. For all readers, build the three optional helpers before building the app. They require Python 3 and Visual Studio C++ x64 build tools. ACE and EGG also require the stable Windows MSVC Rust toolchain.

The scripts check pinned [ZPAQ](https://mattmahoney.net/dc/zpaq.html) and [unarc-rs](https://crates.io/crates/unarc-rs/0.8.1) downloads. The ACE build compiles only the three compression modules and rejects unsupported filters. The EGG build uses Cargo.lock for [unegg](https://docs.rs/unegg/0.3.0/) and [unalz](https://docs.rs/unalz/0.3.0/). The helpers and their license files accompany the application.

```powershell
python src/DanCoolZip.Zpaq/build.py
python src/DanCoolZip.Ace/build.py
python src/DanCoolZip.Egg/build.py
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

## Use File Explorer

1. Keep the app in a permanent folder. Choose **Tools → Enable Explorer integration**.
2. Right-click a file or folder and choose **DanCoolZip**. On Windows 11, use **Show more options** or press **Shift+F10**.
3. Choose **Create ZIP here** or **Create 7z here** for one-click compression. Choose **Compress with DanCoolZip** to customize the archive. For multiple items, select them together and choose **Send to → DanCoolZip**.

On an archive, the menu also offers **Open**, **Extract**, **Extract here (smart)**, **Test** and **Scan**. ZIP and ZIPX files have a **Repair** command. Choose **Split file** on a file or **Join parts** on the first .001 part. Explorer extraction creates a new folder beside the archive. DanCoolZip preserves nested paths and numbers the folder if its name already exists.

Registration applies only to your Windows account. To open a format by double-clicking, choose **Tools → Choose default apps** and select its extension in Windows Settings. To remove the commands, choose **Tools → Remove Explorer integration** before moving or deleting the app. The executable also accepts `--register` and `--unregister`.

## Create and split archives

Choose ZIP, 7z, ZIPX, self-extracting EXE, TAR, TGZ, TBZ2, TXZ, LZH, ISO, GZ, XZ or BZ2. The last three take a single file. Select **Solid compression** for 7z or EXE to compress files together. Clear it for independent access.

Fast ZIP with automatic threads and no password samples the first 64 KiB of each file of at least 256 KiB. It stores the file if the sample does not shrink. This mode can read files that another program shares for reading. Close editors before archiving important work.

ZIP and 7z support password protection, compression levels and a thread limit of 1 to 64. Auto leaves the choice to the compression engine. The codec, workload and hardware determine how many threads run. Encrypted 7z archives also hide file names.

For ZIP and 7z, enter a whole number under **Split size (MiB)** or use a preset. For example, enter `25` for parts of at most 25 MiB. Copy all the parts together. Open `name.zip.001` or `name.7z.001` to browse, test or extract the set. Use **None** to create a single file.

- The default is numbered parts. Select **WinZip parts (.z01)** for a traditional split ZIP. If the archive fits one part, you get one ordinary ZIP. Allow space for the full archive and the parts while writing.
- **Tools → File parts** splits or joins any file without compression. Keep the generated `.dcz.sha256` checksum beside the parts. Joining verifies it when present. Without it, a missing last part or damaged bytes can go undetected.
- To open a WinZip-style set with `.z01`, `.z02` and `.zip` files, open the final `.zip` or the first `.z01`. Split archives are read-only.
- Use distinct top-level names. DanCoolZip rejects links, conflicting paths and names that Windows cannot store.
- Combining inputs from different locations may temporarily copy unencrypted files into the Windows temp folder. Native compression and testing may finish a call before cancellation takes effect.

## Work with archives

- **Batch operations** tests, scans or extracts multiple archives. Drag files into the list. Hover over a filename or result for the full path.
- **Tools → Extract here (smart)** extracts a single top-level file directly. Existing files stay intact. To use smart mode by default, choose **Tools → Settings**.
- **Tools → Extract into existing folder** merges matching folders. Choose **Keep both** to number duplicate names, **Skip** to leave existing files alone, or **Overwrite** to replace matching files. Overwrite stops on file and folder type conflicts.
- **Tools → Convert archive** writes a new archive from all files. Conversion uses temporary disk space and can lose format-specific metadata. Encrypted inputs require manual extraction and a new protected archive.
- Right-click a ZIP member to rename it, replace it, edit text or save a working copy for an external editor. After saving, confirm replacement in DanCoolZip. The working copy stays in your chosen folder. For a ZIP inside another editable ZIP, choose **Edit nested ZIP**. Close the child window after editing. DanCoolZip tests the edited archive before saving it back.
- Under **Tools → Settings**, enable ZIP backups to keep a dated `.bak` beside the original. Optionally send that backup to the Windows Recycle Bin after a successful edit on a fixed drive. The same window controls the default format, threads, color, history and preferences import or export. Preferences exclude passwords.
- Use **Tools → Filename encoding** to reopen ZIP, BH or standard ALZ filenames with a different code page. **Tools → Archive information** shows details and available comments.
- Double-click a nested archive to open a read-only copy. Drag files to Explorer or copy and paste them before closing the window. These operations and compressed TAR browsing can use temporary disk space.

## Browse, scan and repair

- **BlakHole (.bh)** support is experimental. Open stored and raw Deflate entries. Choose **Tools → Convert archive** to save an ordinary ZIP. Keep the original until you have checked the result.
- For split ALZ and EGG sets, keep all the parts together and open the .alz or .vol1.egg file. Enter a known password in the desktop dialog for protected files. The unlocked view uses memory and has a 128 MiB limit including the temporary ZIP directory.
- **Browse** opens ZIP, 7z, TAR and RAR archives, among others. RAR is read-only. Search across folders and extract all or selected entries. Add or delete files in single, unencrypted ZIPs. DanCoolZip tests the edited copy before replacement. Editing a single unencrypted .7z or .tar rebuilds the archive after confirmation. This can reset compression settings and metadata. DanCoolZip checks the file contents and keeps the prior archive as a dated backup.
- **Preview** displays text and images without launching the files. **Gallery** shows JPEG, BMP, GIF, PNG, TIFF, PSD and WebP thumbnails. Click a thumbnail to enlarge it. Use the arrow keys to move between images. Previews are limited to 16 MiB per file, 50 megapixels and 65,536 characters of text.
- **Test** checks whether the archive can be read without errors.
- **Scan** sends nonempty file contents in memory to the Windows Antimalware Scan Interface (AMSI). You need a compatible antivirus provider. Large files use 8 MiB chunks. Scan results depend on the provider. A detection stops the scan and disables extraction, previews and editing in the current view.
- **Tools → Repair ZIP** works even if the archive will not open. Pick the damaged file and a new output name. DanCoolZip rebuilds the index from local records and verifies recovered files by size and CRC-32 checksum. It tests the new ZIP before saving it. The original stays unchanged. Recovery covers unencrypted Stored, Deflate, BZip2, Zstandard and XZ entries with intact data and readable metadata. Lost bytes cannot be reconstructed. The skipped count covers recognized entries only.

## Saved passwords and history

Use **Tools → Saved passwords** to add, edit, reorder or remove labeled passwords. Select **Saved** in a creation or unlock dialog to use one. DanCoolZip uses Windows account encryption for the labels and passwords in `%LOCALAPPDATA%\DanCoolZip\passwords.dat`. You can add a master password. Keep a separate backup of your passwords. Losing access to the Windows account or master password can lock you out of this list.

Home keeps the last ten archive paths in `%LOCALAPPDATA%\DanCoolZip\recent.json`. Choose **Clear list** to forget them. Entered passwords stay out of history.

## Keyboard shortcuts

| Action | Keys |
| --- | --- |
| Batch operations | Ctrl+B |
| Archive information | Alt+Enter |
| Copy files or copy a path | Ctrl+Shift+C or Ctrl+C |
| Rename or edit text | F2 or F4 |
| New folder in ZIP | Ctrl+Shift+N |
| Open or create | Ctrl+O or Ctrl+N |
| Find a file or folder | Ctrl+F |
| Extract selection, or all if nothing is selected | Ctrl+E |
| Test the archive | Ctrl+T |
| Scan with antivirus | Ctrl+Shift+S |
| Toggle preview | Space |
| Image gallery | Ctrl+G |
| Go up one folder or go back | Backspace or Alt+Left |
| Add or delete in a ZIP, 7z or TAR | Insert or Delete |
| Return home | Ctrl+W |
| List all shortcuts | F1 |

## Run without a window

Use `--cli` for scripts. In PowerShell, pipe output to `Out-Host` to wait for this Windows desktop executable. Supply an existing destination folder for extraction. For split archives, specify the part size in bytes.

```powershell
$app = ".\DanCoolZip.exe"
& $app --cli create notes.zip "Field notes" | Out-Host
& $app --cli list notes.zip | Out-Host
& $app --cli test notes.zip | Out-Host
& $app --cli scan notes.zip | Out-Host
& $app --cli extract notes.zip . | Out-Host
& $app --cli smart notes.zip . | Out-Host
& $app --cli convert notes.zip notes.tar.gz | Out-Host
& $app --cli split notes.7z 26214400 "Field notes" | Out-Host
& $app --cli span volumes.zip 26214400 "Field notes" | Out-Host
& $app --cli split-file video.mp4 video.part 26214400 | Out-Host
& $app --cli join-file video.part.001 joined.mp4 | Out-Host
& $app --cli merge keep-both notes.zip . | Out-Host
& $app --cli repair damaged.zip recovered.zip | Out-Host
```

Use `merge keep-both`, `merge skip` or `merge overwrite`. The last option replaces matching files without a prompt. Use a new name for every other output.

Exit code 0 means success, 1 means failure, 2 means invalid usage and 3 means a blocked scan or skipped recovery records. Use the desktop dialogs for passwords. The commands `--batch-test`, `--batch-scan` and `--batch-extract` open a batch window with the supplied paths.

## Verify changes

Build the solution first. Run the desktop checks in a Windows desktop session. They use temporary archives, a disposable test password file and an isolated registry key. Window captures go to `artifacts/screens`.

```powershell
dotnet test tests/DanCoolZip.Tests -c Release --no-build
dotnet run --project tests/DanCoolZip.Smoke -c Release --no-build
dotnet format DanCoolZip.slnx --verify-no-changes --no-restore
```

`src/DanCoolZip.Core` handles archive operations. `src/DanCoolZip` contains the WPF application, Windows integration and original vector artwork.
