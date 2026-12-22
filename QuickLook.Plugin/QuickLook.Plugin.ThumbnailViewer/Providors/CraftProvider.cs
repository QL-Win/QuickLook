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

using Newtonsoft.Json;
using QuickLook.Common.Plugin;
using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;

namespace QuickLook.Plugin.ThumbnailViewer.Providors;

internal sealed class CraftProvider : AbstractProvidor
{
    // Matching happens on the UI thread. Never inflate an entire project or decode an unbounded canvas.
    private const int MaxImageBytes = 32 * 1024 * 1024;
    private const int MaxVectorBytes = 16 * 1024 * 1024;
    private const int MaxPixels = 16 * 1024 * 1024;

    public static bool Supports(string extension) => extension is
        ".pcraft" or ".designcraft" or ".dcdoc" or ".figcraft" or ".tcraft" or
        ".vectorcraft" or ".drawcraft" or ".vctemplate";

    public static bool HasPreview(string path) => Read(path, headerOnly: true) != null;

    public override void Prepare(string path, ContextObject context)
    {
        byte[] header = Read(path, headerOnly: true);
        if (header != null)
            context.SetPreferredSizeFit(GetSize(header), 0.8d);
    }

    public override Stream ViewImage(string path)
    {
        byte[] png = Read(path, headerOnly: false);
        return png == null ? null : new MemoryStream(png, writable: false);
    }

    private static byte[] Read(string path, bool headerOnly)
    {
        try
        {
            using FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            string extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension is ".vectorcraft" or ".drawcraft" or ".vctemplate")
                return ReadVector(file);

            using ZipArchive zip = new(file, ZipArchiveMode.Read);
            return extension switch
            {
                ".pcraft" when zip.GetEntry("manifest.json") != null =>
                    ReadEntry(zip, "composite/full.png", headerOnly) ?? ReadEntry(zip, "composite/preview.png", headerOnly) ?? ReadEntry(zip, "thumb.png", headerOnly),
                ".designcraft" or ".dcdoc" when zip.GetEntry("document.json") != null => ReadEntry(zip, "preview.png", headerOnly),
                ".figcraft" when zip.GetEntry("document.json") != null => ReadEntry(zip, "thumbnail.png", headerOnly),
                ".tcraft" when zip.GetEntry("project.json") != null => ReadEntry(zip, "thumbnail.png", headerOnly),
                _ => null
            };
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Error reading Craft preview from {path}: {ex.Message}");
            return null;
        }
    }

    private static byte[] ReadEntry(ZipArchive zip, string name, bool headerOnly)
    {
        try
        {
            ZipArchiveEntry entry = zip.GetEntry(name);
            if (entry == null || entry.Length is < 57 or > MaxImageBytes || entry.CompressedLength > MaxImageBytes)
                return null;

            using Stream stream = entry.Open();
            using BinaryReader reader = new(stream);
            if (headerOnly)
            {
                // Probe large composites without allocating an entry-sized buffer.
                byte[] header = reader.ReadBytes(24);
                if (!ValidHeader(header)) return null;
                int remaining = (int)entry.Length - 24 - 12;
                byte[] buffer = new byte[Math.Min(remaining, 8192)];
                while (remaining > 0)
                {
                    int count = stream.Read(buffer, 0, Math.Min(remaining, buffer.Length));
                    if (count == 0) return null;
                    remaining -= count;
                }
                return ValidEnd(reader.ReadBytes(12)) && stream.ReadByte() == -1 ? header : null;
            }

            byte[] bytes = reader.ReadBytes((int)entry.Length);
            return bytes.Length == entry.Length && stream.ReadByte() == -1 ? ReadPng(bytes) : null;
        }
        catch (Exception ex)
        {
            // A damaged full-size composite can coexist with a usable smaller preview.
            Debug.WriteLine($"Error reading {name}: {ex.Message}");
            return null;
        }
    }

    private static Size GetSize(ReadOnlySpan<byte> bytes) =>
        new(BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(16)), BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(20)));

    private static bool ValidHeader(ReadOnlySpan<byte> bytes)
    {
        ReadOnlySpan<byte> header = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82];
        if (bytes.Length < 24 || !bytes.StartsWith(header))
            return false;

        Size size = GetSize(bytes);
        return size.Width > 0 && size.Height > 0 && size.Width * size.Height <= MaxPixels;
    }

    private static bool ValidEnd(ReadOnlySpan<byte> bytes)
    {
        ReadOnlySpan<byte> end = [0, 0, 0, 0, 73, 69, 78, 68, 174, 66, 96, 130];
        return bytes.EndsWith(end);
    }

    private static byte[] ReadPng(byte[] png) =>
        png is { Length: >= 57 } && ValidHeader(png) && ValidEnd(png) ? png : null;

    private static byte[] ReadVector(Stream file)
    {
        bool compressed = file.ReadByte() == 0x1f && file.ReadByte() == 0x8b;
        file.Position = 0;
        using GZipStream gzip = compressed ? new GZipStream(file, CompressionMode.Decompress) : null;
        Stream source = gzip ?? file;

        // V4+ can append binary data after the JSON. A literal NUL cannot occur in JSON.
        using MemoryStream buffer = new();
        byte[] chunk = new byte[65536];
        int separator = -1;
        while (buffer.Length < MaxVectorBytes)
        {
            int count = source.Read(chunk, 0, Math.Min(chunk.Length, MaxVectorBytes - (int)buffer.Length));
            if (count == 0) break;
            int index = Array.IndexOf(chunk, (byte)0, 0, count);
            buffer.Write(chunk, 0, count);
            if (index < 0) continue;
            separator = (int)buffer.Length - count + index;
            break;
        }

        int length = separator < 0 ? (int)buffer.Length : separator;
        using MemoryStream json = new(buffer.GetBuffer(), 0, length, writable: false);
        using StreamReader text = new(json, Encoding.UTF8);
        using JsonTextReader reader = new(text) { MaxDepth = 128, DateParseHandling = DateParseHandling.None };
        var document = new JsonSerializer { MetadataPropertyHandling = MetadataPropertyHandling.Ignore }.Deserialize<VectorDocument>(reader);
        if (reader.Read() || document?.Format is not ("vectorcraft" or "drawcraft") || document.Version < 1 ||
            document.Preview?.Mime != "image/png")
            return null;

        var preview = document.Preview;
        if (preview.Blob == null)
            return ReadPng(preview.Data);

        if (document.Version < 4 || separator <= 0 || preview.Blob.Length != 2)
            return null;

        const string marker = "\n\0VCBLOBS\0";
        int offset = preview.Blob[0], size = preview.Blob[1];
        long start = (long)separator - 1 + marker.Length + offset;
        if (offset < 0 || size <= 0 || start + size > MaxVectorBytes)
            return null;

        while (buffer.Length < start + size)
        {
            int count = source.Read(chunk, 0, Math.Min(chunk.Length, MaxVectorBytes - (int)buffer.Length));
            if (count == 0) return null;
            buffer.Write(chunk, 0, count);
        }

        if (Encoding.ASCII.GetString(buffer.GetBuffer(), separator - 1, marker.Length) != marker)
            return null;

        buffer.Position = start;
        using BinaryReader binary = new(buffer);
        return ReadPng(binary.ReadBytes(size));
    }

    private sealed class VectorDocument
    {
        public string Format { get; set; }
        public int Version { get; set; }
        public VectorPreview Preview { get; set; }
    }

    private sealed class VectorPreview
    {
        public string Mime { get; set; }
        public byte[] Data { get; set; }
        public int[] Blob { get; set; }
    }
}
