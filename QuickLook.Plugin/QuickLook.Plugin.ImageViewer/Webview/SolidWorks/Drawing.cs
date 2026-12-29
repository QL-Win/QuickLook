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
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Media.Media3D;
using static System.BitConverter;

namespace QuickLook.Plugin.ImageViewer.Webview.SolidWorks;

// All source coordinates are in metres. Sheet elements and SVG use millimetres.
internal sealed partial class Drawing(CancellationToken token)
{
    internal sealed class Sheet(string name, double width, double height, int offset)
    {
        public bool Active { get; } = name.EndsWith("-Active", StringComparison.Ordinal);
        public string Name { get; } = name.EndsWith("-Active", StringComparison.Ordinal) ? name.Substring(0, name.Length - 7) : name;
        public readonly double Width = width, Height = height;
        public readonly int Offset = offset;
        public readonly List<Element> Elements = [];
        public readonly List<View> Views = [];
        public Sheet SavedPreview;
    }

    internal abstract class Element(int offset, string color)
    {
        public readonly int Offset = offset;
        public readonly string Color = color;
        public abstract Rect Bounds { get; }
    }

    private sealed class Line(int offset, string color, string dash, Point a, Point b) : Element(offset, color)
    {
        public readonly Point A = a, B = b;
        public readonly string Dash = dash;
        public override Rect Bounds => new(A, B);
    }

    private sealed class Arc(int offset, string color, string dash, Point center, double radius,
        double start, double end, bool full) : Element(offset, color)
    {
        public readonly string Dash = dash;
        public readonly Point Center = center;
        public readonly double Radius = radius, Start = start, End = end;
        public readonly bool Full = full;
        public override Rect Bounds => new(Center.X - Radius, Center.Y - Radius, 2 * Radius, 2 * Radius);
    }

    private sealed class Polygon(int offset, string color, Point[] points) : Element(offset, color)
    {
        public readonly Point[] Points = points;
        public override Rect Bounds
        {
            get
            {
                var bounds = Rect.Empty;
                foreach (var p in Points)
                    bounds.Union(p);
                return bounds;
            }
        }
    }

    private sealed class Label(int offset, string color, Point origin, string text, double height,
        string font, int style, double angle) : Element(offset, color)
    {
        public readonly Point Origin = origin;
        public readonly string Text = text, Font = font;
        public readonly double Height = height, Angle = angle;
        public readonly int Style = style;
        public override Rect Bounds => new(Origin.X, Origin.Y, .7 * Height * Text.Length, 1.3 * Height);
    }

    private sealed class Picture(int index, Rect bounds, byte[] png, int length) : Element(index, null)
    {
        public override Rect Bounds => bounds;
        public readonly byte[] Png = png;
        public readonly int Length = length;
    }

    internal sealed class View(int offset, Matrix3D rotation, Vector3D translation, double scale, Point position)
    {
        public readonly int Offset = offset;
        public readonly Matrix3D Rotation = rotation;
        public readonly double Scale = scale;
        public readonly Point Position = position;
        public Sheet Sheet;
        public string Name;
        public int Mode;
        public bool ShowEdges = true;
        public bool Shaded => Mode == 3;
        public View Parent;
        public (Point Center, double Radius)? Clip;
        public readonly List<(int Offset, uint Body, List<Point> Points)> Edges = [];
        public readonly List<Triangle> Triangles = [];

        public Point Project(Vector3D p) => new(
            1000 * (Position.X + Scale * p.X + translation.X),
            1000 * (Position.Y + Scale * p.Y + translation.Y));
    }

    internal sealed class Triangle(Vector3D a, Vector3D b, Vector3D c, int color)
    {
        public readonly Vector3D A = a, B = b, C = c;
        public readonly int Color = color;
        public double Depth => A.Z + B.Z + C.Z;
    }

    private static readonly byte[] CStringPrefix = [255, 254, 255];
    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
    private static readonly UnicodeEncoding Unicode = new(false, false, true);

