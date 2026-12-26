# OPTIONS

This document summarizes the current repository's advanced configuration options.
All options are stored in XML config files under QuickLook data location:

- `%APPDATA%\pooi.moe\QuickLook\` for installed mode
- `UserData\` next to the executable for portable mode

Each config file is named after its domain, e.g. `QuickLook.config`, `QuickLook.Plugin.ImageViewer.config`, `QuickLook.Plugin.VideoViewer.config`.

## Config file format

The config file is a simple XML document. If the file does not exist, run QuickLook once and then create it.

Example:

```xml
<?xml version="1.0" encoding="utf-8"?>
<Settings>
  <ShowTrayIcon>True</ShowTrayIcon>
  <UseTransparency>True</UseTransparency>
</Settings>
```

## QuickLook.config options

### `<ShowTrayIcon>`
- Default: `True`
- Type: `Boolean`
- Description: Show or hide the tray icon.
- Example:
  - `<ShowTrayIcon>False</ShowTrayIcon>` to hide the tray icon.

### `<TrayIconStyle>`

Choose **More → Tray Icon** in the tray menu to change the icon. QuickLook saves the selection as an integer and applies it immediately.

| Value | Style | Behavior |
| --- | --- | --- |
| `0` | Follow System | Black on a light taskbar and white on a dark taskbar |
| `1` | Black | Always black |
| `2` | White | Always white |
| `3` | Color | Full-color icon, the default on Windows 11 |
| `4` | Classic | Original icon that follows the taskbar theme, the default on Windows 10 |

### `<UseTransparency>`
- Default: `True`
- Type: `Boolean`
- Description: Enable or disable window transparency for the preview window.
- Example:
  - `<UseTransparency>False</UseTransparency>` to disable transparency.

### `<WindowBackdrop>`
- Default: `Auto`
- Type: `String` (enum)
- Description: Choose the backdrop style for the preview window when transparency is enabled.
- Supported values:
  - `Auto`
  - `None`
  - `Mica`
  - `Acrylic`
  - `Acrylic10` (Recommended)
  - `Acrylic11`
  - `Tabbed`
- Example:
  - `<WindowBackdrop>Acrylic</WindowBackdrop>`

### `<WindowBackgroundColor>`
- Default: empty
- Type: `String`
- Description: Custom preview window background color. The value is parsed by WPF `BrushConverter`.
- Example:
  - `<WindowBackgroundColor>#FFC0CB</WindowBackgroundColor>`

### `<Topmost>`
- Default: `False`
- Type: `Boolean`
- Description: Keep the preview window on top of other windows.
- Example:
  - `<Topmost>True</Topmost>`

### `<ShowInTaskbar>`
- Default: `False`
- Type: `Boolean`
- Description: Show or hide the preview window in the taskbar.
- Example:
  - `<ShowInTaskbar>True</ShowInTaskbar>`

### `<AutoCloseHolding>`
- Default: `True`
- Type: `Boolean`
- Description: Automatically close the preview window when the Space key is released after being held. When `True` (default), releasing Space after a long-press (≥750 ms) closes the preview. When `False`, the preview stays open on Space key release.
- Example:
  - `<AutoCloseHolding>False</AutoCloseHolding>` to disable auto-close on Space release.

### `<CloseOnLostFocus>`
- Default: `False`
- Type: `Boolean`
- Description: Close the preview window when it loses focus.
- Example:
  - `<CloseOnLostFocus>True</CloseOnLostFocus>`

### `<ShowReload>`
- Default: `False`
- Type: `Boolean`
- Description: Show the Reload button in the preview window UI.
- Example:
  - `<ShowReload>True</ShowReload>`

### `<AutoReload>`
- Default: `False`
- Type: `Boolean`
- Description: Automatically reload the preview when the opened file changes on disk.
- Example:
  - `<AutoReload>True</AutoReload>`

### `<FocusWindowOnOpen>`
- Default: `False`
- Type: `Boolean`
- Description: Activate the preview window when a file is opened.
- Example:
  - `<FocusWindowOnOpen>True</FocusWindowOnOpen>`

### `<ShowWindowTransition>`
- Default: `False`
- Type: `Boolean`
- Description: Control the window show animation (transition) when the preview window appears. When set to `False`, uses `DWMWA_TRANSITIONS_FORCEDISABLED` to suppress the animation, then restores the default behavior immediately after the window is shown.
- Example:
  - `<ShowWindowTransition>True</ShowWindowTransition>` to use the system animation when the preview window opens.

