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
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;

namespace QuickLook.Plugin.VideoViewer;

internal enum YuvMatrix { Bt709, Bt601, Bt2020 }

// Only one read may be in flight. Reuse both buffers for the lifetime of a layout.
internal sealed class RawYuvReader(FileStream stream, RawYuvFormat format, YuvMatrix matrix, bool fullRange)
{
    private byte[] _input;
    private int[] _pixels;

    public static void ReadFully(Stream stream, byte[] buffer, int count, CancellationToken token, int offset = 0)
    {
        while (count > 0)
        {
            token.ThrowIfCancellationRequested();
            int read = stream.Read(buffer, offset, Math.Min(count, 1024 * 1024));
            if (read == 0)
                throw new EndOfStreamException();
            offset += read;
            count -= read;
        }
    }

    public int[] Read(long index, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _input ??= new byte[format.FrameBytes];
        long offset = checked(index * format.FrameBytes);
        if (stream.Position != offset)
            stream.Position = offset;
        ReadFully(stream, _input, _input.Length, token);

        int width = format.Width;
        int size = width * format.Height;
        _pixels ??= new int[size];

        // Derive the non-constant-luminance matrix from the red and blue luma weights.
        var (kr, kb) = matrix switch
        {
            YuvMatrix.Bt601 => (0.299, 0.114),
            YuvMatrix.Bt2020 => (0.2627, 0.0593),
            _ => (0.2126, 0.0722)
        };
        var pixel = format.Pixel;
        int scale = 1 << (pixel.Bits - 8);
        int center = 128 * scale;
        int maximum = (1 << pixel.Bits) - 1;
        const int unit = 1 << 20;
        int gain = (int)Math.Round(unit * 255 / (fullRange ? (double)maximum : 219 * scale));
        int bias = unit / 2 - (fullRange ? 0 : 16 * scale * gain);
        double chroma = unit * 255 / (fullRange ? (double)maximum : 224 * scale);
        int rv = (int)Math.Round(chroma * 2 * (1 - kr));
        int bu = (int)Math.Round(chroma * 2 * (1 - kb));
        int gu = (int)Math.Round(chroma * 2 * kb * (1 - kb) / (1 - kr - kb));
        int gv = (int)Math.Round(chroma * 2 * kr * (1 - kr) / (1 - kr - kb));

        int dx = pixel.SubX, dy = pixel.SubY, step = format.YStep, cStep = format.CStep;
        int pitch = format.Y.Stride;
        for (int row = 0; row < format.Height; row += dy)
        {
            token.ThrowIfCancellationRequested();
            int y = format.Y.Offset + row * pitch;
            int u = format.U.Offset + row / dy * format.U.Stride;
            int v = format.V.Offset + row / dy * format.V.Stride;
            bool secondRow = dy == 2 && row + 1 < format.Height;
            for (int x = 0; x < width; x += dx, y += dx * step, u += cStep, v += cStep)
            {
                int i = row * width + x;
                int luma, cb, cr;
                if (pixel.BitPacked)
                {
                    Unpack30(_input, y, pixel.BigEndian, out luma, out cb, out cr);
                    cb -= center;
                    cr -= center;
                }
                else
                {
                    luma = Sample(y);
                    cb = pixel.Gray ? 0 : Sample(u) - center;
                    cr = pixel.Gray ? 0 : Sample(v) - center;
                }
                int red = rv * cr + bias;
                int green = -gu * cb - gv * cr + bias;
                int blue = bu * cb + bias;
                _pixels[i] = Pack(luma * gain, red, green, blue);
                if (secondRow)
                    _pixels[i + width] = Pack(Sample(y + pitch) * gain, red, green, blue);
                if (dx == 2 && x + 1 < width)
                {
                    _pixels[i + 1] = Pack(Sample(y + step) * gain, red, green, blue);
                    if (secondRow)
                        _pixels[i + width + 1] = Pack(Sample(y + pitch + step) * gain, red, green, blue);
                }
            }
        }
        return _pixels;
    }

    private readonly bool _byteSamples = format.Pixel.Bytes == 1;
    private readonly bool _bigEndian = format.Pixel.BigEndian;
    private readonly int _shift = format.Pixel.Shift;
    private readonly int _maximum = (1 << format.Pixel.Bits) - 1;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int Sample(int offset)
    {
        if (_byteSamples)
            return _input[offset];

        int value = (_bigEndian ? _input[offset] << 8 | _input[offset + 1]
            : _input[offset] | _input[offset + 1] << 8) >> _shift;
        if (value > _maximum)
            throw new InvalidDataException();
        return value;
    }

    internal static void Unpack30(byte[] data, int i, bool bigEndian, out int y, out int u, out int v)
    {
        // XV30LE packs U in the low bits. XV30BE starts with U at the most significant bit.
        if (bigEndian)
        {
            u = data[i] << 2 | data[i + 1] >> 6;
            y = (data[i + 1] & 63) << 4 | data[i + 2] >> 4;
            v = (data[i + 2] & 15) << 6 | data[i + 3] >> 2;
        }
        else
        {
            u = data[i] | (data[i + 1] & 3) << 8;
            y = data[i + 1] >> 2 | (data[i + 2] & 15) << 6;
            v = data[i + 2] >> 4 | (data[i + 3] & 63) << 4;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Pack(int y, int r, int g, int b) =>
        Clamp((y + r) >> 20) << 16 | Clamp((y + g) >> 20) << 8 | Clamp((y + b) >> 20);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Clamp(int value) => (uint)value <= 255 ? value : value < 0 ? 0 : 255;
}
