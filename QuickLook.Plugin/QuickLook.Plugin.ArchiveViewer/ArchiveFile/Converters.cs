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

using QuickLook.Common.ExtensionMethods;
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace QuickLook.Plugin.ArchiveViewer.ArchiveFile;

public sealed class Percent100ToVisibilityVisibleConverter : DependencyObject, IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        value ??= 0;

        var percent = (double)value;
        return Math.Abs(percent - 100) < 0.00001 ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetTypes, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}

public sealed class Percent100ToVisibilityCollapsedConverter : DependencyObject, IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        value ??= 0;

        var percent = (double)value;
        return Math.Abs(percent - 100) < 0.00001 ? Visibility.Collapsed : Visibility.Visible;
    }

    public object ConvertBack(object value, Type targetTypes, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}

public sealed class LevelToIndentConverter : DependencyObject, IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values[0] == DependencyProperty.UnsetValue)
            values[0] = 1;

        var level = (int)values[0];
        var indent = (double)values[1];
        return indent * level;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}

public sealed class LevelToBooleanConverter : DependencyObject, IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var level = (int)value;

        return level < 2;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}

public sealed class BooleanToAsteriskConverter : DependencyObject, IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var b = (bool)value;

        return b ? "*" : string.Empty;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}

public sealed class SizePrettyPrintConverter : DependencyObject, IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var size = values.Length > 0 && values[0] is ulong value ? value : 0UL;
        var isFolder = values.Length > 1 && values[1] is bool folder && folder;
        var hasChildren = values.Length > 2 && values[2] is int count && count > 0;

        // Folders show the total size of their children once it is known; only a truly empty folder
        // has no row size (a folder containing only 0-byte files shows "0 bytes").
        if (isFolder && size == 0 && !hasChildren)
            return string.Empty;

        var clamped = size > (ulong)long.MaxValue ? long.MaxValue : (long)size;
        return clamped.ToPrettySize(2);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}

public sealed class DatePrintConverter : DependencyObject, IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var date = values.Length > 0 && values[0] is DateTime value ? value : default;

        // Archives do not always store a modified time for implicit folders; show nothing instead of
        // the unhelpful 01/01/0001 date.
        return date == default ? string.Empty : date.ToString(CultureInfo.CurrentCulture);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}

/// <summary>
///     Shows the file type of an archive entry: the extension for files (for example "TXT" or "PNG")
///     and a localized "Folder" label for folders. It never calls System.IO.Path on archive names because
///     archives may legally contain characters that are invalid in Windows paths.
/// </summary>
public sealed class ArchiveEntryTypeConverter : DependencyObject, IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var name = values.Length > 0 ? values[0] as string : null;
        var isFolder = values.Length > 1 && values[1] is bool folder && folder;

        if (isFolder)
            return ArchiveTranslation.Get("Archive_Folder", "Folder");

        var extension = Extensions.GetFileExtension(name);

        return string.IsNullOrEmpty(extension)
            ? ArchiveTranslation.Get("Archive_File", "File")
            : extension.ToUpperInvariant();
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}

public sealed class FileExtToIconConverter : DependencyObject, IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var name = values.Length > 0 ? values[0] as string : null;
        var isFolder = values.Length > 1 && values[1] is bool folder && folder;

        try
        {
            var result = isFolder
                ? IconManager.FindIconForDir(false)
                : IconManager.FindIconForFilename(name, false);

            return result is ImageSource img ? img : DependencyProperty.UnsetValue;
        }
        catch (Exception)
        {
            // An icon lookup must never break the archive listing.
            return DependencyProperty.UnsetValue;
        }
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}
