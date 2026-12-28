<p align="center"><img src="assets/banner.png" alt="PicketFence: tidy fences for a messy Windows desktop" width="100%"></p>

<p align="center">
  <a href="https://github.com/windowsxpchan/PicketFence/releases/latest"><img src="https://img.shields.io/github/v/release/windowsxpchan/PicketFence?color=4353E0&label=download" alt="Latest release"></a>
  <a href="https://github.com/windowsxpchan/PicketFence/actions/workflows/build.yml"><img src="https://img.shields.io/github/actions/workflow/status/windowsxpchan/PicketFence/build.yml?color=4353E0" alt="Build status"></a>
  <img src="https://img.shields.io/badge/Windows-7%20to%2011-4353E0" alt="Windows 7 to 11">
  <a href="LICENSE"><img src="https://img.shields.io/badge/licence-MIT-4353E0" alt="MIT licence"></a>
</p>

PicketFence adds neat, see-through panels to your desktop that you can move, resize, colour and roll up. Drop icons into a fence, or leave them loose wherever you like. **Sorting icons never moves your files,** and when you exit, your normal desktop comes back.

## Get started

1. Download **Setup** from the [latest release](https://github.com/windowsxpchan/PicketFence/releases/latest) and run it. It installs just for you, with no administrator rights.
2. Your icons stay where they are. Say **Yes** to sort them into fences by type, or **No** to do it yourself.

Prefer no installer? Get the zip instead, unzip it anywhere and run `PicketFence.exe`, keeping `PicketFence.exe.config` next to it.

PicketFence starts with Windows from then on. To stop that, untick **Start with Windows** in Settings. The app isn't code-signed, so Windows may show a SmartScreen warning on first run.

<p align="center"><img src="assets/screenshot.png" alt="A demo desktop with fences for apps, pictures and folders, a tabbed stack, a note, a live folder list and a rolled-up fence" width="100%"></p>

## What it does

| | |
|---|---|
| 🪵 **Fences** | Draw one anywhere. Drag, resize and snap them together, with an optional picket trim. |
| 🖱️ **Loose icons** | Keep any icon on the open desktop, just like normal. Drag icons in and out of fences freely. |
| 🗂️ **Tabs** | Drop one fence on another's title to stack them, then click a tab to switch. Pull a tab out to separate it. |
| 📝 **Notes** | A notepad on your desktop. Click it and type; it saves as you go. |
| 📂 **Folder portals** | Show any folder live on the desktop, as icons or a list. |
| 🧹 **Tidy my desktop** | One click sorts loose icons into Apps, Folders, Documents, Pictures, Media and Archives. |
| 🧲 **Rules** | New files go to the right fence by themselves. |
| 📜 **Roll up** | Double-click a title to shrink a fence to its title bar. Hover to look inside. |
| 👻 **Quick hide** | Double-click the empty desktop to clear everything. Do it again to bring it back. |
| 🔭 **Peek** | Ctrl+Alt+Space lifts the fences above your windows (Ctrl+Alt+F if that's taken). |
| 🪟 **Truly see-through** | Your real desktop shows behind every fence. Set the tint from solid to none, or turn on frosted glass. |
| ↩️ **Undo** | Ctrl+Z takes back moves, removed fences, tidying and restyling. |
| 🔎 **Search** | Click the desktop and start typing to find an icon in any fence. |
| 🛟 **Crash safety** | If the app is ever force-closed, your normal icons come straight back. |
| 📸 **Snapshots** | Save a layout and restore it later. Positions are also remembered per monitor setup. |

Right-clicking an icon or the empty desktop opens the normal Windows menu, and thumbnails, drag and drop, copy and paste, renaming and the Recycle Bin all work too.

## Rules

Open **Fence options** from a fence's menu and describe what belongs there, separated by semicolons:

| Rule | Collects |
|---|---|
| `@images` | Pictures of any common type |
| `*.pdf; invoice*` | PDFs, and anything starting with "invoice" |
| `@documents; !draft*` | Documents, except drafts |

Groups: `@apps` `@folders` `@documents` `@images` `@media` `@archives` `@code`. The first matching fence wins; anything unmatched stays loose on the desktop.

## Shortcuts

| Keys | Action |
|---|---|
| Ctrl+Alt+Space | Bring fences to the front, or send them back |
| Ctrl + scroll | Change icon size, or text size in a note |
| Ctrl+Tab, or scroll over the tabs | Switch tabs in a stack |
| F2 | Rename the selected item, or the fence if nothing is selected |
| Alt while dragging a fence | Skip snapping |
| Start typing, or Ctrl+F | Search every fence, portal and loose icon |
| Ctrl+Z / Ctrl+Y | Undo or redo a layout change |

## Good to know

- **Dragging in files from elsewhere** works like the normal desktop: they move from the same drive and copy from another. Hold Ctrl to copy or Shift to move.
- **Stacking fences:** drag a fence by its title onto another fence's title. The front tab moves the whole stack, and any other tab can be pulled out. The **Tabs** menu does the same without dragging.
- **Notes** are plain text, stored unencrypted with your layout, so don't keep passwords in them. Undo and snapshots never change what you've written, though Undo can bring back a removed note.
- **Undo covers the layout,** not changes to the files themselves, such as deleting or copying.
- **You'll see two PicketFence processes.** The small one only waits to bring your icons back if the main one is killed. If both are killed, run `PicketFence.exe --restore`.
- **View and Sort by** in the desktop's right-click menu only affect Explorer's own icons. Use **Line up loose icons** in the PicketFence menu instead.
- **Moving the app?** Move the exe and its config file together, then run it once so it can update its startup entry.
- **Uninstalling:** use Windows' **Apps** settings (**Programs and Features** on Windows 7). For the zip version, untick **Start with Windows**, exit, then delete the files.
- **Your layout** is stored in `%APPDATA%\PicketFence`. For a portable copy, put an empty `portable.txt` beside the exe.
- **Mixed display scaling:** fences use the main monitor's scaling, so they can look slightly soft on a monitor with a different one.
- **Updates and privacy:** once a day the app asks GitHub for the latest version number and tells you if there's a newer one. It sends nothing about you or your files, never installs anything by itself, and can be turned off in Settings. That's its only network connection. On Windows 7 the check needs TLS 1.2 updates; without them, look at the releases page now and then.

### Compatibility

It runs on .NET 3.5, which is part of Windows 7, or on .NET 4.x, which is part of Windows 8 and later. Version 1.4 was tested on Windows 11 under both runtimes. It uses only features available since Windows 7, but hasn't yet been run on a real Windows 7, 8 or 10 PC. [Reports are welcome](https://github.com/windowsxpchan/PicketFence/issues).

## Build it

You don't need Visual Studio or an SDK: the script uses the compiler already in Windows.

```powershell
.\build.ps1 -Test
```

`tools\demo.ps1 -Live` opens the app on a pretend desktop, which is handy for trying changes safely. `tools\brand.ps1` redraws the logo, icon and banner.

## Licence

[MIT](LICENSE). PicketFence is an independent project with its own code and artwork. It isn't affiliated with or endorsed by Stardock, whose Fences® is a separate commercial product.
