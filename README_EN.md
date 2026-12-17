# Magic Vision Toolbox (HonorMagicVisionToolbox)

[简体中文](README.md) | **English**

> **Compatibility notice: v1.1.0 supports Magic Vision 10.0.0.63 (C233HONORSP3, .NET 8) only. For older Magic Vision versions, please continue using v1.0.2.**

> **Service update notice (2026-12-17):** This morning's HONOR service update replaced the `NotifControlUI` component and caused two issues: 1. The update removed the Control Center injection files (`ControlCenterSpeedBoost.dll`, `ControlCenterTrayUI.exe.config`), disabling Control Center acceleration. Run **`一键安装.bat`** again to restore the plugin files and restart Control Center. 2. The official Notification Center currently shows the old notification-only window, which has no Recent Clipboard control, so the clipboard folding toggle has no visible effect until the official new Notification Center window returns.

A runtime enhancement toolbox for HONOR Magic Vision on HONOR laptops. It provides feature enhancements and interface fixes for the top status bar, bottom Dock, Control Center, Notification Center, and force touchpad.

- Repository: https://github.com/spkyle/HonorMagicVisionToolbox
- Releases: https://github.com/spkyle/HonorMagicVisionToolbox/releases/latest
- Changelog: [CHANGELOG.md](CHANGELOG.md)
- Chinese README: [README.md](README.md)

The toolbox is loaded at runtime through .NET 8 `STARTUP_HOOKS` for the top bar and Dock, and .NET Framework 4.8 `AppDomainManager` for Control Center and Notification Center. It does not modify any official binaries or digital signatures. Everything can be toggled or uninstalled from **Magic Vision Settings → Magic Vision Toolbox**.

---

## Install and uninstall

### Install
1. Download and extract the release zip (or clone this repository).
2. Run **`一键安装.bat`**.
3. Confirm the UAC prompt. The script deploys the files and restarts the top bar and Control Center.

The release zip includes prebuilt DLLs, so the .NET SDK is not required.

### Uninstall
- From Settings: open **Magic Vision Settings → Magic Vision Toolbox**, click **Uninstall and restore original**, and confirm UAC.
- Or run **`一键卸载.bat`** / `restore_topbar.ps1`.

---

## Features

The settings page has **13 toggles** in five groups: Desktop, Top Status Bar, Bottom Dock, System enhancements, and Maintenance. Each main component has its own master toggle; closing it switches back to the native Windows behavior and disables its sub-options. The top of the page has a Simplified Chinese / English switch, saved in `uiLanguage`.

### 1. Desktop
1. **Restore native Windows desktop** (off by default)  
   Sends `WM_CLOSE` to the official hidden message window of `DesktopHost.exe` so the HONOR desktop exits cleanly, restoring the native Windows `SysListView32`. Turning the toggle off or uninstalling brings `DesktopHost.exe` back with normal user privileges.
   - **Desktop right-click acceleration** (active while HONOR desktop is kept): removes Win11 EcoQoS throttling and low-memory priority from `DesktopHost.exe`, `MenuHostNative.exe`, and `CardMenuHostNative.exe`. Prewarms `MenuHostNative.exe` after it recycles itself, and pre-focuses the desktop overlay on right-click through the shared `SharedRawMouseInputRouter`.

### 2. Top status bar
2. **Disable top status bar** (off by default)  
   Closes the HONOR top bar and frees the top work area so maximized windows can fill the screen. While it is off, you can reopen settings or restore the bar with **`Ctrl + Alt + M`**, the Dock icon right-click menu, or the **Magic Vision Toolbox** system tray icon.
   - **Top bar appearance fixes**: adaptive color sampled asynchronously in the background with window-handle caching, ITU-R BT.709 contrast adjustment for text and SVG icons, and screen-recorder overlay filtering. Also covers the maximize seam fix and keeps top bar popups inside the monitor.
   - **Top bar interaction enhancements**: drag the blank top bar area over `6 DIP` to restore and move a maximized window, double-click to maximize or restore, drag hidden tray icons out of `^` to pin them or drag them back, and get native tray menus on right-click. High-integrity windows are restored via `WM_SYSCOMMAND`.
   - **Mirror unread alerts to Notification Center** (separate toggle): turns unread alerts from WeChat, Feishu, DingTalk, QQ, and similar apps into cards in Notification Center. The bell turns red (`#ED3D37`) and gives a small shake about every 2 seconds. Clicking a card brings the original app window to the foreground, including WeChat 4.x minimized to tray.
   - **"Exit Magic Vision" menu fallback**: when the official exit target process is not running, closes the HONOR desktop, gracefully stops the top bar and Dock, and restores the native Windows desktop and system taskbar. The original behavior is preserved when the official exit path is available.

