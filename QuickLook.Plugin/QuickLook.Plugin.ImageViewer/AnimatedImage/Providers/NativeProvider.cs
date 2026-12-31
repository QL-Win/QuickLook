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
using QuickLook.Plugin.ImageViewer.Helpers;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace QuickLook.Plugin.ImageViewer.AnimatedImage.Providers;

internal class NativeProvider : AnimationProvider
{
    private const long ProgressiveJpegMinimumPixels = 8_000_000;
    private const long ThumbnailCacheBudgetBytes = 48L * 1024 * 1024;
    private static readonly object ThumbnailCacheLock = new();
    private static readonly Dictionary<string, BitmapSource> ThumbnailCache = new();
    private static readonly Queue<string> ThumbnailCacheOrder = new();
    private static long ThumbnailCacheBytes;

    public override bool DecodeFullResolutionFrame => false;

    public NativeProvider(Uri path, MetaProvider meta, ContextObject contextObject) : base(path, meta, contextObject)
    {
        Animator = new Int32AnimationUsingKeyFrames();
        Animator.KeyFrames.Add(new DiscreteInt32KeyFrame(0,
            KeyTime.FromTimeSpan(TimeSpan.Zero)));
    }

    public override Task<BitmapSource> GetThumbnail(Size renderSize)
    {
        var fullSize = Meta.GetSize();
        var decodeWidth =
            (int)Math.Round(Math.Min(Meta.GetSize().Width, Math.Max(1d, Math.Floor(renderSize.Width))));
        var decodeHeight =
            (int)Math.Round(Math.Min(Meta.GetSize().Height, Math.Max(1d, Math.Floor(renderSize.Height))));
        var orientation = Meta.GetOrientation();
        var rotate = ShouldRotate(orientation);

        return new Task<BitmapSource>(() =>
        {
            try
            {
                if (TryGetProgressiveJpegThumbnail(renderSize, orientation, out var fastThumbnail))
                    return fastThumbnail;

                var img = new BitmapImage();
                img.BeginInit();
                img.UriSource = Path;
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                // specific renderSize to avoid .net's double to int conversion
                img.DecodePixelWidth = rotate ? decodeHeight : decodeWidth;
                img.DecodePixelHeight = rotate ? decodeWidth : decodeHeight;
                img.EndInit();

                // Keep the bounded decode. Scaling it back to the original pixel dimensions here
                // forces WIC/WPF to materialize a full-size bitmap and defeats DecodePixelWidth.
                var rotated = ApplyTransformFromExif(img, orientation);

                ImageHelper.DpiHack(rotated);
                rotated.Freeze();

                return rotated;
            }
            // System.IO.IOException: Cannot read from the stream.
            // Inner Exception: COMException(0x88982F72): Failed to read from the stream.
            catch (IOException ioe) when (ioe.InnerException is COMException come)
            {
                // https://github.com/QL-Win/QuickLook/issues/1671
                // This error is caused by unsupported ColorContexts in Windows
                // Although can avoid color problems through `CreateOptions = BitmapCreateOptions.IgnoreColorProfile`
                // But it may cause color casts, so fallback to ImageMagick
                if (come.Message.Contains("0x88982F72"))
                {
                    var fallbackProvidor = new ImageMagickProvider(Path, Meta, ContextObject);
                    var task = fallbackProvidor.GetThumbnail(renderSize);

                    task.Start();
                    return task.Result;
                }
                ProcessHelper.WriteLog(ioe.ToString());
                return null;
            }
            catch (Exception e)
            {
                ProcessHelper.WriteLog(e.ToString());
                return null;
            }
        });
    }

