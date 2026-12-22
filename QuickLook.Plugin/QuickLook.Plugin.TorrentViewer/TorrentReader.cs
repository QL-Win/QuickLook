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
using System.Security.Cryptography;
using System.Text;

namespace QuickLook.Plugin.TorrentViewer;

public sealed class TorrentEntry
{
    public TorrentEntry(string path, long size)
    {
        Path = path;
        Size = size;
    }

    public string Path { get; }

    public long Size { get; }

    public string SizeText { get; set; }
}

public sealed class TorrentInfo
{
    public string Name { get; set; } = string.Empty;

    public string Comment { get; set; }

    public string CreatedBy { get; set; }

    public DateTime? CreatedUtc { get; set; }

    public bool IsPrivate { get; set; }

    public long PieceLength { get; set; }

    public int PieceCount { get; set; }

    public string InfoHashV1 { get; set; }

    public string InfoHashV2 { get; set; }

    public string Magnet { get; set; } = string.Empty;

    public List<string> Trackers { get; } = [];

    public List<string> WebSeeds { get; } = [];

    public List<TorrentEntry> Files { get; } = [];

    public long TotalSize { get; set; }
}

public static class TorrentReader
{
    const long MaxBytes = 128L * 1024 * 1024;

    public static TorrentInfo Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (stream.Length > MaxBytes)
            throw new InvalidDataException("File is too large");

        var data = new byte[stream.Length];
        int offset = 0;
        while (offset < data.Length)
        {
            int read = stream.Read(data, offset, data.Length - offset);
            if (read == 0)
                throw new EndOfStreamException();
            offset += read;
        }

