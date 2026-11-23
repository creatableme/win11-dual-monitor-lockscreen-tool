# Windows 11 Dual-Monitor Lock Screen Wallpaper Tool

**Windows 11 双屏锁屏壁纸工具** · [简体中文](README.md)

Set up lock screen wallpaper on both monitors in Windows 11 Extend mode, from the initial lock screen to the native password or PIN prompt. The included crop helper fits wallpaper to the secondary display without stretching the image or adding black bars.

## How the two stages work

| Stage | Secondary display renderer | Wallpaper |
| --- | --- | --- |
| Initial lock screen with the clock | [Microzello's Lock Screen Wallpaper](https://github.com/Microzello/win11-lockscreen-wallpaper) | Use the original image. The app crops it to fill the screen. |
| Windows password or PIN prompt | [VoidVolker's LockScreen](https://github.com/VoidVolker/LockScreen) | Use a copy cropped to the secondary display's aspect ratio. |

The combination was tested on Windows 11 25H2 with a 16:9 primary display and a 16:10 secondary display, using a local .NET 9 build of Microzello's source. Other Windows versions, display layouts and sign-in policies need separate testing.

## Desktop GUI (first round)

`src/DualLockScreen.Gui` is a single-window C# / WinForms app that replaces the manual steps: read the displays, pick an image, preview both monitors, then write both configurations in one go.

> **Second round:** the GUI now supports "same image on both screens" vs. "per-screen images", per-screen writes (changing only the secondary never calls the primary API), a per-screen confirmation dialog, per-screen results with retry of only the unfinished side, and keyboard focus cues. See [`docs/phase4-ab-verification.md`](docs/phase4-ab-verification.md) (Chinese) for the full acceptance record. The section below describes the first-round baseline.

~~~powershell
dotnet build src/DualLockScreen.Gui/DualLockScreen.Gui.csproj -c Release
dotnet run --project src/DualLockScreen.Gui
~~~

- Displays are read at physical pixel size (PerMonitorV2) and labelled with device name, resolution and aspect ratio.
- The window lays content out at its natural height: extra space enlarges the previews, and a window too small (or a high-DPI monitor) gets scrollbars instead of squeezed controls or clipped buttons. Verified at 100%, 200%, maximized and a narrow window.
- A normal window is re-checked against the target monitor's work area after a cross-monitor move (100% ↔ 200%), after a drag/resize ends, and after restoring from maximized: the size is capped first, then the window is moved back inside, so the bottom edge and status bar are never cut off. Nothing moves while the mouse button is held; maximized/minimized stay under system control.
- The correction only touches the window frame: vertical scrolling still works as before, and the scroll offset is preserved so the heading is not pushed out of view.
- While the DPI change is being applied the whole control tree's layout is suspended, auto-scroll is paused, and the window correction is deferred until the scaling settles: DPI scaling dropped from ~3.5 s to ~0.4 s. Preview-height syncing no longer runs from a content-size change (that formed an "adjust height -> relayout -> adjust height" loop that fired over a hundred times per drag), and it is skipped entirely while a drag is in progress.
- The header line reports the display count, extend mode and Windows version. The version is derived from the build number, because `ProductName` still says "Windows 10" on Windows 11 — e.g. `Windows 11 25H2 (build 26200)`.
- The secondary preview uses the same centre-crop formula as `Export-FittedWallpaper.ps1`. That formula exists once in C# and is shared by the preview and the export, so what you see is the PNG that gets written.
- Apply generates the cropped copy at the secondary resolution, writes the original path to Microzello's `%APPDATA%\LockScreenWallpaper\settings.json`, the cropped path to VoidVolker's `%ProgramData%\VoidVolker\LockScreen\settings.json` (`wallpaperMode=one`, which only affects non-primary displays), then sets the primary lock screen image to the same source file.
- Cropped copies are content-addressed (`fitted-<display>-<w>x<h>-<source SHA-256 prefix>.png`), so applying a different image never overwrites the copy the current configuration still points at. Applying the same image reuses the same file.
- Microzello's lock overlay reloads its settings on every lock (`AppSettings.Load()` in the SessionLock branch), so a new wallpaper takes effect at the next lock without restarting the tray app.
- Both configs are parsed and both new payloads are built **before anything is written**, so a parse error never leaves a half-applied change. Microzello is written first (user profile, cheap to roll back), VoidVolker last (protected).
- After writing, both actual configs are read back before any verdict. A failure restores whatever differs from the snapshot and removes the new crop only when nothing references it. A restore that fails, or a config that cannot be read, is named individually. Cancelling writes nothing.

### VoidVolker needs an administrator prompt

`%ProgramData%\VoidVolker\LockScreen\settings.json` is writable by Administrators only, so a normal-privilege process cannot update it.

- The app stays `asInvoker`; the manifest is not raised to requireAdministrator.
- Only when Apply detects that this specific file is not writable does it raise one UAC prompt for a small helper process (`--elevated-set-wallpaper`) that writes that one file.
- The elevated entry takes almost nothing on trust: the target is the fixed `%ProgramData%\VoidVolker\LockScreen\settings.json` (no directory-scan fallback), it **rejects `--config-root`**, and it accepts no target, result path or replacement JSON — only one cropped image path.
- That path must be absolute, inside `%LOCALAPPDATA%\DualLockScreen\fitted\`, end in `.png`, exist, and carry a valid PNG signature. Anything else is rejected before any write.
- The helper reads the current config itself, changes only `wallpaper` and `wallpaperMode`, keeps every other field (`screens`, `locale`, unknown keys), and restores the original if the read-back fails.
- The result comes back as an **exit code only** (0 ok, 2 rejected request, 3 config invalid, 4 write failed but restored, 5 write failed and restore failed, 9 test directory refused). The normal process then reads the real config back, so a lost child result is never misread as success or failure.
- Declining the prompt (error 1223) cancels the operation and rolls Microzello back. The message follows the **actual** restore result: it only claims the configs were restored when both really are back; otherwise it says the restore was incomplete and lists the files.
- On timeout the helper is killed and then given 5 more seconds to confirm it exited. Only a confirmed exit is treated as "result unknown"; otherwise the process is treated as "possibly still running": the cropped image is kept (the child may reference it), the VoidVolker config is not rewritten, and the UI marks it as unconfirmed rather than claiming a full rollback.
- A `--config-root` test run always uses the plain, non-elevated path and can never reach the elevated entry.
- After the secondary configs are written, the app sets the primary lock screen image to the same source file through `Windows.System.UserProfile.LockScreen.SetImageFileAsync` and verifies it by reading back `LockScreen.OriginalImageFile`. On Windows 11 25H2 (build 26200) this works from an unpackaged desktop process without MSIX identity; A→B→A was confirmed visually with Win+L. "Synced" is shown only when the read-back path matches the source; a completed call with a mismatched/unreadable path is reported as **pending confirmation**, and an API exception as **failed**, with the successful secondary result kept in both cases. A `--config-root` run skips the real primary write, and both the confirmation dialog and the result say so. The **Verify primary API** button only reads the current lock screen path; it does not test writes.

To verify the apply flow without touching system configuration:

~~~powershell
dotnet run --project src/DualLockScreen.Gui -- --apply-check `
  --image samples/sample-wallpaper-16x9.png `
  --config-root .\work\apply-check --result .\work\apply-check.json
~~~

Delivered screenshots use the sample wallpaper with `--demo-paths`: `docs/images/gui-sample.png` (started at 100%), `docs/images/gui-sample-200.png` (dragged from the 100% monitor to the 200% monitor) and `docs/images/gui-sample-200-restored.png` (restored after maximizing on the 200% monitor) and `docs/images/gui-sample-100-back.png` (dragged back to the 100% monitor).

`--apply-check` runs 16 checks in a temporary config root: cancel keeps both configs byte-identical; a successful apply writes both paths and preserves upstream fields; re-applying the same image is idempotent; **re-applying a different image after a refused write leaves the previous crop untouched (SHA-256 compared)**; a failed restore names the file; the elevated entry rejects `--config-root`, images outside the fixed output directory, non-PNG files and forged PNG signatures (with the real config's SHA-256 compared before and after); only `wallpaper` and `wallpaperMode` change; and a lost child result is resolved by reading the real configs — reported as applied when the write landed, rolled back when it did not. Two further checks cover a declined prompt whose rollback fails (the message must name the unrestored file) and a timeout that cannot be confirmed (the crop is kept and the config is reported as unconfirmed).

The first round has no installer, no clock overlay before the first sign-in, no multi-secondary support and no automatic primary display setup. Lock screen behaviour and the real UAC flow still need on-device acceptance testing.

## Setup

1. Select **Extend these displays** in Windows display settings and choose an image in **Personalization → Lock screen** for the primary display.
2. Install the appropriate build from the [VoidVolker release page](https://github.com/VoidVolker/LockScreen/releases/tag/1.0.1.993). This release uses the .NET 9 Desktop Runtime. Open its settings and verify that Logon Service is running.
3. Build and install Microzello's utility following its [installation instructions](https://github.com/Microzello/win11-lockscreen-wallpaper#install). The upstream process uses the .NET 8 SDK and adds a local code-signing certificate for UIAccess. Review the upstream [security considerations](https://github.com/Microzello/win11-lockscreen-wallpaper#security-considerations) before installing. Select the original image in its tray menu and enable **Start with Windows**.
4. Run the helper in PowerShell. It detects the secondary display if there is exactly one and saves a center-cropped copy as a new PNG.

   ~~~powershell
   .\Export-FittedWallpaper.ps1 -InputPath .\wallpaper.png -OutputPath .\wallpaper-filled.png
   ~~~

   For multiple secondary displays, use **DisplayName** to select one, or pass **Width** and **Height** directly.

   ~~~powershell
   .\Export-FittedWallpaper.ps1 -InputPath .\wallpaper.png -OutputPath .\wallpaper-filled.png -Width 2560 -Height 1600
   ~~~

5. In VoidVolker LockScreen, assign the generated PNG to the secondary display. Keep both images in a local folder readable by the respective utilities. Press **Win+L** to check the initial lock screen, then press Space to check the sign-in prompt.

If the monitors turn off after you lock, check the locked-display timeout in your active Windows power plan separately. The wallpaper helper only writes an image file.

## Uninstall

1. Disable **Start with Windows** from Microzello's tray menu and use the upstream [uninstall.cmd](https://github.com/Microzello/win11-lockscreen-wallpaper/blob/master/uninstall.cmd) to remove the utility and its local signing certificate.
2. Uninstall VoidVolker LockScreen from **Installed apps** or use its uninstaller.

This repository contains the setup guide and crop helper. Each upstream utility is maintained separately under the MIT License.