    private bool TryGetProgressiveJpegThumbnail(
        Size renderSize,
        Orientation orientation,
        out BitmapSource bitmap)
    {
        bitmap = null;
        var extension = System.IO.Path.GetExtension(Path.LocalPath);
        if (!extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".jfif", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var fullSize = Meta.GetSize();
        if ((long)fullSize.Width * (long)fullSize.Height < ProgressiveJpegMinimumPixels
            || !IsProgressiveJpeg(Path.LocalPath))
        {
            return false;
        }

        var file = new FileInfo(Path.LocalPath);
        var key = $"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}|" +
                  $"{(int)renderSize.Width}x{(int)renderSize.Height}";
        lock (ThumbnailCacheLock)
        {
            if (ThumbnailCache.TryGetValue(key, out bitmap))
                return true;
        }

        try
        {
            var target = ShouldRotate(orientation)
                ? new Size(renderSize.Height, renderSize.Width)
                : renderSize;
            bitmap = ImageMagickProvider.DecodeJpegThumbnail(Path.LocalPath, target);
            if (bitmap == null)
                return false;

            var size = (long)bitmap.PixelWidth * bitmap.PixelHeight * 4L;
            lock (ThumbnailCacheLock)
            {
                if (!ThumbnailCache.ContainsKey(key))
                {
                    while (ThumbnailCache.Count > 0
                           && ThumbnailCacheBytes + size > ThumbnailCacheBudgetBytes)
                    {
                        var oldest = ThumbnailCacheOrder.Dequeue();
                        if (ThumbnailCache.TryGetValue(oldest, out var removed))
                        {
                            ThumbnailCache.Remove(oldest);
                            ThumbnailCacheBytes -= (long)removed.PixelWidth * removed.PixelHeight * 4L;
                        }
                    }
                    if (size <= ThumbnailCacheBudgetBytes)
                    {
                        ThumbnailCache[key] = bitmap;
                        ThumbnailCacheOrder.Enqueue(key);
                        ThumbnailCacheBytes += size;
                    }
                }
            }
            return true;
        }
        catch
        {
            bitmap = null;
            return false;
        }
    }

    private static bool IsProgressiveJpeg(string path)
    {
        try
        {
            var header = new byte[64 * 1024];
            int length;
            using (var stream = new FileStream(
                       path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                length = stream.Read(header, 0, header.Length);
            }
            if (length < 4 || header[0] != 0xFF || header[1] != 0xD8)
                return false;

            var position = 2;
            while (position + 3 < length)
            {
                if (header[position] != 0xFF)
                {
                    position++;
                    continue;
                }
                while (position < length && header[position] == 0xFF)
                    position++;
                if (position >= length)
                    return false;

                var marker = header[position++];
                if (marker is 0xD9 or 0xDA)
                    return false;
                if (marker == 0x01 || marker is >= 0xD0 and <= 0xD7 || marker == 0xD8)
                    continue;
                if (position + 1 >= length)
                    return false;

                var segmentLength = (header[position] << 8) | header[position + 1];
                if (segmentLength < 2)
                    return false;
                if (marker is 0xC2 or 0xC6 or 0xCA or 0xCE)
                    return true;
                position += segmentLength;
            }
        }
        catch
        {
            // A malformed header falls back to the normal WIC decoder and error handling.
        }
        return false;
    }

    public override Task<BitmapSource> GetRenderedFrame(int index)
    {
        var fullSize = Meta.GetSize();
        var rotate = ShouldRotate(Meta.GetOrientation());

        return new Task<BitmapSource>(() =>
        {
            try
            {
                var img = new BitmapImage();
                img.BeginInit();
                img.UriSource = Path;
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                img.DecodePixelWidth = (int)(rotate ? fullSize.Height : fullSize.Width);
                img.DecodePixelHeight = (int)(rotate ? fullSize.Width : fullSize.Height);
                img.EndInit();

                var img2 = ApplyTransformFromExif(img, Meta.GetOrientation());

                ImageHelper.DpiHack(img2);
                img2.Freeze();

                return img2;
            }
            // System.IO.IOException: Cannot read from the stream.
            // Inner Exception: COMException(0x88982F72): Failed to read from the stream.
            catch (IOException ioe) when (ioe.InnerException is COMException come)
            {
                // https://github.com/QL-Win/QuickLook/issues/1671
                // This error is caused by unsupported ColorContexts in Windows
                // Although can avoid color problems through `CreateOptions = BitmapCreateOptions.IgnoreColorProfile`
                // But it may cause color casts, so fallback to ImageMagick
                if (come.Message.Contains("0x88982F72"))
                {
                    var fallbackProvidor = new ImageMagickProvider(Path, Meta, ContextObject);
                    var task = fallbackProvidor.GetRenderedFrame(index);

                    task.Start();
                    return task.Result;
                }
                ProcessHelper.WriteLog(ioe.ToString());
                return null;
            }
            catch (Exception e)
            {
                ProcessHelper.WriteLog(e.ToString());
                return null;
            }
        });
    }

    private static bool ShouldRotate(Orientation orientation)
    {
        var rotate = false;
        switch (orientation)
        {
            case Orientation.LeftTop:
            case Orientation.RightTop:
            case Orientation.RightBottom:
            case Orientation.LeftBottom:
                rotate = true;
                break;
        }

        return rotate;
    }

    private static BitmapSource ApplyTransformFromExif(BitmapSource image, Orientation orientation)
    {
        return orientation switch
        {
            Orientation.Undefined or Orientation.TopLeft => image,
            Orientation.TopRight => new TransformedBitmap(image, new ScaleTransform(-1, 1, 0, 0)),
            Orientation.BottomRight => new TransformedBitmap(image, new RotateTransform(180)),
            Orientation.BottomLeft => new TransformedBitmap(image, new ScaleTransform(1, 1, 0, 0)),
            Orientation.LeftTop => new TransformedBitmap(
                new TransformedBitmap(image, new RotateTransform(90)),
                new ScaleTransform(-1, 1, 0, 0)),
            Orientation.RightTop => new TransformedBitmap(image, new RotateTransform(90)),
            Orientation.RightBottom => new TransformedBitmap(
                new TransformedBitmap(image, new RotateTransform(270)),
                new ScaleTransform(-1, 1, 0, 0)),
            Orientation.LeftBottom => new TransformedBitmap(image, new RotateTransform(270)),
            _ => image,
        };
    }

    public override void Dispose()
    {
    }
}
