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

using OpenMcdf;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;

namespace QuickLook.Plugin.ImageViewer.Webview.SolidWorks;

internal sealed class DrawingContainer
{
    private const int MaxBytes = 256 * 1024 * 1024;
    private readonly Dictionary<string, byte[]> _streams = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationToken _token;
    private int _remaining = MaxBytes;

    public byte[] this[string name] => _streams.TryGetValue(name, out var bytes) ? bytes : [];

    public DrawingContainer(string path, CancellationToken token)
    {
        _token = token;
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var header = new byte[8];
        if (file.Read(header, 0, 8) != 8)
            throw new InvalidDataException();
        file.Position = 0;

        if (BitConverter.ToUInt64(header, 0) == 0xE11AB1A1E011CFD0UL)
        {
            using var root = RootStorage.Open(file);
            ReadStorage(root, "Contents", "DisplayLists", "Definition", "VBLists");
            ReadStorage(root, "SheetPreviews", "SheetNames");
            var names = this["SheetPreviews/SheetNames"];
            if (names.Length >= 2 && root.TryOpenStorage("Images", out var images))
            {
                int count = Math.Min(4096, (int)BitConverter.ToUInt16(names, 0));
                for (int i = 0; i < count; i++)
                    ReadStream(images, "Images", $"Sheet_{i}");
            }
            ReadStorage(root, "OleItemInformation", "OLE_Item_Data");
            var items = this["OleItemInformation/OLE_Item_Data"];
            if (items.Length >= 4 && root.TryOpenStorage("OleItemInformation", out var storage))
            {
                int count = Math.Min(4096, BitConverter.ToInt32(items, 0));
                for (int i = 0; i < count; i++)
                    ReadStream(storage, "OleItemInformation", $"OLE_Item_Image_{i}");
            }
        }
        else
        {
            if (file.Length > MaxBytes)
                throw new InvalidDataException();
            ReadBlocks(ReadExactly(file, (int)file.Length));
        }
    }

    private void ReadStorage(Storage root, string folder, params string[] names)
    {
        if (root.TryOpenStorage(folder, out var storage))
            foreach (string name in names)
                ReadStream(storage, folder, name);
    }

    private void ReadStream(Storage storage, string folder, string name)
    {
        if (!storage.TryOpenStream(name, out var stream))
            return;
        using (stream)
        {
            if (stream.Length > _remaining)
                throw new InvalidDataException();
            _remaining -= (int)stream.Length;
            _streams[folder + "/" + name] = ReadExactly(stream, (int)stream.Length);
        }
    }

    private byte[] ReadExactly(Stream input, int length)
    {
        var data = new byte[length];
        for (int offset = 0; offset < length;)
        {
            _token.ThrowIfCancellationRequested();
            int n = input.Read(data, offset, Math.Min(65536, length - offset));
            if (n == 0)
                throw new InvalidDataException();
            offset += n;
        }
        return data;
    }

    // Modern files interleave deflate blocks and directory entries with the same
    // marker. Only accept a block once its length and CRC match.
    private void ReadBlocks(byte[] data)
    {
        int shift = data[4] == 0 && data[5] == 0 && data[6] == 0 && data[7] != 0 ? data[7] & 7 : 4;
        var checksums = new Dictionary<string, uint>();
        for (int i = 0; i <= data.Length - 26; i++)
        {
            if ((i & 65535) == 0)
                _token.ThrowIfCancellationRequested();
            if (data[i] != 0x14 || BitConverter.ToInt32(data, i) != 0x60014 || BitConverter.ToInt16(data, i + 4) != 8)
                continue;
            int packed = BitConverter.ToInt32(data, i + 14);
            int size = BitConverter.ToInt32(data, i + 18);
            int n = BitConverter.ToInt32(data, i + 22);
            int offset = i + 26 + n;
            if (n is <= 0 or > 4096 || packed <= 0 || size <= 0 || offset > data.Length - packed)
                continue;

            var bytes = new byte[n];
            for (int j = 0; j < n; j++)
            {
                int b = data[i + 26 + j];
                bytes[j] = (byte)((b << shift) | (b >> (8 - shift)));
            }
            string name = Encoding.ASCII.GetString(bytes);
            if (name is not ("Contents/DisplayLists" or "Contents/VBLists" or "Contents/Definition"
                or "SheetPreviews/SheetNames" or "OleItemInformation/OLE_Item_Data") &&
                !name.StartsWith("Images/Sheet_", StringComparison.Ordinal) &&
                !name.StartsWith("OleItemInformation/OLE_Item_Image_", StringComparison.Ordinal))
                continue;

            uint checksum = BitConverter.ToUInt32(data, i + 10);
            if (checksums.TryGetValue(name, out uint previous) && previous == checksum)
                continue;
            if (size > _remaining)
                throw new InvalidDataException();
            // Bound inflation work even if a damaged block fails validation.
            _remaining -= size;
            try
            {
                using var source = new MemoryStream(data, offset, packed, false);
                using var inflater = new DeflateStream(source, CompressionMode.Decompress);
                var raw = ReadExactly(inflater, size);
                if (inflater.ReadByte() != -1 || Crc32(raw) != checksum)
                    continue;
                checksums[name] = checksum;
                _streams[name] = raw;
                i = offset + packed - 1;
            }
            catch (InvalidDataException)
            {
                // An index entry can also contain the name and sizes.
            }
        }
    }

    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint value = i;
            for (int bit = 0; bit < 8; bit++)
                value = (value >> 1) ^ ((value & 1) == 0 ? 0u : 0xedb88320u);
            table[i] = value;
        }
        return table;
    }

    private static uint Crc32(byte[] bytes)
    {
        uint crc = uint.MaxValue;
        foreach (byte b in bytes)
            crc = CrcTable[(crc ^ b) & 255] ^ (crc >> 8);
        return ~crc;
    }
}