### `<ContextMenu>`
- Default: `False`
- Type: `Boolean`
- Description: Opt in to automatic registration of the Windows 11 File Explorer top-level QuickLook command for **desktop installed** builds. When `True`, QuickLook registers a sparse shell package at startup. When `False` (the default), that package is not registered, and any previous registration is removed on the next start (or via `QuickLook.exe /register-context-menu` after changing the setting). Portable builds (`portable.lock`) skip registration entirely. **This option has no effect on the Microsoft Store build** — the Store package declares the command in its own AppxManifest, so the Store listing cannot be toggled here.
- Example:
  - `<ContextMenu>True</ContextMenu>` to enable automatic Explorer context-menu registration.

### `<DisableAutoUpdateCheck>`
- Default: `False`
- Type: `Boolean`
- Description: Disable automatic update checks at startup.
- Example:
  - `<DisableAutoUpdateCheck>True</DisableAutoUpdateCheck>`

### `<LastUpdateTicks>`
- Default: none / internal
- Type: `Int64`
- Description: Internal timestamp used to throttle automatic update checks; not usually edited by hand.
- Example:
  - `<LastUpdateTicks>637xxxxxxx000000000</LastUpdateTicks>`

### `<ProcessRenderMode>`
- Default: `0` (`RenderMode.Default`)
- Type: `Integer`
- Description: Set process render mode at startup.
  - `0` = default rendering behavior
  - `1` = software-only rendering
- Example:
  - `<ProcessRenderMode>1</ProcessRenderMode>`

### `<TriedUnblock>`
- Default: `False`
- Type: `Boolean`
- Description: Internal flag used by plugin unblock logic after a security block attempt; not normally modified manually.
- Example:
  - `<TriedUnblock>True</TriedUnblock>`

### `<AppUserModelShortcutProvisioned>`
- Default: `False`
- Type: `Boolean`
- Description: Internal flag recording that installed (non-UWP, non-portable) builds have completed one-time Start menu shortcut provisioning for the process AppUserModelID. Once set to `True`, QuickLook will not recreate the Start menu shortcut if you delete it. Portable builds never create the Start menu shortcut.
- Example:
  - `<AppUserModelShortcutProvisioned>True</AppUserModelShortcutProvisioned>`

### Extension filter options
These keys are also stored in `QuickLook.config`.

#### `<UseExtensionAllowlist>`
- Default: `False`
- Type: `Boolean`
- Description: When `True`, only extensions listed in `ExtensionAllowlist` are allowed for preview. When `False`, `ExtensionBlocklist` is used instead.
- Example:
  - `<UseExtensionAllowlist>True</UseExtensionAllowlist>`

#### `<ExtensionAllowlist>`
- Default: empty
- Type: `String`
- Description: Semicolon/comma-separated list of allowed file extensions in allowlist mode. Use leading dots, e.g. `.txt;.md`.
- Example:
  - `<ExtensionAllowlist>.txt;.md;.json</ExtensionAllowlist>`

#### `<ExtensionBlocklist>`
- Default: contains `.insv`
- Type: `String`
- Description: Semicolon/comma-separated list of blocked file extensions in blocklist mode. Use leading dots.
- Example:
  - `<ExtensionBlocklist>.insv;.exe</ExtensionBlocklist>`

## QuickLook.Plugin.ImageViewer.config options

### `<UseColorProfile>`
- Default: `False`
- Type: `Boolean`
- Description: Enable monitor color profile conversion for image preview. This may slow down image loading.
- Example:
  - `<UseColorProfile>True</UseColorProfile>`

### `<UseNativeProvider>`
- Default: `True`
- Type: `Boolean`
- Description: Use the native image provider for faster but less precise color output. Set to `False` for more accurate colors.
- Example:
  - `<UseNativeProvider>False</UseNativeProvider>`

### `<RenderSvgWeb>`
- Default: `True`
- Type: `Boolean`
- Description: Enable SVG rendering through the ImageViewer webview handler.
- Example:
  - `<RenderSvgWeb>False</RenderSvgWeb>`

### `<LastTheme>`
- Default: `1` (`Dark`)
- Type: `Integer`
- Description: Remember the last theme used by the ImageViewer web preview.
  - `0` = None
  - `1` = Dark
  - `2` = Light
- Example:
  - `<LastTheme>2</LastTheme>`

## QuickLook.Plugin.VideoViewer.config options

### `<ShouldLoop>`
- Default: `False`
- Type: `Boolean`
- Description: Loop video playback when the video reaches the end.
- Example:
  - `<ShouldLoop>True</ShouldLoop>`

### `<VolumeDouble>`
- Default: `1.0`
- Type: `Double`
- Description: Saved volume level for video playback. Value is clamped between `0.0` and `1.0`.
- Example:
  - `<VolumeDouble>0.75</VolumeDouble>`

### `<UseHardwareAcceleration>`
- Default: `False`
- Type: `Boolean`
- Description: When `True`, the video backend (e.g. WPFMediaKit + LAVFilters) will attempt to use hardware-accelerated decoding when supported by the system and installed filters. When `False`, prefer software decoding.
- Example:
  - `<UseHardwareAcceleration>True</UseHardwareAcceleration>`

