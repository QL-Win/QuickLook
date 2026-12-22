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
using QuickLook.Plugin.ImageViewer.Webview.Svg;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace QuickLook.Plugin.ImageViewer.Webview.SolidWorks;

internal sealed class DrawingMetaProvider : IWebMetaProvider
{
    public Size GetSize() => Size.Empty;
}

internal sealed class DrawingPanel(ContextObject context) : DockPanel, IWebImagePanel
{
    private readonly SheetViewer _viewer = new();
    private CancellationTokenSource _loading;

    public bool ManagesBusyState => true;

    public async void Preview(string path)
    {
        Children.Add(_viewer);
        _loading = new CancellationTokenSource();
        var token = _loading.Token;
        try
        {
            var sheets = await Task.Run(() => new Drawing(token).Read(path), token);
            if (token.IsCancellationRequested)
                return;
            var active = sheets.FirstOrDefault(s => s.Active) ?? sheets[0];
            var choices = new List<(string Name, Drawing.Sheet Sheet)>();
            foreach (var sheet in sheets)
            {
                if (sheet.SavedPreview == null)
                    choices.Add((sheet.Name, sheet));
                else
                {
                    choices.Add(($"{sheet.Name} (PNG)", sheet.SavedPreview));
                    choices.Add(($"{sheet.Name} (SVG)", sheet));
                }
            }
            active = active.SavedPreview ?? active;
            if (choices.Count > 1)
            {
                var selector = new ComboBox
                {
                    ItemsSource = choices.Select(c => c.Name).ToArray(),
                    SelectedIndex = choices.FindIndex(c => c.Sheet == active),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(4),
                    MinWidth = 150
                };
                SetDock(selector, Dock.Bottom);
                selector.SelectionChanged += async (_, _) =>
                {
                    if (_loading == null || selector.SelectedIndex < 0)
                        return;
                    _loading.Cancel();
                    _loading.Dispose();
                    _loading = new CancellationTokenSource();
                    await ShowSheet(choices[selector.SelectedIndex].Sheet, _loading.Token);
                };
                Children.Insert(0, selector);
            }
            await ShowSheet(active, token);
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
                ShowError(ex);
        }
    }

    private async Task ShowSheet(Drawing.Sheet sheet, CancellationToken token)
    {
        try
        {
            context.IsBusy = true;
            string svg = await Task.Run(() => Drawing.ToSvg(sheet, token), token);
            if (token.IsCancellationRequested)
                return;
            _viewer.Show(svg);
            context.IsBusy = false;
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
                ShowError(ex);
        }
    }

    private void ShowError(Exception error)
    {
        System.Diagnostics.Debug.WriteLine(error);
        Children.Clear();
        Children.Add(new TextBlock
        {
            Text = TranslationHelper.Get("SW_PreviewFailed", Path.Combine(
                Path.GetDirectoryName(typeof(DrawingPanel).Assembly.Location), "Translations.config")),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(20)
        });
        context.IsBusy = false;
    }

    public void Dispose()
    {
        _loading?.Cancel();
        _loading?.Dispose();
        _loading = null;
        _viewer.Dispose();
    }

    // Stream the SVG as a message once the viewer is ready. No intermediate file
    // or script access to the drawing's directory is needed.
    private sealed class SheetViewer : SvgImagePanel
    {
        private string _pending;
        private bool _ready;

        public void Show(string svg)
        {
            if (_webView == null)
                return;
            if (_ready)
            {
                _webView.CoreWebView2.PostWebMessageAsString(svg);
                return;
            }
            _pending = svg;
            if (_homePage != null)
                return;
            _homePage = _resources["/svg2html.html"];
            _webView.NavigationCompleted += (_, e) =>
            {
                if (!e.IsSuccess || _webView == null || _pending == null)
                    return;
                _ready = true;
                _webView.CoreWebView2.PostWebMessageAsString(_pending);
                _pending = null;
            };
            // Legacy .NET URI parsing treats a file URI's query as part of the path.
            NavigateToUri(new Uri("file://quicklook-drawing/"));
        }
    }
}
