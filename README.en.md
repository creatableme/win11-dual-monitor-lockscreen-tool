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

~~~powershell
dotnet build src/DualLockScreen.Gui/DualLockScreen.Gui.csproj -c Release
dotnet run --project src/DualLockScreen.Gui
~~~

- Displays are read at physical pixel size (PerMonitorV2) and labelled with device name, resolution and aspect ratio.
- The secondary preview uses the same centre-crop formula as `Export-FittedWallpaper.ps1`. That formula exists once in C# and is shared by the preview and the export, so what you see is the PNG that gets written.
- Apply generates the cropped copy at the secondary resolution, writes the original path to Microzello's `%APPDATA%\LockScreenWallpaper\settings.json`, and the cropped path to VoidVolker's `%ProgramData%\VoidVolker\LockScreen\settings.json` (`wallpaperMode=one`, which only affects non-primary displays).
- Cropped copies are content-addressed (`fitted-<display>-<w>x<h>-<source SHA-256 prefix>.png`), so applying a different image never overwrites the copy the current configuration still points at. Applying the same image reuses the same file.
- Microzello is written first (user profile, cheap to roll back), VoidVolker last (protected). Every step is read back and verified; a failure restores whatever was already changed, removes the new crop only when nothing references it, and names the exact file when a restore fails. Cancelling writes nothing.

### VoidVolker needs an administrator prompt

`%ProgramData%\VoidVolker\LockScreen\settings.json` is writable by Administrators only, so a normal-privilege process cannot update it.

- The app stays `asInvoker`; the manifest is not raised to requireAdministrator.
- Only when Apply detects that this specific file is not writable does it raise one UAC prompt for a small helper process (`--elevated-apply`) that writes that one file.
- The helper does not trust the planned path: it re-resolves the VoidVolker config with the same `ConfigContext`, requires an exact match, compares the current content before writing, and restores the original if the read-back fails.
- Declining the prompt (error 1223) cancels the whole operation: Microzello is rolled back, the wallpaper stays, and the UI says the operation was cancelled because authorisation was not granted.
- The primary lock screen image stays under Windows control. The documented API, `Windows.System.UserProfile.LockScreen.SetImageFileAsync`, requires MSIX package identity and the `userProfile` capability; this unpackaged desktop app has neither. The **Verify primary API** button checks that precondition and reports the result (`APPMODEL_ERROR_NO_PACKAGE 15700` on this machine), then points you to **Settings → Personalization → Lock screen**. **The primary display still has to be set manually.**

To verify the apply flow without touching system configuration:

~~~powershell
dotnet run --project src/DualLockScreen.Gui -- --apply-check `
  --image samples/sample-wallpaper-16x9.png `
  --config-root .\work\apply-check --result .\work\apply-check.json
~~~

`--apply-check` runs ten checks in a temporary config root: cancel keeps both configs byte-identical, a successful apply writes both paths and preserves upstream fields, a blocked VoidVolker write rolls back, **re-applying a different image after a failed write leaves the previous crop untouched (SHA-256 compared)**, a failed restore names the file, and the elevated helper rejects a plan that targets anything other than the confirmed VoidVolker config.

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
