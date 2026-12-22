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
using System.Globalization;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace QuickLook.Plugin.PDFViewer;

internal class AsyncPageToThumbnailConverter : IMultiValueConverter
{
    // Lazy so startup warmup can JIT Convert without constructing a thread-affine BitmapImage.
    // Freeze makes the placeholder usable from the UI thread and from Task.Run.
    private static readonly Lazy<BitmapImage> LoadingImage = new(static () =>
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.UriSource = new Uri("pack://application:,,,/QuickLook.Plugin.PdfViewer;component/Resources/loading.png");
        image.EndInit();
        image.Freeze();
        return image;
    });

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 3)
            throw new Exception("PageIdToImageConverter");

        if (values[0] is not PdfDocumentWrapper handle) return null;

        var pageId = (int)values[1];
        if (pageId < 0) return null;

        if (values[2] is not UserControl thisPdfViewer) return null;

        var task = Task.Run(() =>
        {
            try
            {
                if (handle is null || thisPdfViewer is null) return LoadingImage.Value;
                return thisPdfViewer.Dispatcher.Invoke(() =>
                {
                    return handle.RenderThumbnail(pageId);
                });
            }
            catch (Exception)
            {
                return LoadingImage.Value;
            }
        });

        return new NotifyTaskCompletion<BitmapSource>(task, LoadingImage.Value);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}