## QuickLook.Plugin.OfficeViewer.config options

### `<CheckPreviewHandler>`
- Default: `True`
- Type: `Boolean`
- Description: Check the registered Office preview handler before loading OfficeViewer-Native.
- Example:
  - `<CheckPreviewHandler>False</CheckPreviewHandler>`

### `<AlwaysUnblockProtectedView>`
- Default: `False`
- Type: `Boolean`
- Description: Automatically unblock Protected View Internet zone identifiers for Office files without prompting.
- Example:
  - `<AlwaysUnblockProtectedView>True</AlwaysUnblockProtectedView>`

### `<FixPreviewHandlerRegistration>`
- Default: `True`
- Type: `Boolean`
- Description: When `True`, a preview handler that is only registered in the 32-bit registry view (for example by WPS Office, which is a 32-bit application) is mirrored into the 64-bit registry view for the current user, so that QuickLook can resolve and activate it. Only out-of-process handlers registered through `LocalServer32` are mirrored; a 32-bit in-process handler (`InprocServer32`) cannot be loaded by a 64-bit process and is left untouched. Only `HKEY_CURRENT_USER\Software\Classes\CLSID` is written, no elevation is required, mirrored values are refreshed when the source registration changes, and deleting the mirrored keys reverts the change.
- Example:
  - `<FixPreviewHandlerRegistration>False</FixPreviewHandlerRegistration>`

## QuickLook.Plugin.MarkdownViewer.config options

### `<ToggleTocKey>`
- Default: `Ctrl+Shift+L`
- Type: `String`
- Description: Keyboard shortcut to toggle the Table of Contents (TOC) visibility in the Markdown viewer (with a smooth animation). Specify modifier keys (`Ctrl`, `Shift`, `Alt`) and a key name, separated by `+`. The key name is matched case-insensitively against the browser's `KeyboardEvent.key` value (e.g., `L`, `T`, `F1`, `Escape`). This shortcut matches Typora's default TOC shortcut.
- Example:
  - `<ToggleTocKey>Ctrl+Shift+L</ToggleTocKey>`
  - `<ToggleTocKey>Ctrl+Shift+T</ToggleTocKey>`

## QuickLook.Plugin.FontViewer.config options

### `<LastPreviewMode>`
- Default: `0` (`Pangram`)
- Type: `Integer`
- Description: Remember the last preview mode used by the Font viewer.
  - `0` = Pangram (default font specimen preview)
  - `1` = IconFont (icon font glyph grid preview)
- Example:
  - `<LastPreviewMode>1</LastPreviewMode>`

## QuickLook.Plugin.TextViewer.config options

### `<ShowLineNumbers>`
- Default: `True`
- Type: `Boolean`
- Description: Show line numbers in text previews. Toggle with `Alt+L` while previewing; the choice is saved for subsequent previews and application restarts.
- Example:
  - `<ShowLineNumbers>False</ShowLineNumbers>` to hide line numbers.

### `<WordWrap>`
- Default: `True`
- Type: `Boolean`
- Description: Wrap long lines in text previews. Toggle with `Alt+Z` while previewing; the choice is saved for subsequent previews and application restarts.
- Example:
  - `<WordWrap>False</WordWrap>` to disable word wrap.

### `<UseFormatDetector>`
- Default: `True`
- Type: `Boolean`
- Description: Enable format detection for the text viewer to improve syntax highlighting choice.
- Example:
  - `<UseFormatDetector>False</UseFormatDetector>`

### `<AllowDarkTheme>`
- Default: default theme behavior
- Type: `Boolean`
- Description: Allow dark theme usage in the text viewer when QuickLook is in dark mode. If disabled, light theme is used even when the theme would otherwise be dark.
- Example:
  - `<AllowDarkTheme>True</AllowDarkTheme>`

### `<FontFamily>`
- Default: default font of the current language
- Type: `String`
- Description: Allow setting of the font used in the text viewer.
- Example:
  - `<FontFamily>Cascadia Mono SemiLight</FontFamily>`

### `<FontSize>`
- Default: 14.0
- Type: `Double`
- Description: Allow setting of font size used in the text viewer.
- Example:
  - `<FontSize>13</FontSize>`

## Notes

- All option names are case-sensitive and stored as XML element names under `<Settings>`.
- Plugin option domain names correspond to config file names, e.g. `QuickLook.Plugin.ImageViewer` → `QuickLook.Plugin.ImageViewer.config`.
- `LastUpdateTicks`, `TriedUnblock`, and `AppUserModelShortcutProvisioned` are internal state values and generally do not need manual editing.
