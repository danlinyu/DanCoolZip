# DanCoolZip

DanCoolZip is an ad-free archive manager for Windows x64. Drop an archive on the window to browse it. Drop files or folders to start a new archive.

## Get started

Build the app with the .NET 10 SDK on Windows. Run these commands in PowerShell from the repository root.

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
3. Choose **Compress** for a single file or folder. For multiple items, select them together and choose **Send to → DanCoolZip**.

On an archive, the menu also offers **Open**, **Extract**, **Test** and **Scan**. ZIP files have a **Repair** command. Explorer extraction creates a new folder beside the archive. DanCoolZip preserves nested paths and numbers the folder if its name already exists.

Registration applies only to your Windows account. To open a format by double-clicking, choose **Tools → Choose default apps** and select its extension in Windows Settings. To remove the commands, choose **Tools → Remove Explorer integration** before moving or deleting the app. The executable also accepts `--register` and `--unregister`.

## Create and split archives

Choose ZIP, 7z or TAR. ZIP and 7z support password protection, compression levels and a thread limit of 1 to 64. Auto leaves the choice to the compression engine. The codec, workload and hardware determine how many threads run. Encrypted 7z archives also hide file names.

For ZIP and 7z, enter a whole number under **Split size (MiB)** or use a preset. For example, enter `25` for parts of at most 25 MiB. Copy all the parts together. Open `name.zip.001` or `name.7z.001` to browse, test or extract the set. Use **None** to create a single file.

- Creation uses 7-Zip-style numbered volumes. Allow space for the full archive and the parts while writing.
- To open a WinZip-style set with `.z01`, `.z02` and `.zip` files, open the final `.zip` or the first `.z01`. Split archives are read-only.
- Use distinct top-level names. DanCoolZip rejects links, conflicting paths and names that Windows cannot store.
- Combining inputs from different locations may temporarily copy unencrypted files into the Windows temp folder. Native compression and testing may finish a call before cancellation takes effect.

## Browse, scan and repair

- **Browse** opens ZIP, 7z, TAR and RAR archives, among others. RAR is read-only. Search across folders and extract all or selected entries. Add or delete files in single, unencrypted ZIPs. DanCoolZip tests the edited copy before replacing the original.
- **Preview** displays text and images without launching the files. **Gallery** shows JPEG, BMP, GIF, PNG, TIFF, PSD and WebP thumbnails. Click a thumbnail to enlarge it. Use the arrow keys to move between images. Previews are limited to 16 MiB per file, 50 megapixels and 65,536 characters of text.
- **Test** checks whether the archive can be read without errors.
- **Scan** sends nonempty file contents in memory to the Windows Antimalware Scan Interface (AMSI). You need a compatible antivirus provider. Large files use 8 MiB chunks. Scan results depend on the provider. A detection stops the scan and disables extraction, previews and editing in the current view.
- **Tools → Repair ZIP** works even if the archive will not open. Pick the damaged file and a new output name. DanCoolZip rebuilds the index from local records and verifies recovered files by size and CRC-32 checksum. It tests the new ZIP before saving it. The original stays unchanged. Recovery covers unencrypted Stored and Deflate entries with intact data and readable metadata. Lost bytes cannot be reconstructed. The skipped count covers recognized entries only.

## Saved passwords and history

Use **Tools → Saved passwords** to add, edit, reorder or remove labeled passwords. Select **Saved** in a creation or unlock dialog to use one. DanCoolZip uses Windows account encryption for the labels and passwords in `%LOCALAPPDATA%\DanCoolZip\passwords.dat`. You can add a master password. Keep a separate backup of your passwords. Losing access to the Windows account or master password can lock you out of this list.

Home keeps the last ten archive paths in `%LOCALAPPDATA%\DanCoolZip\recent.json`. Choose **Clear list** to forget them. Entered passwords stay out of history.

## Keyboard shortcuts

| Action | Keys |
| --- | --- |
| Open or create | Ctrl+O or Ctrl+N |
| Find a file or folder | Ctrl+F |
| Extract selection, or all if nothing is selected | Ctrl+E |
| Test the archive | Ctrl+T |
| Scan with antivirus | Ctrl+Shift+S |
| Toggle preview | Space |
| Image gallery | Ctrl+G |
| Go up one folder or go back | Backspace or Alt+Left |
| Add or delete in a ZIP | Insert or Delete |
| Return home | Ctrl+W |
| List all shortcuts | F1 |

## Verify changes

Build the solution first. Run the desktop checks in a Windows desktop session. They use temporary archives, a disposable test password file and an isolated registry key. Window captures go to `artifacts/screens`.

```powershell
dotnet test tests/DanCoolZip.Tests -c Release --no-build
dotnet run --project tests/DanCoolZip.Smoke -c Release --no-build
dotnet format DanCoolZip.slnx --verify-no-changes --no-restore
```

`src/DanCoolZip.Core` handles archive operations. `src/DanCoolZip` contains the WPF application, Windows integration and original vector artwork.
