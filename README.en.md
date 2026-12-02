# Windows 11 Dual-Monitor Lock Screen Wallpaper

**[Download the v0.4.0 offline installer](https://github.com/creatableme/win11-dual-monitor-lockscreen-tool/releases/download/v0.4.0/DualLockScreen-Setup-0.4.0-win-x64-offline.exe)** · [Release notes and checksum](https://github.com/creatableme/win11-dual-monitor-lockscreen-tool/releases/tag/v0.4.0) · [简体中文](README.md)

Set the same lock screen wallpaper on both monitors, or pick a different image for each. The secondary image fills the screen on both the initial clock screen and the password or PIN prompt.

![Different lock screen wallpapers selected for the primary and secondary monitors](docs/images/gui-ab-separate.png)

## Get started

1. Download and run the offline installer. It includes the background components and the .NET Desktop Runtime.
2. Open the app, choose the same image for both screens or set each screen separately, and apply.
3. Press Win+L to check the result. Open the app from the system tray to view or change the current wallpapers.

In separate mode, you can change one screen at a time. If only one change succeeds, you can retry the other without rewriting the successful one.

**Requirements:** Windows 11 x64 with one primary and one secondary monitor in Extend mode. Works after sign-in. The dual-monitor setup and upgrade were verified on the test PC; an offline first install on a clean PC has not been verified. The installer is unsigned. Check its SHA-256 against the checksum file on the release page.

[Installation and build details (Chinese)](installer/README.md) · [MIT license](LICENSE)
