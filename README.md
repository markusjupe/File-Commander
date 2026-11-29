# File Commander

A dual-panel file manager for Windows in the style of Total Commander / FreeCommander.
It's built with C# / WinForms on .NET 8 and has no third-party dependencies.

## Build & run

```powershell
cd File-Commander
dotnet build -c Release
.\bin\Release\net8.0-windows\FileCommander.exe            # optional: [leftPath] [rightPath]
```

To get a single self-contained exe:
`dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true`

## Features

| Area | Features |
|---|---|
| Panels | Two panels with tabs (restored on restart), drive buttons with free space, an editable path bar, back/forward history, favorites, recent folders and special folders (Ctrl+D), auto-refresh through FileSystemWatcher, natural sort by any column, quick filter (Ctrl+F), type-ahead search |
| Selection | Insert/Space, Num + / − select by mask (`*.txt;*.log`, `!*.bak` excludes), Num * invert, select same extension |
| Copy / Move | Runs in the background with per-file and total progress, speed and ETA, pause, cancel. Overwrite prompt: overwrite / all / skip / all / older only / rename. Retry / skip / skip-all on errors. Moves on the same drive are instant. Timestamps and attributes are kept |
| Delete | To the Recycle Bin (F8/Del). Permanently (Shift+Del). Removing a junction or symlink never deletes its target. Network and removable drives get a warning because they have no Recycle Bin |
| Compare | **Compare directories** (Shift+F2) colors newer and unique files and selects them so F5 copies them across. **Compare files** shows a side-by-side diff (Myers), with options to ignore whitespace or case, and handles binary files. **Synchronize directories** works recursively, can compare by content, and lets you change the action per file |
| Tools | Find files by name and content (Alt+F7). Multi-Rename with `[N] [E] [C] [P] [YMD] [N1-3]` masks, regex and undo (Ctrl+M). ZIP pack and unpack, with zip-slip protection (Alt+F5 / Alt+F9). MD5/SHA-1/SHA-256/SHA-512 checksums with a verify field. Folder sizes |
| Disk usage (TreeSize) | Ctrl+Shift+S or the **TreeSize** toolbar button. A fast parallel scan of any folder or drive builds a folder tree sorted by size, with % bars, file and folder counts and last change. It also shows a nested treemap (double-click to drill down, right-click to go up), the 200 largest files and statistics by file type. You can open any entry in the file panel, show it in Explorer, or delete it to the Recycle Bin, and the totals update straight away |
| Image hover preview | Rest the mouse on an image (png, jpg, jpeg, gif, bmp, tif, ico, **heic/heif**, webp, avif) in a panel, the Find results or the TreeSize file list. A popup shows the image with its dimensions, size and date. HEIC/WebP/AVIF use the Windows codecs ("HEIF Image Extensions" from the Microsoft Store). Switch it on or off in *View → Image preview on mouse hover* |
| Viewer (F3) | Text with encoding choice, hex dump, images including HEIC/WebP, find text. **Image browsing:** ← → (also Space, PgUp/PgDn, Home/End) moves through all images in the folder. **Del** sends the current image to the Recycle Bin (with a "don't ask again" option for quick sorting), **Shift+Del** deletes permanently. N/P steps through all files |
| Integration | Drag & drop to and from Explorer, clipboard copy/cut/paste that works with Explorer, Open with…, Properties, Explorer / cmd / PowerShell / Windows Terminal opened in the current folder, a command line at the bottom |

**Look & feel:** Fluent icons (Segoe Fluent Icons / MDL2 Assets) on the toolbar, F-key bar and menus.
**Dark / light mode** follows Windows on first start. Switch it with the toolbar button, *View → Dark mode* or **Ctrl+Shift+D**.
**About** (toolbar, top right) shows the version and author. Both come from `FileCommander.csproj` (`<Version>`, `<Company>`).

Press **F1** in the app for the full list of keyboard shortcuts.

**Language and font size:** *Options → Language and font size…* sets the UI language (**English** or **Deutsch**; the language change takes effect after a restart; the default follows Windows) and the UI font size (8–12 pt, with a live preview). The font size also applies to the text in the viewer, diff and checksum windows.
**Archives and encryption:** *File → Pack to TAR… / Pack to TAR.GZ… / Unpack TAR / TGZ…* create and extract `.tar`, `.tar.gz` and `.tgz` files (links are not extracted). *File → Encrypt…* writes `name.enc` with AES-256 and an HMAC-SHA256 check; the password is asked for twice. *File → Decrypt…* restores the file. Without the password a file cannot be recovered.
**Remote storage (SFTP / SCP):** *Commands → Remote connection (SFTP / SCP)…* opens a WinSCP-style window to browse a server, download the selected items to the panel folder, upload the selected local files to the shown remote folder, and create, rename or delete remote items. It uses the OpenSSH client that ships with Windows (`sftp.exe`, `scp.exe`), so no extra software is installed. Only key-file or ssh-agent logins work (no password prompt), and the last connection is remembered.
**Command search:** **Ctrl+Shift+P** (*Commands → Search commands…*) lists every menu command. Type part of its name and press Enter to run it.

Translations are kept in `Loc.cs` (lookup) and `LocStrings.cs` (German text, keyed by the English string). To add or change a translation, edit the German value for that English key.

Settings are saved in `%APPDATA%\FileCommander\settings.json`: tabs, favorites, window position, hidden-files setting and editor.
