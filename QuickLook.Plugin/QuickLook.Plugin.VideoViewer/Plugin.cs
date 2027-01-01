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
using QuickLook.MediaInfo;
using QuickLook.MediaInfo.Core;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;

namespace QuickLook.Plugin.VideoViewer;

public sealed partial class Plugin : IViewer
{
    // VideoViewer has priority -3, so CanHandle runs on every previewed file.
    // Recognising the common extensions up front avoids opening MediaInfo on
    // .txt, .zip, .exe and company; anything else still goes through MediaInfo.
    private static readonly HashSet<string> _knownMediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".3g2", ".3gp", ".aac", ".ac3", ".aif", ".aiff", ".amr", ".ape", ".asf", ".au",
        ".avi", ".divx", ".dts", ".dvr-ms", ".f4v", ".flac", ".flv", ".it", ".m2t",
        ".m2ts", ".m2v", ".m4a", ".m4b", ".m4v", ".mka", ".mkv", ".mod", ".mov",
        ".mp3", ".mp4", ".mpe", ".mpeg", ".mpg", ".mts", ".mxf", ".oga", ".ogg",
        ".ogv", ".opus", ".rm", ".rmvb", ".s3m", ".ts", ".vob", ".wav", ".webm",
        ".wma", ".wmv", ".wv", ".wtv", ".xm", ".mid", ".midi",
    };

    private static readonly MediaInfoNative _mediaInfo;

    private ViewerPanel _vp;
    private string _path;
    private ContextObject _context;

    public int Priority => -3;

    static Plugin()
    {
        _mediaInfo = new(Path.Combine(
            Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location),
            Environment.Is64BitProcess ? @"runtimes\win-x64\native\" : @"runtimes\win-x86\native\"));
        _mediaInfo.Option("Cover_Data", "base64");
    }

    public void Init()
    {
        // Remove legacy LAV hardware acceleration settings
        // https://github.com/QL-Win/QuickLook/issues/1928
#if false
        QLVRegistry.Register();
#endif
    }

    public bool CanHandle(string path)
    {
        if (!Directory.Exists(path))
        {
            if (_knownMediaExtensions.Contains(Path.GetExtension(path)))
                return true;

            try
            {
                _mediaInfo.Open(path);
                string videoCodec = _mediaInfo.Get(StreamKind.Video, 0, "Format");
                string audioCodec = _mediaInfo.Get(StreamKind.Audio, 0, "Format");
                // Note MediaInfo.Close seems to close the dll and you have to re-create the MediaInfo
                //      object like in the static class constructor above. Any call to Get methods etc.
                //      will result in a "Unable to load MediaInfo library" error.
                // Ref: https://github.com/MediaArea/MediaInfoLib/blob/master/Source/MediaInfoDLL/MediaInfoDLL.cs
                // Pretty sure it doesn't leak when opening another file as the c++ code calls Close on Open
                // Ref: https://github.com/MediaArea/MediaInfoLib/blob/master/Source/MediaInfo/MediaInfo_Internal.cpp
                if (videoCodec == "Unable to load MediaInfo library") // should not happen
                {
                    return false;
                }
                if (!string.IsNullOrWhiteSpace(videoCodec) || !string.IsNullOrWhiteSpace(audioCodec))
                {
                    return true;
                }
            }
            catch
            {
                // return false;
            }
        }

        return false;
    }

    /// <summary>
    /// Configures the preview window, accounting for video dimensions and rotation.
    /// </summary>
    public void Prepare(string path, ContextObject context)
    {
        // CanHandle may have answered from the extension list without opening
        // MediaInfo: the window size, rotation and codec all come from it.
        _mediaInfo.Open(path);

        string videoCodec = _mediaInfo.Get(StreamKind.Video, 0, "Format");
        if (!string.IsNullOrWhiteSpace(videoCodec)) // video
        {
            int.TryParse(_mediaInfo.Get(StreamKind.Video, 0, "Width"), out var width);
            int.TryParse(_mediaInfo.Get(StreamKind.Video, 0, "Height"), out var height);
            // Parse "90.000" as 90 in every culture, avoiding 90000 (de-DE) or 0 (ru-RU).
            double.TryParse(_mediaInfo.Get(StreamKind.Video, 0, "Rotation"), NumberStyles.Float, CultureInfo.InvariantCulture, out var rotation);

            var windowSize = new Size
            {
                Width = Math.Max(100, width == 0 ? 1366 : width),
                Height = Math.Max(100, height == 0 ? 768 : height)
            };

            if (rotation % 180 != 0)
                windowSize = new Size(windowSize.Height, windowSize.Width);

            context.SetPreferredSizeFit(windowSize, 0.8);

            context.TitlebarAutoHide = true;
            context.Theme = Themes.Dark;
            context.TitlebarBlurVisibility = true;
        }
        else // audio
        {
            context.PreferredSize = new Size(500, 300);

            context.CanResize = false;
            context.TitlebarAutoHide = false;
            context.TitlebarBlurVisibility = false;
            context.TitlebarColourVisibility = false;
        }

        context.TitlebarOverlap = true;
    }

    public void View(string path, ContextObject context)
    {
        _path = path;
        _context = context;
        _vp = new ViewerPanel(context);

        context.ViewerContent = _vp;

        context.Title = $"{Path.GetFileName(path)}";

        _vp.LoadAndPlay(path, _mediaInfo);
    }

    public void Cleanup()
    {
        _vp?.Dispose();
        _vp = null;
        _path = null;
        _context = null;
    }
}
