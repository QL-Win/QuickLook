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

using MsgReader;
using QuickLook.Common.Plugin;
using QuickLook.Plugin.HtmlViewer;
using System;
using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Threading;

namespace QuickLook.Plugin.MailViewer;

public sealed class Plugin : IViewer
{
    private WebpagePanel _panel;
    private string _tmpDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());

    public int Priority => 0;

    public void Init()
    {
    }

    public bool CanHandle(string path)
    {
        return !Directory.Exists(path) && Path.GetExtension(path).ToLowerInvariant() is ".eml" or ".msg" or ".wdseml";
    }

    public void Prepare(string path, ContextObject context)
    {
        context.PreferredSize = new Size { Width = 1000, Height = 600 };
    }

    public void View(string path, ContextObject context)
    {
        _panel = new WebpagePanel();
        context.ViewerContent = _panel;
        context.Title = Path.GetFileName(path);

        if (path.EndsWith(".wdseml", StringComparison.OrdinalIgnoreCase))
            _panel.NavigateToHtml(ReadThunderbirdMessage(path));
        else
            _panel.NavigateToFile(ExtractMailBody(path));

        _panel.Dispatcher.Invoke(() => { context.IsBusy = false; }, DispatcherPriority.Loaded);
    }

    public void Cleanup()
    {
        GC.SuppressFinalize(this);

        _panel?.Dispose();
        _panel = null;

        if (Directory.Exists(_tmpDir))
            Directory.Delete(_tmpDir, true);
    }

    private static string ReadThunderbirdMessage(string path)
    {
        using var message = new MemoryStream();
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            file.CopyTo(message);

        message.Position = 0;
        var parts = new Reader().ExtractToStream(message, hyperlinks: true);
        try
        {
            if (parts.Count == 0)
                throw new InvalidDataException();

            using var reader = new StreamReader(parts[0]);
            var body = reader.ReadToEnd();
            // MsgReader returns plain text for messages without an HTML body.
            if (!body.TrimStart().StartsWith("<", StringComparison.Ordinal))
                body = $"<pre style=\"white-space:pre-wrap\">{WebUtility.HtmlEncode(body)}</pre>";

            // MsgReader's header uses default text colors on a transparent background.
            return "<style>:where(body){background-color:white;color:black;color-scheme:light}</style>" + body;
        }
        finally
        {
            foreach (var part in parts)
                part.Dispose();
        }
    }

    private string ExtractMailBody(string path)
    {
        _tmpDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(_tmpDir);

        var msg = new Reader();

        var files = msg.ExtractToFolder(path, _tmpDir, ReaderHyperLinks.Both);

        if (files.Length > 0 && !string.IsNullOrEmpty(files[0]))
            return files[0];

        throw new Exception($"{path} is not a valid msg file.");
    }
}
