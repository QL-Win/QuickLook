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
using System.Globalization;
using System.IO;
using System.Linq;

namespace QuickLook.Plugin.VideoViewer;

// A slash separates planes in storage order. Packed orders describe one chroma group.
internal sealed class YuvPixelFormat(string name, string order, int x, int y, int bits = 8, bool msb = false)
{
    public string Name { get; } = name;
    public string Order { get; } = order;
    public int SubX { get; } = x;
    public int SubY { get; } = y;
    public int Bits { get; } = bits;
    public int Bytes { get; } = bits == 8 ? 1 : 2;
    public int Shift { get; } = msb ? 16 - bits : 0;
    public bool BigEndian { get; } = name.EndsWith("be", StringComparison.Ordinal);
    public bool Gray { get; } = order == "Y";
    public bool BitPacked { get; } = name.StartsWith("xv30", StringComparison.Ordinal);
    public int Planes { get; } = order.Count(c => c == '/') + 1;
    public override string ToString() => Name;

    public static readonly YuvPixelFormat[] All = Build().ToArray();

    private static IEnumerable<YuvPixelFormat> Build()
    {
        foreach (var (sampling, x, y, prefix) in new[] { ("420", 2, 2, "p0"), ("422", 2, 1, "p2"), ("444", 1, 1, "p4") })
        {
            string planar = $"yuv{sampling}p";
            yield return new(planar, "Y/U/V", x, y);
            if (sampling == "420")
                yield return new("yv12", "Y/V/U", x, y);
            yield return new(sampling == "420" ? "nv12" : sampling == "422" ? "nv16" : "nv24", "Y/UV", x, y);
            yield return new(sampling == "420" ? "nv21" : sampling == "422" ? "nv61" : "nv42", "Y/VU", x, y);

            foreach (int bits in new[] { 10, 12, 16 })
            foreach (string endian in new[] { "le", "be" })
            {
                yield return new($"{planar}{bits}{endian}", "Y/U/V", x, y, bits);
                yield return new($"{prefix}{bits}{endian}", "Y/UV", x, y, bits, true);
            }
        }

        yield return new("gray", "Y", 1, 1);
        yield return new("yuyv422", "YUYV", 2, 1);
        yield return new("uyvy422", "UYVY", 2, 1);
        yield return new("yvyu422", "YVYU", 2, 1);
        yield return new("vyuy422", "VYUY", 2, 1);
        yield return new("ayuv", "AYUV", 1, 1);
        yield return new("vuya", "VUYA", 1, 1);
        foreach (string endian in new[] { "le", "be" })
        {
            foreach (int bits in new[] { 10, 12, 16 })
            {
                yield return new($"gray{bits}{endian}", "Y", 1, 1, bits);
                yield return new($"y2{bits}{endian}", "YUYV", 2, 1, bits, true);
            }
            yield return new("xv30" + endian, "UYVX", 1, 1, 10);
            yield return new("xv36" + endian, "UYVX", 1, 1, 12, true);
            yield return new("xv48" + endian, "UYVX", 1, 1, 16);
            yield return new("ayuv64" + endian, "AYUV", 1, 1, 16);
        }
    }

    public static YuvPixelFormat Find(string token)
    {
        string key = token switch
        {
            "i420" or "iyuv" or "yuv420p8" => "yuv420p",
            "i422" or "yuv422p8" => "yuv422p",
            "i444" or "yuv444p8" => "yuv444p",
            "i010" => "yuv420p10le",
            "yuyv" or "yuy2" => "yuyv422",
            "uyvy" or "yvyu" or "vyuy" => token + "422",
            "gray8" or "y8" or "yuv400" or "yuv400p" or "yuv400p8" => "gray",
            "y410" => "xv30le",
            "y412" => "xv36le",
            "y416" => "xv48le",
            _ => token.Replace("yuv400p", "gray")
        };
        return All.FirstOrDefault(p => p.Name == key || p.Name == key + "le");
    }
}

internal sealed class RawYuvFormat
{
    public int Width { get; }
    public int Height { get; }
    public YuvPixelFormat Pixel { get; }
    public int FrameBytes { get; }
    public int YStep { get; }
    public int CStep { get; }
    public (int Offset, int Stride) Y { get; }
    public (int Offset, int Stride) U { get; }
    public (int Offset, int Stride) V { get; }

