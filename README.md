# DanCoolZip

DanCoolZip is a Windows x64 desktop archive manager. Drop an archive on the window to browse it. Drop files or folders to start a new archive.

## What you can do

- Create ZIP, 7z and TAR archives. Pick a compression level for ZIP or 7z.
- Protect ZIP or 7z contents with a password. Encrypted 7z archives also hide file names.
- Open and test ZIP, 7z, TAR and RAR files. RAR support is read-only.
- Search across folders. Press Space to preview text or images without launching the file.
- Extract everything or just the selected files and folders. Each extraction creates a fresh folder and preserves nested paths. If the folder already exists, DanCoolZip adds a number to the new name.
- Add files to the current folder of an unencrypted ZIP or delete selected entries. DanCoolZip tests the edited copy before replacing the original.

## Run from source

Use Windows x64 and the .NET 10 SDK. Run these commands from the repository root in PowerShell.

```powershell
dotnet build DanCoolZip.slnx -c Release
dotnet run --project src/DanCoolZip -c Release --no-build
```

The first build restores [SharpSevenZip](https://www.nuget.org/packages/SharpSevenZip/2.0.137) and its native [7-Zip](https://www.7-zip.org/) library. The app runs locally. It does not require a separate archiver installation.

## Make a portable build

```powershell
dotnet publish src/DanCoolZip/DanCoolZip.csproj -r win-x64 --self-contained true -c Release -p:DebugType=None -p:DebugSymbols=false -o artifacts/DanCoolZip-win-x64
```

Open `artifacts/DanCoolZip-win-x64/DanCoolZip.exe`. Keep the whole folder together, including `x64/7z.dll` and the third-party notices in `licenses`. The app does not change Explorer menus or file associations.

## Keyboard shortcuts

| Action | Keys |
| --- | --- |
| Open or create | Ctrl+O or Ctrl+N |
| Find a file or folder | Ctrl+F |
| Extract selection, or all if nothing is selected | Ctrl+E |
| Test the archive | Ctrl+T |
| Toggle preview | Space |
| Go up one folder or go back | Backspace or Alt+Left |
| Add or delete in a ZIP | Insert or Delete |
| Return home | Ctrl+W |
| List all shortcuts | F1 |

## Current limits

- Preview supports common text files and PNG, JPEG, BMP and GIF images up to 16 MiB. Text previews show up to 65,536 characters.
- Use distinct top-level names for inputs. Links, conflicting paths and names that Windows cannot store are rejected.
- Combining inputs from different locations can temporarily copy unencrypted source files into the Windows temp folder. Allow enough free disk space. Native compression and testing can finish their current call before cancellation takes effect.
- Home keeps the last ten archive paths in `%LOCALAPPDATA%\DanCoolZip\recent.json`. Choose **Clear list** to forget them. Passwords are never saved to that list.
- This version does not offer multipart creation, archive repair, or Explorer integration.

## Verify changes

Build the solution first. Run the desktop checks in a Windows desktop session. They create temporary fixtures and save window captures under `artifacts/screens`.

```powershell
dotnet test tests/DanCoolZip.Tests -c Release --no-build
dotnet run --project tests/DanCoolZip.Smoke -c Release --no-build
dotnet format DanCoolZip.slnx --verify-no-changes --no-restore
```

`src/DanCoolZip.Core` handles archive operations. `src/DanCoolZip` contains the WPF application and its original vector artwork.