### 3. Bottom Dock
3. **Disable bottom Dock** (off by default)  
   Closes the HONOR Dock, frees the bottom area, and restores the native Windows taskbar. Multi-monitor and resolution changes are watched automatically.
   - **High-refresh Dock motion**: bypasses the WPF `CompositionTarget.Rendering` 60Hz cap and the `15ms` mouse input throttle. Uses `IDXGIOutput::WaitForVBlank()` hardware VSync during Dock motion and keeps the preview window warm. Hover zoom, icon pop-out, and secondary previews run at the monitor refresh rate; measured `120.0 fps` on a 120Hz display with a p50 frame interval of `8.33ms`. Supports 165Hz and 240Hz displays; 0% CPU when idle.
   - **Dock interaction enhancements**: right-click the Start button for the native Windows Win-X menu, keep remaining previews open when closing one window, show an Aero Peek desktop preview via `DwmRegisterThumbnail` on hover, and prevent accidental dismissal when moving diagonally from a Dock icon to a preview.

### 4. System enhancements
4. **Response speed optimization**  
   One toggle covers four things: press-to-open and click-to-close for Control Center, Settings, and notifications; hot reuse for the hidden Settings window; direct wake-up and auto-rebuild for Notification Center; and hardware rendering kept on for instant open. When hidden, software rendering saves GPU memory, and after 3 minutes idle the working set is trimmed. Turning it off restores the official response timing and disables hidden software rendering and idle trim.
5. **Hide YOYOClaw banner** (separate toggle, on by default)  
   Hides the YOYOClaw promotional banner at the top of Notification Center. Recent documents, recent clipboard, and unread notifications are unaffected.
6. **Collapse recent clipboard** (separate toggle, on by default)  
   Collapsed by default, showing the official style "Recent clipboard" header with an "Expand ⌄" button. When expanded, the header, trash icon, and "⌃ Collapse" button line up vertically. Click the button or title to collapse again.
7. **Allow three-finger light touch for AI Search** (separate toggle)  
   Reads and writes `HKCU\SOFTWARE\PCManager\TouchPadSetting` and sends control reports to Goodix ForcePad HID. You can disable three-finger light touch for AI Search without affecting three-finger drag or other gestures.

---

## Logs

- `%TEMP%\MagicTaskbar\adaptive-topbar.log`
- `%TEMP%\MagicTaskbar\control-center-boost.log`
- `%TEMP%\MagicTaskbar\message-center-bridge.log`

---

## Safety and disclaimer

1. **No official binaries modified**  
   The source is public. No official `.exe`, `.dll`, or digital signature from HONOR Magic Vision, HONOR PC Manager, or Windows is modified or replaced. All functionality is loaded at runtime through official .NET extension points:
   - Top bar and Dock: `magictaskbar-ui.runtimeconfig.json` sets `STARTUP_HOOKS` to load `TopBarAdaptiveColor.dll`.
   - Control Center and Notification Center: `ControlCenterTrayUI.exe.config` and `MessageCenterUI.exe.config` set `.NET AppDomainManager` to load `ControlCenterSpeedBoost.dll` and `MessageCenterBridge.dll`.

2. **No background service, no data collection**  
   No system service, driver, or startup scheduled task is installed. No kernel or protected system file is touched. No third-party server is contacted, and no chat content or personal data is collected or uploaded. Settings, icon cache, and logs stay in the current user profile (`%APPDATA%\taskbarAndAIbar\`, `%TEMP%\MagicTaskbar\`).

3. **Backup and full restore**  
   Before writing configs, the installer backs up the original `.runtimeconfig.json` and `.exe.config` as `.bak`. You can always use **Uninstall and restore original** at the bottom of the toolbox settings page, or run **`一键卸载.bat`** / `restore_topbar.ps1`, to restore official configs, touchpad defaults, and remove all patches and temp files.

4. **Disclaimer**  
   - This project is for personal research and desktop experience enhancement. It is not affiliated with or endorsed by HONOR.  
   - Use the official repository to get the source or release package. The author is not responsible for issues caused by official software updates, system differences, third-party conflicts, or user mistakes. If an official update breaks compatibility, uninstall and restore first.  
   - Downloading, running, or redistributing this project means you understand and accept this notice.