        return Read(data);
    }

    public static TorrentInfo Read(byte[] data)
    {
        if (data == null)
            throw new ArgumentNullException(nameof(data));

        int start = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF ? 3 : 0;
        var parser = new Parser(data, start);
        var root = parser.Read();
        if (root.Kind != Kind.Dict)
            throw new InvalidDataException("Invalid torrent");

        return parser.ToInfo(root);
    }

    enum Kind : byte
    {
        Int,
        Bytes,
        List,
        Dict,
    }

    sealed class BNode
    {
        public Kind Kind;
        public int Start;
        public int End;
        public long Int;
        public int BytesOffset;
        public int BytesLength;
        public List<BNode> List;
        public List<KeyValuePair<string, BNode>> Dict;
    }

    sealed class Parser
    {
        readonly byte[] _data;
        int _i;
        readonly int _n;

        public Parser(byte[] data, int start)
        {
            _data = data;
            _i = start;
            _n = data.Length;
        }

        public BNode Read()
        {
            if (_i >= _n)
                throw Fail("Unexpected end of data");

            int start = _i;
            BNode node = _data[_i] switch
            {
                (byte)'i' => ReadInt(),
                (byte)'l' => ReadList(),
                (byte)'d' => ReadDict(),
                >= (byte)'0' and <= (byte)'9' => ReadBytes(),
                _ => throw Fail("Invalid bencode"),
            };
            node.Start = start;
            node.End = _i;
            return node;
        }

        public TorrentInfo ToInfo(BNode root)
        {
            var infoNode = Child(root, "info");
            if (infoNode == null || infoNode.Kind != Kind.Dict)
                throw new InvalidDataException("Missing info dictionary");

            var textEncoding = Encoding.UTF8;
            var encodingName = Text(root, "encoding", Encoding.UTF8);
            if (!string.IsNullOrWhiteSpace(encodingName))
            {
                try
                {
                    textEncoding = Encoding.GetEncoding(encodingName);
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
                {
                }
            }

            var info = new TorrentInfo
            {
                Name = Text(infoNode, "name.utf-8", Encoding.UTF8) ?? Text(infoNode, "name", textEncoding) ?? string.Empty,
                Comment = Text(root, "comment.utf-8", Encoding.UTF8) ?? Text(root, "comment", textEncoding),
                CreatedBy = Text(root, "created by", textEncoding),
                IsPrivate = Int(infoNode, "private") == 1,
                PieceLength = Math.Max(0, Int(infoNode, "piece length") ?? 0),
            };

            if (Int(root, "creation date") is long unix && unix > 0 && unix <= 253402300799L)
                info.CreatedUtc = DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime;

            var seenTrackers = new HashSet<string>(StringComparer.Ordinal);
            Collect(Child(root, "announce-list"), info.Trackers, seenTrackers, textEncoding);
            Collect(Child(root, "announce"), info.Trackers, seenTrackers, textEncoding);

            var seenSeeds = new HashSet<string>(StringComparer.Ordinal);
            Collect(Child(root, "url-list"), info.WebSeeds, seenSeeds, textEncoding);
            Collect(Child(root, "httpseeds"), info.WebSeeds, seenSeeds, textEncoding);

            ReadFiles(info, infoNode, textEncoding);

            var pieces = Child(infoNode, "pieces");
            if (pieces is { Kind: Kind.Bytes, BytesLength: > 0 } && pieces.BytesLength % 20 == 0)
            {
                info.PieceCount = pieces.BytesLength / 20;
                info.InfoHashV1 = Hash(SHA1.Create(), infoNode);
            }

            bool v2 = Int(infoNode, "meta version") == 2
                || (Child(infoNode, "file tree") != null && (pieces == null || pieces.Kind != Kind.Bytes || pieces.BytesLength == 0));
            if (v2)
                info.InfoHashV2 = Hash(SHA256.Create(), infoNode);

            info.Magnet = Magnet(info);
            return info;
        }

        void ReadFiles(TorrentInfo info, BNode infoNode, Encoding textEncoding)
        {
            var files = Child(infoNode, "files");
            if (files is { Kind: Kind.List })
            {
                foreach (var file in files.List)
                {
                    if (file.Kind != Kind.Dict || Text(file, "attr", Encoding.ASCII) == "p")
                        continue;

                    string path = JoinPath(Child(file, "path.utf-8"), Encoding.UTF8)
                        ?? JoinPath(Child(file, "path"), textEncoding);
                    if (string.IsNullOrEmpty(path))
                        continue;

                    AddFile(info, path, Int(file, "length") ?? 0);
                }

                return;
            }

            if (Child(infoNode, "file tree") is { Kind: Kind.Dict } tree)
            {
                WalkTree(info, tree, string.Empty);
                return;
            }

            if (Int(infoNode, "length") is long length)
                AddFile(info, string.IsNullOrEmpty(info.Name) ? "file" : info.Name, length);
        }

        void WalkTree(TorrentInfo info, BNode node, string prefix)
        {
            if (node.Kind != Kind.Dict)
                return;

            var meta = Child(node, string.Empty);
            if (meta != null)
            {
                if (Text(meta, "attr", Encoding.ASCII) == "p")
                    return;

                string path = prefix.Length > 0 ? prefix : info.Name;
                string link = Text(meta, "symlink path", Encoding.UTF8);
                if (!string.IsNullOrEmpty(link))
                    path = string.IsNullOrEmpty(path) ? link : path + " → " + link;
                if (string.IsNullOrEmpty(path))
                    path = "file";

                AddFile(info, path, Int(meta, "length") ?? 0);
                return;
            }

            foreach (var item in node.Dict)
            {
                string next = prefix.Length == 0 ? item.Key : prefix + "/" + item.Key;
                WalkTree(info, item.Value, next);
            }
        }

        static void AddFile(TorrentInfo info, string path, long size)
        {
            if (size < 0)
                size = 0;

            info.Files.Add(new TorrentEntry(path, size));
            info.TotalSize += size;
        }

        string Hash(HashAlgorithm algorithm, BNode infoNode)
        {
            using (algorithm)
            {
                byte[] hash = algorithm.ComputeHash(_data, infoNode.Start, infoNode.End - infoNode.Start);
                return Hex(hash);
            }
        }

        BNode ReadInt()
        {
            _i++;
            int from = _i;
            if (_i < _n && _data[_i] == (byte)'-')
                _i++;

            int digits = _i;
            while (_i < _n && _data[_i] != (byte)'e')
            {
                if (_data[_i] < (byte)'0' || _data[_i] > (byte)'9')
                    throw Fail("Invalid integer");
                _i++;
            }

            if (_i >= _n || digits == _i)
                throw Fail("Invalid integer");

            string text = Encoding.ASCII.GetString(_data, from, _i - from);
            _i++;
            if (!long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long value))
                throw Fail("Invalid integer");

            return new BNode { Kind = Kind.Int, Int = value };
        }

        BNode ReadBytes()
        {
            int length = 0;
            bool any = false;
            while (_i < _n && _data[_i] != (byte)':')
            {
                byte c = _data[_i];
                if (c < (byte)'0' || c > (byte)'9')
                    throw Fail("Invalid string");

                any = true;
                try
                {
                    length = checked(length * 10 + (c - (byte)'0'));
                }
                catch (OverflowException)
                {
                    throw Fail("Invalid string");
                }

                _i++;
            }

            if (!any || _i >= _n)
                throw Fail("Invalid string");

            _i++;
            if ((long)_i + length > _n)
                throw Fail("Invalid string");

            var node = new BNode { Kind = Kind.Bytes, BytesOffset = _i, BytesLength = length };
            _i += length;
            return node;
        }

        BNode ReadList()
        {
            _i++;
            var list = new List<BNode>();
            while (true)
            {
                if (_i >= _n)
                    throw Fail("Unclosed list");
                if (_data[_i] == (byte)'e')
                {
                    _i++;
                    break;
                }

                list.Add(Read());
            }

            return new BNode { Kind = Kind.List, List = list };
        }

        BNode ReadDict()
        {
            _i++;
            var dict = new List<KeyValuePair<string, BNode>>();
            while (true)
            {
                if (_i >= _n)
                    throw Fail("Unclosed dictionary");
                if (_data[_i] == (byte)'e')
                {
                    _i++;
                    break;
                }

                var key = Read();
                if (key.Kind != Kind.Bytes)
                    throw Fail("Dictionary key is not a string");
                if (_i >= _n)
                    throw Fail("Missing dictionary value");

                string name = Encoding.UTF8.GetString(_data, key.BytesOffset, key.BytesLength);
                dict.Add(new KeyValuePair<string, BNode>(name, Read()));
            }

            return new BNode { Kind = Kind.Dict, Dict = dict };
        }

        string Text(BNode node, string key, Encoding encoding)
        {
            var child = Child(node, key);
            if (child == null || child.Kind != Kind.Bytes)
                return null;

            return encoding.GetString(_data, child.BytesOffset, child.BytesLength);
        }

        static long? Int(BNode node, string key)
        {
            var child = Child(node, key);
            return child is { Kind: Kind.Int } ? child.Int : null;
        }

        string JoinPath(BNode node, Encoding encoding)
        {
            if (node is not { Kind: Kind.List })
                return null;

            var parts = new string[node.List.Count];
            for (int i = 0; i < parts.Length; i++)
            {
                if (node.List[i].Kind != Kind.Bytes)
                    return null;
                parts[i] = encoding.GetString(_data, node.List[i].BytesOffset, node.List[i].BytesLength);
            }

            return string.Join("/", parts);
        }

        void Collect(BNode node, List<string> dest, HashSet<string> seen, Encoding encoding)
        {
            if (node == null)
                return;

            if (node.Kind == Kind.Bytes)
            {
                string value = encoding.GetString(_data, node.BytesOffset, node.BytesLength);
                if (value.Length > 0 && seen.Add(value))
                    dest.Add(value);
                return;
            }

            if (node.Kind == Kind.List)
            {
                foreach (var item in node.List)
                    Collect(item, dest, seen, encoding);
            }
        }

        static BNode Child(BNode node, string key)
        {
            if (node?.Dict == null)
                return null;

            foreach (var item in node.Dict)
            {
                if (item.Key == key)
                    return item.Value;
            }

            return null;
        }

        static string Magnet(TorrentInfo info)
        {
            if (string.IsNullOrEmpty(info.InfoHashV1) && string.IsNullOrEmpty(info.InfoHashV2))
                return string.Empty;

            var sb = new StringBuilder("magnet:?");
            if (!string.IsNullOrEmpty(info.InfoHashV1))
                sb.Append("xt=urn:btih:").Append(info.InfoHashV1);
            if (!string.IsNullOrEmpty(info.InfoHashV2))
            {
                if (!string.IsNullOrEmpty(info.InfoHashV1))
                    sb.Append('&');
                sb.Append("xt=urn:btmh:1220").Append(info.InfoHashV2);
            }

            if (!string.IsNullOrEmpty(info.Name))
                sb.Append("&dn=").Append(Escape(info.Name));
            foreach (string tracker in info.Trackers)
                sb.Append("&tr=").Append(Escape(tracker));

            return sb.ToString();
        }

        static string Escape(string value)
        {
            try
            {
                return Uri.EscapeDataString(value);
            }
            catch (UriFormatException)
            {
                return value;
            }
        }

        static string Hex(byte[] data)
        {
            var chars = new char[data.Length * 2];
            const string hex = "0123456789abcdef";
            for (int i = 0; i < data.Length; i++)
            {
                chars[i * 2] = hex[data[i] >> 4];
                chars[i * 2 + 1] = hex[data[i] & 0xF];
            }

            return new string(chars);
        }

        static InvalidDataException Fail(string message) => new(message);
    }
}
