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

using QuickLook.Common.Helpers;
using QuickLook.Common.Plugin;
using QuickLook.Plugin.ImageViewer.Webview.Drawio;
using QuickLook.Plugin.ImageViewer.Webview.Excalidraw;
using QuickLook.Plugin.ImageViewer.Webview.Graphviz;
using QuickLook.Plugin.ImageViewer.Webview.Lottie;
using QuickLook.Plugin.ImageViewer.Webview.PlantUml;
using QuickLook.Plugin.ImageViewer.Webview.SolidWorks;
using QuickLook.Plugin.ImageViewer.Webview.Svg;
using QuickLook.Plugin.ImageViewer.Webview.Svga;
using QuickLook.Plugin.ImageViewer.Webview.Tgs;
using System;
using System.IO;
using System.Windows;

namespace QuickLook.Plugin.ImageViewer.Webview;

internal static class WebHandler
{
    public static bool TryCanHandle(string path, string ext)
    {
        if (path.EndsWith(".lottie.json", StringComparison.OrdinalIgnoreCase))
            return true;

        return ext switch
        {
            ".svg" => SettingHelper.Get("RenderSvgWeb", true, "QuickLook.Plugin.ImageViewer"),
            ".tgs" => TgsDetector.IsValidFile(path), // Check for TGS files
            ".json" => LottieDetector.IsVaildFile(path), // Check for Lottie files
            _ => IsWebExtension(ext),
        };
    }

    private static bool IsWebExtension(string ext) => ext is
        ".svg" or ".svga" or ".lottie" or ".tgs" or ".json"
        or ".gv" or ".dot" or ".pu" or ".puml" or ".plantuml" or ".wsd" or ".iuml"
        or ".drawio" or ".dio" or ".excalidraw" or ".slddrw";

    public static bool TryPrepare(string path, ContextObject context, out IWebMetaProvider metaWeb)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();

        if (IsWebExtension(ext))
        {
            if (ext == ".svg")
            {
                if (!SettingHelper.Get("RenderSvgWeb", true, "QuickLook.Plugin.ImageViewer"))
                {
                    metaWeb = null;
                    return false;
                }
            }

            metaWeb = ext switch
            {
                ".svg" => new SvgMetaProvider(path),
                ".slddrw" => new DrawingMetaProvider(),
                ".svga" => new SvgaMetaProvider(path),
                ".lottie" or ".json" => new LottieMetaProvider(path),
                ".tgs" => new TgsMetaProvider(path),
                ".gv" or ".dot" => new GvMetaProvider(),
                ".pu" or ".puml" or ".plantuml" or ".wsd" or ".iuml" => new PuMetaProvider(),
                ".drawio" or ".dio" => new DrawioMetaProvider(),
                ".excalidraw" => new ExcalidrawMetaProvider(),
                _ => throw new NotSupportedException($"Unsupported file type: {ext}")
            };
            var sizeSvg = metaWeb.GetSize();

            if (metaWeb is DrawingMetaProvider)
                context.SetPreferredSizeFit(new Size(1400, 1000), 0.8d);
            else if (!sizeSvg.IsEmpty)
                context.SetPreferredSizeFit(sizeSvg, 0.8d);
            else
                context.PreferredSize = new Size(800, 600);

            return true;
        }

        metaWeb = null;
        return false;
    }

    public static bool TryView(string path, string ext, ContextObject context, IWebMetaProvider metaWeb, out IWebImagePanel ipWeb)
    {
        if (IsWebExtension(ext))
        {
            if (ext == ".svg")
            {
                if (!SettingHelper.Get("RenderSvgWeb", true, "QuickLook.Plugin.ImageViewer"))
                {
                    ipWeb = null;
                    return false;
                }
            }

            ipWeb = ext switch
            {
                ".svg" => new SvgImagePanel(),
                ".slddrw" => new DrawingPanel(context),
                ".svga" => new SvgaImagePanel(metaWeb),
                ".lottie" or ".json" => new LottieImagePanel(),
                ".tgs" => new TgsImagePanel(),
                ".gv" or ".dot" => new GvImagePanel(),
                ".pu" or ".puml" or ".plantuml" or ".wsd" or ".iuml" => new PuImagePanel(),
                ".drawio" or ".dio" => new DrawioImagePanel(),
                ".excalidraw" => new ExcalidrawImagePanel(),
                _ => throw new NotSupportedException($"Unsupported file type: {ext}")
            };

            ipWeb.Preview(path);

            var sizeSvg = metaWeb.GetSize();

            context.ViewerContent = ipWeb;
            context.Title = sizeSvg.IsEmpty
                ? $"{Path.GetFileName(path)}"
                : $"{sizeSvg.Width}×{sizeSvg.Height}: {Path.GetFileName(path)}";

            if (!ipWeb.ManagesBusyState)
                context.IsBusy = false;
            return true;
        }

        ipWeb = null;
        return false;
    }
}
