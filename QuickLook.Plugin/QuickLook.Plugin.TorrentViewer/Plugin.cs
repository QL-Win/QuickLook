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
using System;
using System.IO;
using System.Windows;

namespace QuickLook.Plugin.TorrentViewer;

public sealed class Plugin : IViewer
{
    TorrentInfoPanel _panel;

    public int Priority => 0;

    public void Init()
    {
    }

    public bool CanHandle(string path)
    {
        return !Directory.Exists(path)
            && path.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase);
    }

    public void Prepare(string path, ContextObject context)
    {
        context.PreferredSize = new Size { Width = 840, Height = 600 };
    }

    public void View(string path, ContextObject context)
    {
        context.IsBusy = true;
        try
        {
            _panel = new TorrentInfoPanel();
            _panel.Load(path);
            context.ViewerContent = _panel;
            context.Title = Path.GetFileName(path);
        }
        finally
        {
            context.IsBusy = false;
        }
    }

    public void Cleanup()
    {
        _panel?.Dispose();
        _panel = null;
    }
}
