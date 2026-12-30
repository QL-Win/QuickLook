# Contributing to QuickLook

Thanks for helping to improve QuickLook! This guide covers reporting problems, building the project and sending a pull request.

## Reporting bugs and suggesting features

- Search the [existing issues](https://github.com/QL-Win/QuickLook/issues) first.
- Use the bug report or feature request template. Issues that don't follow a template may be closed.
- Write in English.
- For bugs, include your Windows version, QuickLook version, where you installed it from (Microsoft Store, installer and so on) and the steps to reproduce. Attach screenshots and the log file if you can. See [where the user data is stored](https://github.com/QL-Win/QuickLook/wiki/Differences-Between-Distributions#user-data-location).

## Project layout

| Folder | Contents |
| --- | --- |
| `QuickLook` | Main application |
| `QuickLook.Common` | Code shared by the application and plugins |
| `QuickLook.Plugin` | Built-in viewer plugins |
| `QuickLook.Native` | Native C++ components |
| `QuickLook.Installer` | MSI installer (WiX) |
| `SDK` | SDKs and protocol documentation |
| `Scripts`, `Build` | Packaging scripts and assets |

## Building

You need Windows and:

- Visual Studio with the .NET desktop and C++ desktop workloads, including the v145 C++ toolset (Visual Studio 2026)
- The .NET Framework 4.6.2 targeting pack
- WiX Toolset v3, for the installer project
- Git

Fork the repository, then clone your fork with its full history and tags, which the packaging scripts use to work out the version:

```powershell
git clone https://github.com/<your-username>/QuickLook.git
cd QuickLook
```

Open `QuickLook.slnx` in Visual Studio, or build from a Developer PowerShell:

```powershell
msbuild /t:Restore /p:Configuration=Release QuickLook.slnx
msbuild /m /p:Configuration=Release QuickLook.slnx
```

## Making changes

1. Create a branch from `master`.
2. Keep each pull request focused on one change.
3. Follow the style of the surrounding code. The repository includes settings for CodeMaid (`CodeMaid.config`) and XAML Styler (`Settings.XamlStyler`).
4. Test your change by previewing the file types it affects.

## Translations

If you add or change text shown to users, update the `Translations.config` file of the application or plugin you changed. Every new string must be translated into **every supported language**. Missing translations are not accepted.

To improve existing translations, see the [translation guide](https://github.com/QL-Win/QuickLook/wiki/Translations).

## Commit messages

- Write the subject in the imperative mood, for example `Fix crash when previewing empty archives`.
- Do not end any line of the message with a period.

## Pull requests

Open your pull request against `master` and fill in the template:

- Describe the change and link the related issue.
- Confirm that you tested it and followed the code style.
- Update documentation and comments where needed.
- Add screenshots for visual changes.

## Plugins

New file formats can often be added as a separate plugin. See the [list of available plugins](https://github.com/QL-Win/QuickLook/wiki/Available-Plugins) and the [wiki](https://github.com/QL-Win/QuickLook/wiki) before adding one to this repository.

## License

QuickLook is released under [GPL-3.0](LICENSE-GPL.txt). Some folders, such as `QuickLook.Common` and `SDK`, have their own license file. By contributing, you agree that your work is provided under the license that applies to the files you change.
