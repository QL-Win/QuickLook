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

using QuickLook.Plugin.ImageViewer.Webview.Lottie;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;

namespace QuickLook.Plugin.ImageViewer.Webview.Tgs;

public class TgsMetaProvider(string path) : IWebMetaProvider
{
    private readonly string _path = path;
    private Size _size = Size.Empty;

    public Size GetSize()
    {
        if (_size != Size.Empty)
        {
            return _size;
        }

        if (!File.Exists(_path))
        {
            return _size;
        }

        try
        {
            var jsonString = TgsExtractor.GetJsonContent(_path);
            var jsonLottie = LottieParser.Parse<Dictionary<string, object>>(jsonString);
            var culture = CultureInfo.InvariantCulture;

            if (jsonLottie.TryGetValue("w", out var w)
             && jsonLottie.TryGetValue("h", out var h)
             && double.TryParse(Convert.ToString(w, culture), NumberStyles.Float, culture, out double width)
             && double.TryParse(Convert.ToString(h, culture), NumberStyles.Float, culture, out double height))
            {
                return _size = new Size(width, height);
            }
        }
        catch
        {
            // That's fine, just return the default size.
        }

        return new Size(800, 600);
    }
}
