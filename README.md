# File Commander

A dual-panel file manager for Windows in the style of Total Commander / FreeCommander.
It is built with C# / WinForms on .NET 8 and has no third-party dependencies.

![File Commander in light mode](docs/screenshots/main-light.png)

![File Commander in dark mode](docs/screenshots/main-dark.png)

## Build and run

Requirements: Windows 10/11 and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
cd File-Commander
dotnet build -c Release
.\bin\Release\net8.0-windows\File-Commander.exe            # optional: [leftPath] [rightPath]
```

Single self-contained exe:

```powershell
dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true
```

## Features

| Area | Features |
|---|---|
| Panels | Two panels with tabs (restored on restart), drive buttons with free space, an editable path bar, back/forward history, favorites, recent folders and special folders (Ctrl+D). Auto-refresh through FileSystemWatcher, natural sort by any column, quick filter (Ctrl+F), type-ahead search. Optional tile view with image previews |
| Selection | Insert / Space, Num + / − select by mask (`*.txt;*.log`, `!*.bak` excludes), Num * invert, select same extension |
| Copy / Move | Runs in the background with per-file and total progress, speed and ETA, pause and cancel. Overwrite prompt: overwrite / all / skip / all / older only / rename. Retry / skip / skip-all on errors. Moves on the same drive are instant. Timestamps and attributes are kept |
| Delete | To the Recycle Bin (F8 / Del), or permanently (Shift+Del). Removing a junction or symlink never deletes its target. Network and removable drives get a warning because they have no Recycle Bin |
| Compare | **Compare directories** (Shift+F2) colors newer, unique and size-different files and selects them so F5 copies them across. **Compare files** shows a side-by-side diff (Myers) with options to ignore whitespace or case, and handles binary files. **Synchronize directories** works recursively, can compare by content, and lets you change the action per file |
| Search | Find files by name and content (Alt+F7) |
| Rename | Multi-Rename with `[N] [E] [C] [P] [YMD] [N1-3]` masks, regex and undo (Ctrl+M) |
| Archives | ZIP pack and unpack (Alt+F5 / Alt+F9). TAR, TAR.GZ and TGZ pack and unpack. Unpacking blocks entries that would leave the target folder (zip-slip protection). Links are not extracted |
| Checksums | MD5, SHA-1, SHA-256 and SHA-512, with a verify field |
| Encryption | *File → Encrypt…* writes `name.enc` with AES-256 and an HMAC-SHA256 check. The password is asked for twice. *File → Decrypt…* restores the file. Without the password a file cannot be recovered |
| Disk usage (TreeSize) | Ctrl+Shift+S or the **TreeSize** toolbar button. A fast parallel scan of any folder or drive builds a folder tree sorted by size, with % bars, file and folder counts and last change. It also shows a nested treemap (double-click to drill down, right-click to go up), the 200 largest files and statistics by file type. You can open an entry in the file panel, show it in Explorer, or delete it to the Recycle Bin. Works on remote folders too |
| Image hover preview | Rest the mouse on an image (png, jpg, jpeg, gif, bmp, tif, ico, heic/heif, webp, avif) in a panel, the Find results or the TreeSize file list. A popup shows the image with its dimensions, size and date. HEIC, WebP and AVIF use the Windows codecs ("HEIF Image Extensions" from the Microsoft Store). Switch it in *View → Image preview on mouse hover* |
| Viewer (F3) | Text with encoding choice, hex dump, images including HEIC/WebP, find text. **Image browsing:** ← → (also Space, PgUp/PgDn, Home/End) moves through all images in the folder. **Del** sends the current image to the Recycle Bin (with a "don't ask again" option for quick sorting), **Shift+Del** deletes permanently. N / P steps through all files |
| Remote (SFTP / SCP) | See below |
| Integration | Drag & drop to and from Explorer, clipboard copy / cut / paste that works with Explorer, Open with…, Properties, Explorer / cmd / PowerShell / Windows Terminal opened in the current folder, a command line at the bottom |
| Commands | **Ctrl+Shift+P** (*Commands → Search commands…*) lists every menu command. Type part of its name and press Enter to run it |

**Look and feel:** Fluent icons (Segoe Fluent Icons / MDL2 Assets) on the toolbar, F-key bar and menus.
**Dark / light mode** follows Windows on first start. Switch it with the toolbar button, *View → Dark mode* or **Ctrl+Shift+D**.
**Language and font size:** *Options → Language and font size…* sets the UI language (**English** or **Deutsch**; the change takes effect after a restart; the default follows Windows) and the UI font size (8–12 pt, with a live preview). The font size also applies to the viewer, diff and checksum windows.
**About** (*Help → About File Commander*) shows the version, which comes from `<Version>` in `FileCommander.csproj`.

Press **F1** in the app for the full list of keyboard shortcuts.

## Remote storage (SFTP / SCP)

*Remote → Connect (SFTP / SCP)…* opens a window to browse a server, download the selected items to the panel folder, upload the selected local files to the shown remote folder, and create, rename or delete remote items. *Remote → Disconnect remote panel* returns the panel to local folders.

- Uses the OpenSSH client that ships with Windows (`ssh`, `sftp`, `scp`), so no extra software is installed.
- Logins: key file, ssh-agent, or password. A password is asked for on each connection, is kept in memory only while connected, and is never written to the settings file.
- **Host keys are checked strictly.** An unknown host is refused until it has been connected once with `ssh`, so there are no silent exceptions.
- The last connection (host, port, user, key file, start folder) is remembered. The password is not.

## Settings and translations

Settings are saved in `%APPDATA%\File-Commander\settings.json`: tabs, favorites, window position, hidden-files setting, tile view, theme, language, font size and editor. *Options → Export settings…* and *Import settings…* copy them to and from a file. A settings file from the older `FileCommander` folder is copied once on first start.

Translations are kept in `Loc.cs` (lookup) and `LocStrings.cs` (German text, keyed by the English string). To add or change a translation, edit the German value for that English key.

## Known limitations

- Files extracted from archives do not yet get the Mark-of-the-Web (`Zone.Identifier`) mark.
- Remote access supports SFTP and SCP only. FTP, FTPS, SMB and cloud storage are not supported.
- Windows only.

## Project layout

| File | Purpose |
|---|---|
| `MainForm.cs` | Main window, menus, toolbar, commands |
| `FilePanel.cs` | File panel: listing, tabs, selection, drag & drop |
| `FileOperation.cs` | Background copy / move / delete / archive / encrypt jobs |
| `RemoteClient.cs`, `RemoteForm.cs`, `RemoteScan.cs` | SFTP / SCP through the OpenSSH client |
| `TreeSizeForm.cs`, `SyncForm.cs`, `FileCompareForm.cs`, `MultiRenameForm.cs` | Disk usage, synchronize, compare, multi-rename |
| `ViewerForm.cs`, `ImagePreview.cs` | Viewer (F3) and image hover preview |
| `Theme.cs`, `Loc.cs`, `LocStrings.cs` | Dark / light theme, translations |
| `Dialogs.cs` | Settings model and smaller dialogs |

## License

File Commander is freeware. It is free to use. No open-source license is granted: the source code is not licensed for redistribution or modification.
