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
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;

namespace QuickLook.Plugin.VideoViewer;

internal sealed class RawYuvProbe
{
    private static readonly (int Width, int Height)[] Sizes =
    [
        (1920, 1080), (1280, 720), (3840, 2160), (2560, 1440), (4096, 2160),
        (960, 540), (720, 576), (720, 480), (640, 480), (640, 360), (320, 240),
        (1080, 1920), (720, 1280), (2160, 3840)
    ];

    public int Width { get; private set; }
    public int Height { get; private set; }
    public YuvPixelFormat Pixel { get; private set; }
    public string Strides { get; } = "";
    public YuvMatrix Matrix { get; }
    public bool FullRange { get; }
    public double? Fps { get; }
    public long Length { get; private set; }
    public string Warning { get; private set; }

    public RawYuvProbe(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        var size = Regex.Match(name, @"(?<!\d)(\d+)[x×](\d+)(?!\d)");
        if (size.Success)
        {
            int.TryParse(size.Groups[1].Value, out int width);
            int.TryParse(size.Groups[2].Value, out int height);
            Width = width;
            Height = height;
            if (!RawYuvFormat.ValidSize(width, height))
                Warning = "Size";
        }

        var layout = Regex.Match(name, @"(?<![a-z0-9])(?:yuv\d|i[04]\d|iyuv|yv12|nv\d|p[024]\d|yuyv|yuy2|uyvy|vyuy|yvyu|gray|ayuv|vuya|xv\d|y[248]\d*)[a-z0-9]*");
        if (layout.Success)
        {
            Pixel = YuvPixelFormat.Find(layout.Value);
            if (Pixel == null)
                Warning = "Unsupported";
        }

        var stride = Regex.Match(name, @"(?:stride|pitch)[=_-]?(\d+(?:[,-]\d+)*)");
        if (stride.Success)
            Strides = stride.Groups[1].Value.Replace('-', ',');
        Matrix = name.Contains("bt2020") ? YuvMatrix.Bt2020 : name.Contains("bt601") ? YuvMatrix.Bt601 : YuvMatrix.Bt709;
        FullRange = Regex.IsMatch(name, @"(?<![a-z0-9])full(?:range)?(?![a-z0-9])");

        var rate = Regex.Match(name, @"(?<!\d)(\d+(?:[.,]\d+)?)fps(?![a-z0-9])");
        if (rate.Success)
        {
            if (TryParseRate(rate.Groups[1].Value, out double fps))
                Fps = fps;
            else
                Warning ??= "Rate";
        }
    }

