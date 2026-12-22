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
using QuickLook.Plugin.HtmlViewer;
using System;
using System.IO;
using System.Windows;

namespace QuickLook.Plugin.MarkdownViewer;

public sealed class Plugin : IViewer
{
    private WebpagePanel _panel;

    public int Priority => 0;

    public void Init()
    {
    }

    public bool CanHandle(string path)
    {
        if (Directory.Exists(path))
            return false;

        var extension = Path.GetExtension(path).ToLowerInvariant();
        return extension is ".md" or ".markdown" or ".mdx" or ".mmd"
            or ".mkd" or ".mdwn" or ".mdown" or ".mdc"
            or ".qmd" or ".rmd" or ".rmarkdown" or ".apib" or ".mdtxt" or ".mdtext"
            || AsciiDocPanel.SupportsExtension(extension)
            || IpynbPanel.SupportsExtension(extension)
            || MermaidPanel.SupportsExtension(extension)
            || RstPanel.SupportsExtension(extension);
    }

    public void Prepare(string path, ContextObject context)
    {
        context.PreferredSize = new Size(1000, 600);
    }

    public void View(string path, ContextObject context)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (AsciiDocPanel.SupportsExtension(extension))
        {
            var panel = new AsciiDocPanel();
            panel.PreviewAsciiDoc(path);
            _panel = panel;
        }
        else if (IpynbPanel.SupportsExtension(extension))
        {
            var panel = new IpynbPanel();
            panel.PreviewIpynb(path);
            _panel = panel;
        }
        else if (MermaidPanel.SupportsExtension(extension))
        {
            var panel = new MermaidPanel();
            panel.PreviewMermaid(path);
            _panel = panel;
        }
        else if (RstPanel.SupportsExtension(extension))
        {
            var panel = new RstPanel();
            panel.PreviewRst(path);
            _panel = panel;
        }
        else
        {
            var panel = new MarkdownPanel();
            panel.PreviewMarkdown(path);
            _panel = panel;
        }

        context.ViewerContent = _panel;
        context.Title = Path.GetFileName(path);
        context.IsBusy = false;
    }

    public void Cleanup()
    {
        GC.SuppressFinalize(this);

        _panel?.Dispose();
        _panel = null;
    }
}
