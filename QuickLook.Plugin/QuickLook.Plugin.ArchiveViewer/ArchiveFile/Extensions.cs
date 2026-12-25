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

using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Media;

namespace QuickLook.Plugin.ArchiveViewer.ArchiveFile;

public static class Extensions
{
    /// <summary>
    ///     Returns the extension of an archive entry name without using System.IO.Path, which throws on
    ///     characters that are legal in archive entries but not in Windows paths (for example '&lt;' or '|').
    ///     The result has no leading dot. An empty string is returned when the name has no extension.
    /// </summary>
    public static string GetFileExtension(string fileName)
    {
        if (string.IsNullOrEmpty(fileName))
            return string.Empty;

        var separator = fileName.LastIndexOfAny(Separators);
        var dot = fileName.LastIndexOf('.');

        if (dot <= separator + 1 || dot >= fileName.Length - 1)
            return string.Empty;

        return fileName.Substring(dot + 1);
    }

    private static readonly char[] Separators = ['\\', '/'];

    /// <summary>
    ///     Makes an archive entry name safe to display in a single WPF row. Control characters and Unicode
    ///     line/paragraph separators would otherwise break the row layout, and bidirectional marks and
    ///     override/isolate characters can be used to spoof a file extension (for example
    ///     "photo\u202Egnp.exe" appearing as a PNG image). The stored entry key is not changed.
    /// </summary>
    public static string ToDisplayName(string name)
    {
        if (string.IsNullOrEmpty(name))
            return name ?? string.Empty;

        if (!NeedsSanitizing(name))
            return name;

        var builder = new StringBuilder(name.Length);

        foreach (var c in name)
            builder.Append(NeedsSanitizing(c) ? '\uFFFD' : c);

        return builder.ToString();
    }

    private static bool NeedsSanitizing(string name)
    {
        foreach (var c in name)
        {
            if (NeedsSanitizing(c))
                return true;
        }

        return false;
    }

    private static bool NeedsSanitizing(char c)
    {
        return char.IsControl(c)
            || c == '\u2028'
            || c == '\u2029'
            || c == '\u061C'
            || c == '\u200E'
            || c == '\u200F'
            || c == '\uFEFF'
            || (c >= '\u202A' && c <= '\u202E')
            || (c >= '\u2066' && c <= '\u2069');
    }

    public static void ForEach<T>(this IEnumerable<T> enumeration, Action<T> action)
    {
        foreach (var item in enumeration)
            action(item);
    }

    public static T GetDescendantByType<T>(this Visual element) where T : class
    {
        if (element == null)
            return default;
        if (element.GetType() == typeof(T))
            return element as T;

        T foundElement = null;
        (element as FrameworkElement)?.ApplyTemplate();

        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
        {
            var visual = VisualTreeHelper.GetChild(element, i) as Visual;
            foundElement = visual.GetDescendantByType<T>();
            if (foundElement != null)
                break;
        }

        return foundElement;
    }
}