    private RawYuvFormat(int width, int height, YuvPixelFormat pixel, int[] strides, int length)
    {
        Width = width;
        Height = height;
        Pixel = pixel;
        FrameBytes = length;
        int bytes = pixel.Bytes;
        string order = pixel.Order;
        if (pixel.Planes == 1)
        {
            YStep = pixel.BitPacked ? 4 : bytes * order.Length / pixel.SubX;
            CStep = YStep * pixel.SubX;
            // For bit-packed words all channels start at the same byte.
            Y = (pixel.BitPacked ? 0 : order.IndexOf('Y') * bytes, strides[0]);
            U = (pixel.BitPacked || pixel.Gray ? 0 : order.IndexOf('U') * bytes, strides[0]);
            V = (pixel.BitPacked || pixel.Gray ? 0 : order.IndexOf('V') * bytes, strides[0]);
            return;
        }

        YStep = bytes;
        Y = (0, strides[0]);
        CStep = pixel.Planes == 2 ? 2 * bytes : bytes;
        int start = height * strides[0];
        U = (start, strides[1]);
        V = pixel.Planes == 2 ? (start + bytes, strides[1])
            : (start + ChromaHeight * strides[1], strides[2]);
        if (order[2] == 'V')
            (U, V) = (V, U);
    }

    public int ChromaHeight => (Height + Pixel.SubY - 1) / Pixel.SubY;
    public int ChromaWidth => (Width + Pixel.SubX - 1) / Pixel.SubX;

    public bool SameLayout(RawYuvFormat other) => other != null && Width == other.Width && Height == other.Height
        && Pixel == other.Pixel && Y == other.Y && U == other.U && V == other.V;

    public static bool ValidSize(int w, int h) => w is > 0 and <= 8192 && h is > 0 and <= 8192
        && (long)w * h <= 8192L * 4320;

    public static RawYuvFormat Create(int width, int height, YuvPixelFormat pixel, string strideText)
    {
        if (!ValidSize(width, height) || pixel == null)
            return null;

        int cw = (width + pixel.SubX - 1) / pixel.SubX;
        int ch = (height + pixel.SubY - 1) / pixel.SubY;
        int y = pixel.Planes == 1 ? cw * (pixel.BitPacked ? 4 : pixel.Bytes * pixel.Order.Length) : width * pixel.Bytes;
        int c = cw * pixel.Bytes * (pixel.Planes == 2 ? 2 : 1);
        int[] strides = [y, c, c];
        if (!string.IsNullOrWhiteSpace(strideText))
        {
            var parts = strideText.Split(',', '，');
            if (parts.Length != pixel.Planes && parts.Length != 1)
                return null;
            for (int i = 0; i < parts.Length; i++)
            {
                if (!int.TryParse(parts[i].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int value)
                    || value < strides[i])
                    return null;
                strides[i] = value;
            }

            // One pitch implies proportionally padded planar chroma, or a shared Y/UV pitch for NV12.
            if (parts.Length == 1 && pixel.Planes > 1)
                strides[1] = strides[2] = Math.Max(c, (int)Math.Min(int.MaxValue,
                    ((long)strides[0] * (pixel.Planes == 2 ? 2 : 1) + pixel.SubX - 1) / pixel.SubX));
        }

        long length = (long)strides[0] * height;
        for (int i = 1; i < pixel.Planes; i++)
            length += (long)strides[i] * ch;
        return length > 256L * 1024 * 1024 ? null : new RawYuvFormat(width, height, pixel, strides, (int)length);
    }

    public static bool IsRaw(string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".yuv", StringComparison.OrdinalIgnoreCase))
            return false;

        using var stream = Open(path);
        byte[] header = new byte[12];
        int count = stream.Read(header, 0, header.Length);
        var prefix = System.Text.Encoding.ASCII.GetString(header, 0, count);
        return !prefix.StartsWith("YUV4MPEG2", StringComparison.Ordinal)
            && !prefix.StartsWith("RIFF", StringComparison.Ordinal)
            && !(count == 12 && prefix.Substring(4, 4) == "ftyp")
            && !(count >= 4 && header[0] == 0x1a && header[1] == 0x45 && header[2] == 0xdf && header[3] == 0xa3);
    }

    public static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
}
