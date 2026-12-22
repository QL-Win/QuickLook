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
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (CraftProvider.Supports(extension))
            return !Directory.Exists(path) && CraftProvider.HasPreview(path);

        return !Directory.Exists(path)
            && Path.GetExtension(path).ToLowerInvariant() is
                ".cdr" or ".fig" or ".kra" or ".pdn" or ".pip" or ".pix" or ".sketch" or ".xd" or ".xmind";
    }

    public void Prepare(string path, ContextObject context)
    {
        Handler.Prepare(path, context);
    }

    public void View(string path, ContextObject context)
    {
        _ip = new ImagePanel
        {
            ContextObject = context,
            SaveAsVisibility = Visibility.Visible,
            ReverseColorVisibility = Visibility.Visible,
            MetaIconVisibility = Visibility.Collapsed,
        };

        _ = Task.Run(() =>
        {
            using Stream imageData = Handler.ViewImage(path);

            if (imageData is null) { context.IsBusy = false; return; }

            BitmapImage bitmap = imageData.ReadAsBitmapImage();

            if (_ip is null) return;

            _ip.Dispatcher.Invoke(() =>
            {
                _ip.Source = bitmap;
                _ip.DoZoomToFit();
            });
            context.IsBusy = false;
            context.Title = $"{bitmap.PixelWidth}x{bitmap.PixelHeight}: {Path.GetFileName(path)}";
        });

        context.ViewerContent = _ip;
        context.Title = $"{Path.GetFileName(path)}";
    }

    public void Cleanup()
    {
        GC.SuppressFinalize(this);

        _ip = null;
    }
}
