// Copyright © 2017-2026 QL-Win Contributors
//
// This file is part of QuickLook program.
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <http://www.gnu.org/licenses/>.

using QuickLook.Common.Plugin;
using QuickLook.Common.Plugin.MoreMenu;
using System.Collections.Generic;
using QuickLook.Plugin.AppViewer.InfoPanels;
using System;
using System.IO;
using System.Windows;

namespace QuickLook.Plugin.AppViewer;

public sealed partial class Plugin : IViewer, IMoreMenu
{
    private IAppInfoPanel _ip;
    private string _path;

    public int Priority => 0;

    public IEnumerable<IMenuItem> MenuItems => GetMenuItems();

    public void Init()
    {
    }

    public bool CanHandle(string path)
    {
        if (Directory.Exists(path))
            return false;

        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension == ".1")
            return path.EndsWith(".apk.1", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".hap.1", StringComparison.OrdinalIgnoreCase);

        return extension is ".apk" or ".aab" // Android
            or ".appx" or ".appxbundle" or ".msi" or ".msp" or ".msix" or ".msixbundle" // Windows
            or ".dmg" or ".ipa" // macOS and iOS
            or ".hap" // HarmonyOS
            or ".ddeb" or ".deb" or ".appimage" or ".rpm" // Linux
            or ".wgt" or ".wgtu" // UniApp
            or ".nupkg" or ".snupkg"; // NuGet
    }

    public void Prepare(string path, ContextObject context)
    {
        context.PreferredSize = Path.GetExtension(ConfirmPath(path)).ToLowerInvariant() switch
        {
            ".apk" or ".aab" => new Size { Width = 600, Height = 510 },
            ".ipa" => new Size { Width = 560, Height = 510 },
            ".hap" => new Size { Width = 560, Height = 500 },
            ".msi" or ".msp" => new Size { Width = 560, Height = 230 },
            ".msix" or ".msixbundle" or ".appx" or ".appxbundle" => new Size { Width = 560, Height = 328 },
            ".ddeb" or ".deb" => new Size { Width = 600, Height = 345 },
            ".dmg" => new Size { Width = 560, Height = 510 },
            ".appimage" => new Size { Width = 600, Height = 300 },
            ".rpm" => new Size { Width = 600, Height = 260 },
            ".wgt" or ".wgtu" => new Size { Width = 600, Height = 345 },
            ".nupkg" or ".snupkg" => new Size { Width = 700, Height = 580 },
            _ => throw new NotSupportedException("Extension is not supported."),
        };
        context.Title = string.Empty;
        context.TitlebarOverlap = false;
        context.TitlebarBlurVisibility = false;
        context.TitlebarColourVisibility = false;
        context.FullWindowDragging = true;
    }

    public void View(string path, ContextObject context)
    {
        _path = path;
        _ip = Path.GetExtension(ConfirmPath(path)).ToLowerInvariant() switch
        {
            ".apk" or ".aab" => new ApkInfoPanel(context),
            ".ipa" => new IpaInfoPanel(context),
            ".hap" => new HapInfoPanel(context),
            ".msi" => new MsiInfoPanel(context),
            ".msp" => new MspInfoPanel(context),
            ".msix" or ".msixbundle" or ".appx" or ".appxbundle" => new AppxInfoPanel(context),
            ".ddeb" or ".deb" => new DebInfoPanel(context),
            ".dmg" => new DmgInfoPanel(context),
            ".appimage" => new AppImageInfoPanel(context),
            ".rpm" => new RpmInfoPanel(context),
            ".wgt" or ".wgtu" => new WgtInfoPanel(context),
            ".nupkg" or ".snupkg" => new NugetInfoPanel(context),
            _ => throw new NotSupportedException("Extension is not supported."),
        };

        _ip.DisplayInfo(_path);
        _ip.Tag = context;

        context.ViewerContent = _ip;
    }

    public void Cleanup()
    {
        GC.SuppressFinalize(this);

        _ip = null;
    }

    internal static string ConfirmPath(string path)
    {
        if (Path.GetExtension(path) == ".1")
        {
            return path.Substring(0, path.Length - 2);
        }
        return path;
    }
}