    public static bool TryParseRate(string text, out double fps) =>
        double.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out fps) && fps > 0 && fps <= 1000;

    public void Detect(FileStream stream, CancellationToken token)
    {
        Length = stream.Length;
        if (Warning is "Size" or "Unsupported" || (Width > 0 && Pixel != null))
            return;

        RawYuvFormat best = null;
        double first = double.NegativeInfinity, second = double.NegativeInfinity;
        var sizes = Width > 0 ? [(Width, Height)] : Sizes;
        var buffer = new byte[4096];
        var luma = new byte[129];
        bool confident = false;
        int count = (int)Math.Min(Length, 4096);
        int even = 0, odd = 0, paddingChanges = 0;
        for (int strip = 0; strip < 16; strip++)
        {
            stream.Position = ((Length - count) / 16 * strip) & ~3L;
            RawYuvReader.ReadFully(stream, buffer, count, token);
            for (int i = 0; i + 1 < count; i += 2)
            {
                even |= buffer[i];
                odd |= buffer[i + 1];
                if ((i & 2) != 0)
                    paddingChanges |= buffer[i + 1] ^ buffer[3];
            }
        }

        foreach (var pixel in YuvPixelFormat.All)
        {
            if (Pixel != null ? Pixel != pixel : !Candidate(pixel, even, odd, paddingChanges))
                continue;

            foreach (var (w, h) in sizes)
            {
                var format = RawYuvFormat.Create(w, h, pixel, Strides);
                if (format == null || Length < format.FrameBytes || Length % format.FrameBytes != 0)
                    continue;

                double evidence = Score(stream, format, buffer, luma, token);
                // Gray can fit the luma portion of a color sequence at many sizes.
                // Prefer a coherent color interpretation when both are plausible.
                double score = evidence - (Pixel == null && pixel.Gray ? 0.20 : 0);
                if (score > first)
                {
                    second = first;
                    first = score;
                    best = format;
                    confident = evidence >= 0.005;
                }
                else
                    second = Math.Max(second, score);
            }
        }

        if (best != null)
        {
            Width = best.Width;
            Height = best.Height;
            Pixel = best.Pixel;
        }
        if (!confident || first - second < 0.01)
            Warning ??= "Check";
    }

    private static bool Candidate(YuvPixelFormat pixel, int even, int odd, int paddingChanges)
    {
        if (pixel.BitPacked)
            return (paddingChanges & (pixel.BigEndian ? 3 : 192)) == 0;

        int hi = pixel.BigEndian ? even : odd;
        int lo = pixel.BigEndian ? odd : even;
        if (pixel.Bytes == 1)
            return even > 15 && odd > 15 && (even & 15) != 0 && (odd & 15) != 0;

        int word = hi << 8 | lo;
        if (pixel.Shift != 0)
            return (word & ((1 << pixel.Shift) - 1)) == 0 && (pixel.Shift == 6 || (word & 48) != 0);
        if (pixel.Bits < 16)
            return word < (1 << pixel.Bits) && word >= (1 << (pixel.Bits - 2));

        return hi > 15 && lo > 15 && (lo & 15) != 0 && (hi & 15) != 0;
    }

    private static double Score(FileStream stream, RawYuvFormat format, byte[] buffer, byte[] luma, CancellationToken token)
    {
        var pixel = format.Pixel;
        if (format.ChromaWidth < 4 || format.ChromaHeight < 2)
            return 0;

        int maximum = (1 << pixel.Bits) - 1;
        int scale = 1 << (pixel.Bits - 8);
        int n = Math.Min(128, format.ChromaWidth - 2);
        double aligned = 0, shifted = 0, horizontal = 0, excess = 0;
        const int rows = 8;
        // Read matching strips from all components. Wrong layouts often turn adjacent
        // rows into unrelated samples or pair luma with implausible chroma.
        for (int i = 0; i < rows; i++)
        {
            int row = (2 * i + 1) * (format.ChromaHeight - 1) / (2 * rows);
            int col = (i * 5 % rows) * (format.ChromaWidth - n - 2) / (rows - 1);
            int components = pixel.Gray ? 1 : 3;
            for (int component = 0; component < components; component++)
            {
                var (offset, stride) = component == 0 ? format.Y : component == 1 ? format.U : format.V;
                int dx = component == 0 ? pixel.SubX : 1;
                int dy = component == 0 ? pixel.SubY : 1;
                int step = component == 0 ? format.YStep : format.CStep;
                int bytes = (n + 1) * dx * step + (pixel.BitPacked ? 4 : pixel.Bytes);
                int start = offset + row * dy * stride + col * dx * step;
                token.ThrowIfCancellationRequested();
                stream.Position = start;
                RawYuvReader.ReadFully(stream, buffer, bytes, token);
                stream.Position = start + stride;
                RawYuvReader.ReadFully(stream, buffer, bytes, token, bytes);

                int Sample(int k)
                {
                    if (pixel.BitPacked)
                    {
                        RawYuvReader.Unpack30(buffer, k, pixel.BigEndian, out int y, out int u, out int v);
                        return component == 0 ? y : component == 1 ? u : v;
                    }
                    return pixel.Bytes == 1 ? buffer[k] :
                        (pixel.BigEndian ? buffer[k] << 8 | buffer[k + 1] : buffer[k] | buffer[k + 1] << 8) >> pixel.Shift;
                }
                for (int x = 1; x <= n; x++)
                {
                    int k = x * step * dx;
                    int a = Sample(k), b = Sample(bytes + k);
                    if ((a | b) > maximum)
                        return double.NegativeInfinity;
                    aligned += Math.Abs(a - b);
                    shifted += (Math.Abs(a - Sample(bytes + k - step)) + Math.Abs(a - Sample(bytes + k + step))) * 0.5;
                    horizontal += Math.Abs(a - Sample(k - step));
                    if (component == 0)
                        luma[x] = (byte)(a / scale);
                    else
                    {
                        double y = luma[x];
                        double channel = y + (a / (double)scale - 128) * (component == 1 ? 1.8 : 1.5);
                        excess += Math.Max(0, Math.Max(-channel, channel - 255));
                    }
                }
            }
        }

        double variation = (horizontal + aligned) / (rows * n * (double)maximum);
        double continuity = (shifted - aligned) / (shifted + 1);
        return 0.2 * continuity - variation - excess / (rows * n * 64)
            - (pixel.Bits == 16 ? 0.025 : 0);
    }
}
