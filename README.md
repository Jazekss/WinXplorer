# WinXplorer

A fast, free, fully customizable file manager for Windows 10 and 11. It looks like the built-in File Explorer, follows your Windows light/dark theme and accent color, and adds what Explorer is missing.

☕ WinXplorer is free. If it helps you: https://buymeacoffee.com/jazeknom

## Install

Download `WinXplorer-Setup-<version>.exe` from [Releases](../../releases) and run it. It installs to
`Program Files\JKapps\WinXplorer` (asks for admin rights; you can choose "only for me" instead), includes .NET,
and can be removed in Settings › Apps like any other program. Your settings stay in `%LOCALAPPDATA%\JKapps\WinXplorer`.

The installer isn't code-signed yet, so Windows SmartScreen may say "Windows protected your PC" –
click *More info › Run anyway*.

**Use WinXplorer instead of File Explorer** (optional): Settings › General › *WinXplorer opens folders*.
Double-click on folders and drives, folder links and Win+E then open WinXplorer; while it runs, folders that other
programs open straight in Explorer (torrent clients, a browser's *Show in folder*) move over too. The desktop, taskbar,
Control Panel and Recycle Bin stay with Windows. Switch it off – or uninstall – and Windows Explorer is the default again.

## What's new in 0.2

- **0.2.12: big folders without freezing** – a folder with thousands of files opens as icons at once (10,000 files froze the window for almost 9 seconds), and many files appearing in an open folder no longer stop it for seconds. Icons grouped by date stand side by side under each heading, not in one long column, and a grouped view stays at the file you were looking at
- **0.2.11: phones that always open** – a phone is read by a small helper process, so its folders show also after *File transfer* is switched on or the cable is plugged in again, and by themselves, without Refresh; big photo folders fill in while they load. A locked phone says what to do
- **0.2.11: missing Microsoft packages** – a picture or video Windows can't show names the package it needs, with a button to its Microsoft Store page (side panel, viewer, picture & video view, full screen)
- **0.2.11: updates in the background** – the new version downloads while you work, then WinXplorer only restarts with its windows and tabs (now, or when you close it). Uninstalling removes the settings, search index and registry entries too
- **0.2.10: Office files without Office** – the details panel shows what is in Word, Excel and PowerPoint files, also the old .doc / .xls / .ppt, OpenDocument and RTF (text, tables and slides in a simplified layout); before it showed only their icon. Programs can be added to the Start menu's app list from the right-click menu
- **0.2.9: menu templates** – the menu builder fills every menu with one click, with the programs found on your PC (Photoshop, VLC, Notepad++…); pictures and texts can be sent straight to AniSprite and Note+. Copying, renaming and deleting in Program Files and other protected folders asks for permission once instead of twice; drive bars turn orange, then red as a drive fills up
- **0.2.8: archive passwords done right** – a wrong password is said in the password window and can be typed again (no more broken files or "size does not match" errors), the password is asked for every action with a "don't ask again while the archive is open" box, an eye shows what you type, and the menu says *Extract to folder "name"*
- **0.2.7: project logos on tabs** – inside a project of a projects view (also deep in its subfolders, e.g. BUILDS) the tab shows the project's logo; folders with their own icon pass it on to their subfolders too
- **0.2.6: fixes** – after an update every window that was open comes back (not only one), starting an installer no longer freezes the folder, files dragged out of an archive and let go where they came from are not extracted, password-protected archives ask for the password, Properties of several files works on external drives too
- **0.2.5: update notice** – a newer version is announced once, then only a softly pulsing download button stays in the toolbar (download and install, or open the page; Settings › About: check now / switch off)
- **0.2.5: *Show in folder* from a browser** opens the folder in WinXplorer and selects the file
- **0.2.5: video** – remembers where a video was left off (only after it really played a while) and offers to go on; watched videos get a tick; full screen for pictures and video, volume control
- **0.2.5: folder views** – *Pictures & video*: files and folders in the side list (list / small / larger thumbnails), names on hover, full screen with the others along the bottom; *Documents*: Word, Excel and PowerPoint shown readable without Office, details behind an "i" button; *Games*: glow that follows the icon's shape, names on/off, own names and icons; every view can hide the navigation pane
- **0.2.5:** group by date with large icons too, phone storage (internal / SD card) lists its files, double-click selects a word and triple-click all in rename
- **0.2.4: phones and cameras** – a connected phone shows under This PC; browse it and copy, move, drag, delete or rename files to and from it
- **0.2.4: more folder views** – *Pictures & video* (one big picture, thumbnails, arrows / side zones, Space plays video), *Documents* (tree + preview, hover preview) and *Games* (shortcut tiles that glow in the icon's colour)
- **Folder views (`view.wxv`)** – turn a folder into a page of project cards with logos, categories, stats, "Done" marks and an *Open in browser* button, or into a picture gallery
- **Context menu builder** – every menu side by side, drag commands, apps and Windows items in; copy / paste a whole menu to another one
- **Own folder / file picker** with your sidebar, back / forward (also the mouse buttons), icon sizes with picture thumbnails
- **Asks Windows for permission** instead of "Access denied" – rename or create files in protected places such as a drive's root
- **Rename drives** with F2, clear messages when something can't be renamed
- **Address bar shortcuts**: `AppData`, `ProgramData`, `Temp`, your user name…
- Recommended apps for pictures, video and music in the menu, settings no longer revert when several windows are open

## Features

- **Tabs** (Ctrl+T / Ctrl+W / Ctrl+Tab, middle-click to close) – restored on start; drag to reorder, drag out of the window to open it in a new window; tabs shrink when many are open and the strip scrolls with the mouse wheel
- **Settings tab** (Ctrl+, or ⋯ › Settings): language, theme, 6 accent colors (or the Windows accent), startup and view options
- **Per-folder views**: every folder remembers its layout, icon size, column widths, sort order and grouping (View › *Use this view for all folders* makes it the default); **group by date** (Today, Yesterday, Earlier this week…) in the Sort menu
- **Space on a folder** shows what's inside without opening it; optional **preview on hover** (rest the mouse on a file or folder for a second; video/audio can play at once)
- **Frequent folders** block in the sidebar (optional), **folder sizes** in the size column (optional), empty disc drives and card readers are hidden
- **Your own context-menu commands** (e.g. `code "%1"`), also as icons in the quick row
- **HEIC / HEIF (iPhone, Samsung photos) and AVIF open on any PC** – decoded with the built-in libheif, no Microsoft codec needed; for WebP / camera RAW without Microsoft's free codecs the preview links straight to the right Store page
- Third-party components and their licenses: [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)
- **Quick row in the context menu**: up to 8 icons on the first line (cut, copy, rename, delete, *new .php file*…) – 5 large, 6 medium or 8 small, sized by how many you place
- **Customizable keyboard shortcuts**: Settings › Shortcuts & help – click a key, press a new combination; clashes are shown, reset per shortcut or all
- **Address bar commands**: type `cmd`, `ps`, `terminal` (or `code .`, `git …`, any program on PATH) to run it in the current folder
- **Context menu builder** (Settings › Context menu): every menu side by side – files, folders, images, video, audio, documents, archives, programs, the Ctrl menu and the folder background. Drag commands, your apps and Windows items (7-Zip, WinRAR, Send to…) in; onto the top row they become icons. Only the menus you build change, the rest keep the chosen style: WinXplorer's short menu – still editable in Settings per kind, for the Ctrl menu and the folder background, with the apps Windows recommends for pictures, video and music added automatically – or the full classic Windows menu; *Properties* and *Windows menu…* always close a built menu. Shift+right-click always opens the full Windows menu. Compress to / extract ZIP built in
- **Folder views (`view.wxv`)**: turn a folder into a page – your projects as cards with their logos (logo.png, favicon, icon… found by themselves), grouped by category, with numbers on top (projects, done / in progress, newest, oldest), created date and age, "Done" marks and an *Open in browser* button for web projects (`http://localhost/{rel}/`, e.g. for XAMPP) – or a gallery of pictures. Right-click › New › *Folder view*, WinXplorer suggests a layout, adjust it in the built-in settings. Settings are plain JSON in `view.wxv`, added pictures in the hidden `.wxv` folder next to it; the icon at the top opens the plain folder. How-to: Settings › Shortcuts & help
- **Own folder / file picker**: adding sidebar folders and apps, *Copy to… / Move to…* and *Browse…* use WinXplorer's own picker with your sidebar (pinned and frequent folders, drives); back / forward with the mouse buttons, list or icons with picture thumbnails (Ctrl+wheel)
- **Protected places**: renaming or creating files where Windows needs permission (e.g. a drive's root) asks for it through Windows' own prompt instead of failing with "Access denied"; drives are renamed with F2
- **Address bar shortcuts**: type a bare `AppData`, `ProgramData`, `LocalLow`, `Program Files`, `Temp`, `Users` or your user name
- **Submenus** of your own in the context menu (e.g. *Antivirus*, *Tools*), own menus per file kind, a second menu on Ctrl+right-click; commands such as *Run as administrator*, *Open shortcut target location*, *Copy to… / Move to…*, *Copy name*, *Open in Explorer*
- **Own commands** ("Open with *app*"): pick an installed app or browse for any .exe and name it – the menu shows the program's icon; browser flags (private window, separate profile) with one click
- **Disc images** (iso, img, vhd, mdf…): double-click or right-click › *Mount* (Windows, or DAEMON Tools / Alcohol / WinCDEmu when installed) – the new drive opens in a tab
- **Languages**: English, Latviešu, Deutsch, Eesti, Lietuvių, Norsk bokmål, Polski, Русский, Svenska (follows Windows by default). Add your own: Settings › Add a translation, or drop `xx.json` into `%APPDATA%\WinXplorer\Languages` (template: `src/WinXplorer/Languages/en.json`)
- Offline network drives no longer hang a tab: after 15 s the pane says the location isn't responding
- **Split view**: left/right or top/bottom, each pane with its own history, address bar and search (F6 switches pane)
- **Customizable sidebar**: drag folders in to pin them, drag to reorder, right-click to rename/remove/hide single drives, separators, reset to default
- **Fast listing** (FindFirstFileEx with large fetch, virtualized lists, lazy icons/thumbnails on background threads); the last 60 folders are kept in memory and shown instantly, then checked on disk – changes are merged in place, so refreshes don't jump to the top
- **Real Explorer context menu** incl. all shell extensions (7-Zip, WinRAR, Open with, Send to…), in dark mode too
- **Preview & details pane**: images (incl. WebP/HEIC/AVIF/RAW via Windows codecs, SVG), video/audio, code with syntax highlighting, hex view for binaries, EXIF, folder size, SHA-256/MD5
- **Quick view** (Space on any file): text and code with syntax colors (select and copy; minified JSON is shown indented), video/audio with a volume slider, PDF, Word, Excel and other documents through the Windows previewers, Photoshop (.psd) and Illustrator (.ai) pictures without Adobe (Illustrator rendered sharp at any zoom through Windows' PDF engine), program details (version, company, x64/ARM, signature) for .exe/.dll, archive contents, hex view for the rest; ←/→ browse
- **Rename many files at once** (select several, F2): all names as editable text next to the current ones; column selection with Alt+drag or middle-button drag edits every line at once, find/replace (with regex), clashing names are pink and block the rename, Ctrl+Z undoes it
- **Sidebar apps**: pin programs, shortcuts or files (drag them in, shown without the shortcut arrow); drop files on a pinned app to open them with it
- **Low memory**: nothing of the search index is loaded while you browse – the first search on a drive maps its index file, a minute after the last search it's released again; drives are crawled in a short-lived background process
- **Archives** (zip, 7z, rar, tar, gz, jar, apk, epub…): double-click opens them like folders (read-only, with WinXplorer's archive icon) – or switch to *open in their default program* in Settings, drag files out, right-click › Extract; Compress to ZIP; the preview lists the contents as a numbered table with a folder tree; optional "Open in WinXplorer" entry (with a light/dark archive icon) in Windows' own menu (current user only)
- **Select with a rectangle**: drag in empty space, Ctrl adds to the selection
- **Image viewer** (Space or double-click opens, Space again closes): a window over the file list, wheel zoom, drag to pan, ←/→ or the wide click zones at the left/right edge to browse, filmstrip, rotate, crop (X: drag a rectangle, Enter – replaces the file, original to the Recycle Bin, or saves a copy), delete, F11 maximize
- **Breadcrumb address bar** with subfolder dropdowns, Tab completion, `%ENV%` variables
- **Search**: instant filter as you type, Enter = search all subfolders (wildcards `*.png` work)
- **Fast search index**: fixed drives are crawled once in the background (low priority, `C:\Windows` skipped by default) into a compact in-memory name table (~50 MB per million files), saved to `%LOCALAPPDATA%\WinXplorer` and kept current with a drive watcher. With it, typing in the search box searches all subfolders as you type – ~40 ms for 1.1 M names. Back returns to the results
- **This PC** shows drive cards with usage bars; hovering a file/folder shows location, size (folders are counted on demand), created and modified
- Sidebar groups: titled headers and plain separators
- Paste a screenshot from the clipboard straight into a folder as PNG
- Details / icon views (View menu, Ctrl+wheel to resize), sorting, hidden files, extensions, compact rows

## Build

Requires the .NET 8 SDK.

```
dotnet build src/WinXplorer
dotnet publish src/WinXplorer -c Release -o publish
```

Installer (needs [Inno Setup 6](https://jrsoftware.org/isinfo.php)): `.\build-installer.ps1` publishes a self-contained
build to `artifacts\app` and writes `artifacts\WinXplorer-Setup-<version>.exe`.

Settings are stored in `%LOCALAPPDATA%\JKapps\WinXplorer\settings.json`.

## Keyboard

Defaults – every one of them can be changed in Settings › Shortcuts & help.

| Key | Action |
| --- | --- |
| Enter / Backspace | Open / back |
| Alt+← → ↑ | Back / forward / up |
| Ctrl+L, Alt+D | Edit address |
| Ctrl+F, F3 | Search |
| F2 | Rename (several selected: rename all as text) |
| Del / Shift+Del | Recycle / delete permanently |
| Ctrl+C / X / V | Copy / cut / paste |
| Ctrl+Shift+C | Copy path |
| Ctrl+Shift+N | New folder |
| Alt+Enter | Properties |
| Space | Quick view / image viewer (open / close) |
| Ctrl+, | Settings |
| Ctrl+N | New window |
| F5 | Refresh |

## License

WinXplorer is open source under the [MIT License](LICENSE) – use it, change it and share it freely.
Third-party components keep their own licenses: [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
