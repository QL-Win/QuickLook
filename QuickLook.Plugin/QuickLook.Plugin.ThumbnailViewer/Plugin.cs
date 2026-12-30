// Copyright © 2017-2027 QL-Win Contributors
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
using QuickLook.Plugin.ImageViewer;
using QuickLook.Plugin.ThumbnailViewer.Providors;
using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;

namespace QuickLook.Plugin.ThumbnailViewer;

public sealed class Plugin : IViewer
{
    private ImagePanel _ip;

    public int Priority => 0;

    public void Init()
    {
    }

    public bool CanHandle(string path)
    {
        if (Directory.Exists(path))
            return false;

        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension == ".pld")
            return PldProvider.HasPreview(path);
        if (CraftProvider.Supports(extension))
            return CraftProvider.HasPreview(path);

        return extension is ".cdr" or ".fig" or ".kra" or ".pdn" or ".pip" or ".pix" or ".sketch" or ".xd" or ".xmind";
    }

    public void Prepare(string path, ContextObject context)
    {
        Handler.Prepare(path, context);
    }

    public void View(string path, ContextObject context)
    {
        var panel = new ImagePanel
        {
            ContextObject = context,
            SaveAsVisibility = Visibility.Visible,
            ReverseColorVisibility = Visibility.Visible,
            MetaIconVisibility = Visibility.Collapsed,
        };

        _ip = panel;
        context.ViewerContent = panel;
        context.Title = Path.GetFileName(path);

        _ = Task.Run(() =>
        {
            BitmapImage bitmap = null;
            try
            {
                using Stream imageData = Handler.ViewImage(path);
                bitmap = imageData?.ReadAsBitmapImage();
            }
            catch (Exception ex)
            {
                ProcessHelper.WriteLog(ex.ToString());
            }

            panel.Dispatcher.InvokeAsync(() =>
            {
                // The window may already be displaying another file.
                if (_ip != panel) return;

                context.IsBusy = false;
                if (bitmap == null)
                {
                    context.ViewerContent = Path.GetFileName(path);
                    return;
                }

                panel.Source = bitmap;
                panel.DoZoomToFit();
                context.Title = $"{bitmap.PixelWidth}x{bitmap.PixelHeight}: {Path.GetFileName(path)}";
            });
        });
    }

    public void Cleanup()
    {
        GC.SuppressFinalize(this);

        _ip = null;
    }
}
