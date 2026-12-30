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

using Microsoft.Web.WebView2.Core;
using QuickLook.Common.Helpers;
using QuickLook.Plugin.HtmlViewer;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UtfUnknown;

namespace QuickLook.Plugin.MarkdownViewer;

public class MarkdownPanel : WebpagePanel
{
    protected const string _resourcePrefix = "QuickLook.Plugin.MarkdownViewer.Resources.";
    protected internal static readonly Dictionary<string, byte[]> _resources = [];
    protected byte[] _homePage;

    static MarkdownPanel()
    {
        InitializeResources();
    }

    protected static void InitializeResources()
    {
        if (_resources.Any()) return;

        var assembly = Assembly.GetExecutingAssembly();

        foreach (var resourceName in assembly.GetManifestResourceNames())
        {
            if (!resourceName.StartsWith(_resourcePrefix)) continue;

            var relativePath = resourceName.Substring(_resourcePrefix.Length);
            if (relativePath.Equals("resources", StringComparison.OrdinalIgnoreCase)) continue;

            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream == null) continue;
            var memoryStream = new MemoryStream();
            stream.CopyTo(memoryStream);
            _resources.Add($"/{relativePath.Replace('\\', '/')}", memoryStream.ToArray());
        }
    }

    public void PreviewMarkdown(string path)
    {
        FallbackPath = Path.GetDirectoryName(path);

        var html = GenerateMarkdownHtml(path);
        byte[] bytes = Encoding.UTF8.GetBytes(html);
        _homePage = bytes;

        NavigateToUri(new Uri("file://quicklook/"));
    }

    protected string GenerateMarkdownHtml(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var result = CharsetDetector.DetectFromBytes(bytes);
        var encoding = result.Detected?.Encoding ?? Encoding.Default;
        string content = null;

        // Try strict UTF-8 when detection fails or ranks UTF-8 below another encoding.
        if (encoding != Encoding.UTF8 &&
            (result.Detected == null || result.Details?.Any(d => d.Encoding == Encoding.UTF8) == true))
        {
            try
            {
                content = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                // Fall back to the detected or system default encoding below.
            }
        }

        content ??= encoding.GetString(bytes);
        content = PrepareMarkdownContent(path, content);

        var template = ReadString("/md2html.html");

        // Support automatic RTL for markdown files
        bool isRtl = false;
        if (CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft)
        {
            string isSupportRTL = TranslationHelper.Get("IsSupportRTL",
                failsafe: bool.TrueString,
                domain: Assembly.GetExecutingAssembly().GetName().Name);

            if (bool.TrueString.Equals(isSupportRTL, StringComparison.OrdinalIgnoreCase))
                isRtl = true;
        }

        var tocShortcut = SettingHelper.Get("ToggleTocKey", "Ctrl+Shift+L", "QuickLook.Plugin.MarkdownViewer");

        // Base64 keeps the source intact through HTML parsing (entities, newlines,
        // and literal closing textarea tags would otherwise be altered or truncated)
        var contentBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(content));

        var html = template.Replace("{{rtl}}", isRtl ? "rtl" : "ltr")
                           .Replace("{{tocShortcut}}", tocShortcut)
                           .Replace("{{contentBase64}}", contentBase64);

        return html;
    }

    protected virtual string PrepareMarkdownContent(string path, string content)
    {
        var extension = Path.GetExtension(path);

        // .mmd is ambiguous: MultiMarkdown or Mermaid diagram source
        if (extension.Equals(".mmd", StringComparison.OrdinalIgnoreCase)
            && MermaidPanel.IsLikelyMermaidDocument(content))
            return MermaidPanel.WrapAsMermaidCodeFence(content);

        return content;
    }

    protected override void WebView_WebResourceRequested(object sender, CoreWebView2WebResourceRequestedEventArgs args)
    {
        Debug.WriteLine($"[{args.Request.Method}] {args.Request.Uri}");

        try
        {
            var requestedUri = new Uri(args.Request.Uri);

            if (requestedUri.Scheme == "file")
            {
                if (requestedUri.AbsolutePath == "/")
                {
                    var response = _webView.CoreWebView2.Environment.CreateWebResourceResponse(
                        new MemoryStream(_homePage), 200, "OK", MimeTypes.GetContentType(".html"));
                    args.Response = response;
                }
                else if (ContainsKey(requestedUri.AbsolutePath))
                {
                    var stream = ReadStream(requestedUri.AbsolutePath);
                    var response = _webView.CoreWebView2.Environment.CreateWebResourceResponse(
                        stream, 200, "OK", MimeTypes.GetContentType(Path.GetExtension(requestedUri.AbsolutePath)));
                    args.Response = response;
                }
                else
                {
                    // URL path is encoded, e.g. "%20" for spaces.
                    var unescapedAbsolutePath = Uri.UnescapeDataString(requestedUri.AbsolutePath);

                    // Convert URL path to Windows path format (e.g. "/C:/Users/..." -> "C:\Users\...")
                    var potentialAbsolutePath = unescapedAbsolutePath.TrimStart('/').Replace('/', '\\');

                    string localPath;
                    // Check if it is an absolute path (e.g. ![Alt](C:\Path\To\Image.png))
                    if (Path.IsPathRooted(potentialAbsolutePath) && File.Exists(potentialAbsolutePath))
                        localPath = potentialAbsolutePath;
                    else
                        // Treat as relative path (e.g. ![Alt](Image.png))
                        localPath = _fallbackPath + unescapedAbsolutePath.Replace('/', '\\');

                    if (File.Exists(localPath))
                    {
                        var fileStream = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        var response = _webView.CoreWebView2.Environment.CreateWebResourceResponse(
                            fileStream, 200, "OK", MimeTypes.GetContentType());
                        args.Response = response;
                    }
                }
            }
        }
        catch (Exception e)
        {
            // We don't need to feel burdened by any exceptions
            Debug.WriteLine(e);
        }
    }

    public static bool ContainsKey(string key)
    {
        return _resources.ContainsKey(key);
    }

    public static Stream ReadStream(string key)
    {
        byte[] bytes = _resources[key];
        return new MemoryStream(bytes);
    }

    public static string ReadString(string key)
    {
        using var reader = new StreamReader(ReadStream(key), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public new static class MimeTypes
    {
        public const string Html = "text/html";
        public const string JavaScript = "application/javascript";
        public const string Css = "text/css";
        public const string Binary = "application/octet-stream";

        public static string GetContentType(string extension = null) => $"Content-Type: {GetMimeType(extension)}";

        public static string GetMimeType(string extension = null) => extension?.ToLowerInvariant() switch
        {
            ".js" => JavaScript, // Only handle known extensions from resources
            ".css" => Css,
            ".html" => Html,
            _ => Binary,
        };
    }
}
