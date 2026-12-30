// Copyright © 2017-2027 QL-Win Contributors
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
using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Windows;

namespace QuickLook.Plugin.ThumbnailViewer.Providors;

internal sealed class PldProvider : AbstractProvidor
{
    private const int MaxImageBytes = 32 * 1024 * 1024;
    private const int MaxPixels = 16 * 1024 * 1024;

    public static bool HasPreview(string path) => !Read(path, headerOnly: true, out _).IsEmpty;

    public override void Prepare(string path, ContextObject context)
    {
        Size size = Read(path, headerOnly: true, out _);
        if (!size.IsEmpty)
            context.SetPreferredSizeFit(size, 0.8d);
    }

    public override Stream ViewImage(string path)
    {
        Read(path, headerOnly: false, out Stream image);
        return image;
    }

    private static Size Read(string path, bool headerOnly, out Stream image)
    {
        image = null;
        try
        {
            using FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using BinaryReader reader = new(file);
            if (!reader.ReadBytes(20).AsSpan().SequenceEqual("Photo Line Document\0"u8))
                return Size.Empty;

            // Older documents use 32-bit tags and lengths. Version 3 uses compact tags.
            int version = reader.ReadByte();
            bool compact = version == 3;
            int headerSize = version switch { 0 => 24, 2 => 22, 3 => 32, _ => 0 };
            if (headerSize == 0)
                return Size.Empty;
            file.Position = headerSize;

            long imageEnd = ReadPictureHeader(reader, compact);
            if (imageEnd < 0)
                return Size.Empty;

            int width = ReadInt32(reader), height = ReadInt32(reader);
            if (width <= 0 || height <= 0 || (long)width * height > MaxPixels)
                return Size.Empty;

            reader.ReadUInt32(); // Picture flags
            int tag = ReadBlock(reader, compact, out long blockLength);
            if (tag is not (3 or 6) || blockLength != imageEnd - file.Position)
                return Size.Empty;

            int format = ReadUInt16(reader);
            int length = compact ? ReadCompactLength(reader) : ReadInt32(reader);
            long start = file.Position;
            if (length is < 24 or > MaxImageBytes || start + length != imageEnd)
                return Size.Empty;

            bool valid = format switch
            {
                2 => CheckJpeg(reader, length, width, height),
                3 => CheckPng(reader, length, width, height),
                _ => false,
            };
            if (!valid)
                return Size.Empty;

            if (!headerOnly)
            {
                file.Position = start;
                byte[] bytes = reader.ReadBytes(length);
                if (bytes.Length != length)
                    return Size.Empty;
                image = new MemoryStream(bytes, writable: false);
            }

            return new Size(width, height);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Error reading PLD preview from {path}: {ex.Message}");
            return Size.Empty;
        }
    }

    // Only the leading preview block (13) represents the document. Later images
    // can be individual layers, or thumbnails belonging to those layers.
    private static long ReadPictureHeader(BinaryReader reader, bool compact)
    {
        Stream file = reader.BaseStream;
        int tag = ReadBlock(reader, compact, out long length);
        if (tag == 14 && length == 0)
            tag = ReadBlock(reader, compact, out length);

        if (tag != 13 || length <= 0 || length > file.Length - file.Position)
            return -1;

        // The enclosing block ends with a one-byte (v3) or four-byte (legacy) terminator.
        long imageEnd = file.Position + length - (compact ? 1 : 4);
        if (compact ? reader.ReadByte() != 0x10 : ReadInt32(reader) != 0x00010000)
            return -1;

        tag = ReadBlock(reader, compact, out length);
        if (compact && tag == 4)
        {
            // Some older v3 previews wrap the picture in a GSMemPicData object.
            if (length != imageEnd - file.Position || reader.ReadByte() != 0 ||
                ReadUInt16(reader) != 13 || !reader.ReadBytes(13).AsSpan().SequenceEqual("GSMemPicData\0"u8) ||
                reader.ReadByte() != 0x10)
                return -1;

            tag = ReadBlock(reader, compact, out length);
            imageEnd--;
        }

        // Block 0 contains a 14-byte picture descriptor starting with version 1.
        return tag == 0 && length == 14 && ReadUInt16(reader) == 1 ? imageEnd : -1;
    }

    private static int ReadUInt16(BinaryReader reader) => BinaryPrimitives.ReverseEndianness(reader.ReadUInt16());

    private static int ReadInt32(BinaryReader reader) => BinaryPrimitives.ReverseEndianness(reader.ReadInt32());

    private static int ReadBlock(BinaryReader reader, bool compact, out long length)
    {
        if (!compact)
        {
            int legacyTag = ReadInt32(reader);
            length = ReadInt32(reader);
            return legacyTag;
        }

        int tag = reader.ReadByte();
        length = (tag & 0x80) == 0 ? reader.ReadByte() : BinaryPrimitives.ReverseEndianness(reader.ReadInt64());
        return tag & 0x7f;
    }

    private static int ReadCompactLength(BinaryReader reader)
    {
        // Six value bits in the first byte, then seven per continuation byte.
        int current = reader.ReadByte();
        int length = current & 0x3f;
        for (int shift = 6; (current & 0x80) != 0; shift += 7)
        {
            if (shift > 20)
                return -1;
            current = reader.ReadByte();
            length |= (current & 0x7f) << shift;
        }
        return length;
    }

    private static bool CheckPng(BinaryReader reader, int length, int width, int height)
    {
        ReadOnlySpan<byte> header = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82];
        ReadOnlySpan<byte> end = [0, 0, 0, 0, 73, 69, 78, 68, 174, 66, 96, 130];
        if (length < 57 || !reader.ReadBytes(16).AsSpan().SequenceEqual(header) ||
            ReadInt32(reader) != width || ReadInt32(reader) != height)
            return false;

        reader.BaseStream.Position += length - 24 - end.Length;
        return reader.ReadBytes(end.Length).AsSpan().SequenceEqual(end);
    }

    private static bool CheckJpeg(BinaryReader reader, int length, int width, int height)
    {
        // Verify the encoded dimensions before allowing WPF to allocate the bitmap.
        Stream file = reader.BaseStream;
        long end = file.Position + length - 2;
        if (ReadUInt16(reader) != 0xffd8)
            return false;

        for (int i = 0; i < 64 && file.Position + 4 <= end; i++)
        {
            if (reader.ReadByte() != 0xff)
                return false;
            int marker = reader.ReadByte();
            int size = ReadUInt16(reader);
            if (size < 2 || size - 2 > end - file.Position || marker is 0xda or 0xd9)
                return false;

            if (marker is 0xc0 or 0xc1 or 0xc2)
            {
                if (size < 8 || reader.ReadByte() != 8 || ReadUInt16(reader) != height || ReadUInt16(reader) != width)
                    return false;
                file.Position = end;
                return ReadUInt16(reader) == 0xffd9;
            }

            file.Position += size - 2;
        }
        return false;
    }
}