    private static string CString(byte[] data, int at, out int end)
    {
        end = at;
        if (at < 0 || at > data.Length - 4 || data[at] != 255 || data[at + 1] != 254 || data[at + 2] != 255)
            return null;
        int length = data[at + 3] * 2;
        end = at + 4 + length;
        if (end > data.Length)
            return null;
        try
        {
            return Unicode.GetString(data, at + 4, length);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    private static IEnumerable<int> Find(byte[] data, byte[] pattern, int start = 0)
    {
        while (start <= data.Length - pattern.Length)
        {
            int index = data.AsSpan(start).IndexOf(pattern);
            if (index < 0)
                yield break;
            yield return start + index;
            start += index + pattern.Length;
        }
    }

    private static bool Valid(byte[] data, int offset, int count, double limit = 100)
    {
        if (offset > data.Length - count * 8)
            return false;
        for (int i = 0; i < count; i++)
            if (!(Math.Abs(ToDouble(data, offset + i * 8)) < limit))
                return false;
        return true;
    }

    private static Point XY(byte[] d, int i, double factor = 1000) =>
        new(ToDouble(d, i) * factor, ToDouble(d, i + 8) * factor);

    private static Vector3D XYZ(byte[] d, int i) => new(ToDouble(d, i), ToDouble(d, i + 8), ToDouble(d, i + 16));

    private static int Rgb(byte[] data, int at) => (data[at] << 16) | (data[at + 1] << 8) | data[at + 2];

    public List<Sheet> Read(string path)
    {
        var streams = new DrawingContainer(path, token);
        byte[] display = streams["Contents/DisplayLists"], definition = streams["Contents/Definition"];
        int start = Math.Max(0, display.AsSpan().IndexOf(Encoding.ASCII.GetBytes("uiLayerMgr_c")));
        var sheets = new List<Sheet>();
        foreach (int at in Find(display, CStringPrefix, start + 1))
        {
            if (at < 16)
                continue;
            var size = XY(display, at - 16);
            if (!(size.X is >= 50 and < 10000 && size.Y is >= 50 and < 10000))
                continue;
            string name = CString(display, at, out _);
            if (!string.IsNullOrEmpty(name) && name[0] != '<' && !char.IsControl(name[0]))
                sheets.Add(new Sheet(name, size.Y, size.X, at));
        }
        if (sheets.Count == 0 || sheets.Count > 4096)
            throw new InvalidDataException();

        var views = ReadViews(display, sheets.Last().Offset + 1);
        var order = ViewOrder(definition, sheets);
        for (int i = 0; i < views.Count; i++)
        {
            var view = views[i];
            view.Name = i < order.Count ? order[i].Name : $"Drawing View{i + 1}";
            view.Sheet = (i < order.Count ? order[i].Sheet : null) ?? sheets[0];
            view.Sheet.Views.Add(view);
        }

        // Both paper primitives and view annotations precede their owner record.
        int page = 0, viewIndex = 0;
        foreach (var item in Primitives(display, definition, start))
        {
            while (page < sheets.Count && sheets[page].Offset <= item.Offset)
                page++;
            if (page < sheets.Count)
                sheets[page].Elements.Add(item);
            else
            {
                while (viewIndex < views.Count && views[viewIndex].Offset <= item.Offset)
                    viewIndex++;
                var sheet = viewIndex < views.Count ? views[viewIndex].Sheet :
                    viewIndex < order.Count ? order[viewIndex].Sheet : null;
                sheet?.Elements.Add(item);
            }
        }
        ReadGeometry(views, definition, streams["Contents/VBLists"]);
        ReadPictures(streams, sheets);
        ReadSavedPreviews(streams, sheets);
        return sheets;
    }

    private static List<(Sheet Sheet, string Name)> ViewOrder(byte[] data, List<Sheet> sheets)
    {
        var header = new List<(Sheet, string)>();
        var body = new List<(Sheet, string)>();
        var list = header;
        Sheet current = null;
        var seen = new HashSet<string>();
        foreach (int at in Find(data, CStringPrefix))
        {
            string name = CString(data, at, out _);
            if (string.IsNullOrEmpty(name))
                continue;
            if (name.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                if (list == header)
                {
                    list = body;
                    current = null;
                    seen.Clear();
                }
                continue;
            }
            var match = sheets.FirstOrDefault(s => s.Name == name);
            if (match != null)
                current = match;
            else if (Regex.IsMatch(name, @"^Drawing View\d+$") && seen.Add(name))
                list.Add((current, name));
        }
        return body.Count > 0 ? body : header;
    }

    private static void ReadPictures(DrawingContainer streams, List<Sheet> sheets)
    {
        var data = streams["OleItemInformation/OLE_Item_Data"];
        int at = 4;
        if (data.Length < at)
            return;
        for (int i = 0; i < ToInt32(data, 0); i++)
        {
            string name = CString(data, at, out int next);
            if (name == null || CString(data, next, out int pos) == null || !Valid(data, pos, 6))
                break;
            at = Find(data, CStringPrefix, pos + 48).FirstOrDefault();
            var png = streams[$"OleItemInformation/OLE_Item_Image_{i}"];
            int end = png.AsSpan().IndexOf("IEND"u8);
            if (end >= 0 && end <= png.Length - 8 && png.AsSpan().StartsWith(PngSignature))
                sheets.FirstOrDefault(s => s.Name == name)?.Elements.Add(
                    new Picture(i, new Rect(XY(data, pos), XY(data, pos + 24)), png, end + 8));
            if (at == 0)
                break;
        }
    }

    // A shaded assembly may require component transforms from an external file.
    // Offer the matching saved image rather than leaving only its annotations.
    private static void ReadSavedPreviews(DrawingContainer streams, List<Sheet> sheets)
    {
        var names = streams["SheetPreviews/SheetNames"];
        if (names.Length < 2)
            return;
        int at = 2;
        for (int i = 0; i < ToUInt16(names, 0); i++)
        {
            string name = CString(names, at, out at);
            if (name == null)
                break;
            var sheet = sheets.FirstOrDefault(s => s.Name == name);
            if (sheet == null || !sheet.Views.Any(v => v.Shaded && v.Triangles.Count == 0))
                continue;
            var png = streams[$"Images/Sheet_{i}"];
            if (png.Length < 24 || !png.AsSpan().StartsWith(PngSignature))
                continue;
            int width = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16));
            int height = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20));
            if (width <= 0 || height <= 0 || (long)width * height > 32000000)
                continue;
            sheet.SavedPreview = new Sheet(name, width, height, 0);
            sheet.SavedPreview.Elements.Add(new Picture(i, new Rect(0, 0, width, height), png, png.Length));
        }
    }
}
