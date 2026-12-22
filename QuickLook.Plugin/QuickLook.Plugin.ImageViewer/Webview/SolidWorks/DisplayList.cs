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
using System.Linq;
using System.Windows;
using System.Windows.Media.Media3D;
using static System.BitConverter;

namespace QuickLook.Plugin.ImageViewer.Webview.SolidWorks;

internal sealed partial class Drawing
{
    private IEnumerable<Element> Primitives(byte[] d, byte[] definition, int start)
    {
        var colors = new HashSet<int>();
        foreach (int pos in Find(definition, [255, 255, 31, 0, 3]))
            if (pos <= definition.Length - 9 && definition[pos + 8] == 0)
                colors.Add(Rgb(definition, pos + 5));

        double height = 3.5;
        int style = 0, glyphs = 0;
        string font = null, color = null, dash = null, textColor = null, cellColor = null;
        for (int i = start; i < d.Length - 8; i++)
        {
            if ((i & 4095) == 0)
                token.ThrowIfCancellationRequested();
            int code = ToInt32(d, i);
            if (code is < 0x3c or > 0x400)
                continue;
            int p = i + 8;
            Element item = null;
            switch (ToInt32(d, i + 4))
            {
                case 4 when code == 0x50 && Valid(d, p, 6):
                    item = new Line(i, color, dash, XY(d, p), XY(d, p + 24));
                    break;
                case 2 or 0x65 when code == 0x80 && Valid(d, p, 12):
                    var normal = XYZ(d, p + 72);
                    var a = XY(d, p);
                    var b = XY(d, p + 24);
                    var center = XY(d, p + 48);
                    double radius = (a - center).Length;
                    if (Math.Abs(normal.LengthSquared - 1) > 1e-6 || radius <= 0)
                        continue;
                    double from = Math.Atan2(a.Y - center.Y, a.X - center.X);
                    double to = Math.Atan2(b.Y - center.Y, b.X - center.X);
                    if (normal.Z < 0)
                        (from, to) = (to, from);
                    bool full = (a - b).Length < 1e-9;
                    if (to <= from)
                        to += 2 * Math.PI;
                    item = new Arc(i, color, dash, center, radius, from, to, full);
                    break;
                case 6 when code == 0x78 && p <= d.Length - 8 && ToInt32(d, p) == 1:
                    int count = ToInt32(d, p + 4);
                    if (count is < 2 or > 1000 || !Valid(d, p + 8, 3 * count))
                        continue;
                    var points = new Point[count];
                    for (int k = 0; k < count; k++)
                        points[k] = XY(d, p + 8 + 24 * k);
                    item = new Polygon(i, color, points);
                    break;
                case 10 when code >= 0x40 && CString(d, p + 32, out _) is string family:
                    double h = ToDouble(d, p);
                    if (h == -1)
                        h = ToUInt32(d, p + 8) * (.0254 / 96);
                    if (h is not (> 0 and < 1))
                        continue;
                    font = family;
                    height = h * 1000;
                    style = ToInt32(d, p + 28);
                    i = p + 7;
                    continue;
                case 12 when code >= 0x40 && CString(d, p + 18, out _) is string pen:
                    if (d[p + 3] != 0 || code != 0x3a + 2 * pen.Length)
                        continue;
                    dash = pen switch
                    {
                        "HIDDEN" => "1.27 0.635",
                        "CENTER" or "CHAIN" => "6.35 1.27 1.27 1.27",
                        "PHANTOM" => "6.35 1.27 1.27 1.27 1.27 1.27",
                        _ => null
                    };
                    int rgb = Rgb(d, p);
                    textColor = rgb == 0 ? null : $"#{rgb:x6}";
                    // Ignore sketch status colors unless set explicitly or by a layer.
                    color = ToInt32(d, p + 10) >= 0 || colors.Contains(rgb) ? textColor : null;
                    i = p + 17;
                    continue;
                case 9 when code == 0x3c && p <= d.Length - 16 && d[p + 11] == 0 &&
                    ToInt32(d, p) == -2 && ToInt32(d, p + 4) == 11:
                    cellColor = $"#{Rgb(d, p + 8):x6}";
                    i = p + 15;
                    continue;
                case 19 when code >= 0x40 && Valid(d, p, 3):
                    string lib = CString(d, p + 44, out int next);
                    string symbol = CString(d, next, out int end);
                    if (string.IsNullOrEmpty(lib) || string.IsNullOrEmpty(symbol) || end > d.Length - 4 ||
                        ToUInt32(d, end) > 64)
                        continue;
                    string value = symbol switch { "DIAM" => "Ø", "PM" => "±", "DEG" => "°", _ => null };
                    if (lib == "MOD" && value != null)
                    {
                        yield return new Label(i, cellColor ?? textColor, XY(d, p), value, height, font, style, 0);
                        glyphs = ToInt32(d, end);
                        cellColor = null;
                    }
                    i = end + 3;
                    continue;
                case 18 when code >= 0x40 && Valid(d, p, 3):
                    for (int delta = 36; delta <= 40; delta += 4)
                    {
                        string text = CString(d, p + delta, out int tail);
                        if (text == null || tail > d.Length - 6)
                            continue;
                        int length = ToInt32(d, tail + 2);
                        if (length != 0 && length != text.Length)
                            continue;
                        double angle = delta == 40 ? ToDouble(d, p + 28) : 0;
                        if (!(Math.Abs(angle) <= 2 * Math.PI + 1e-9))
                            angle = 0;
                        item = new Label(i, cellColor ?? textColor, XY(d, p), text.Trim(), height, font, style, angle);
                        cellColor = null;
                        break;
                    }
                    break;
            }
            if (item == null)
                continue;
            if (glyphs > 0 && item is not Label)
                glyphs--;
            else
                yield return item;
            i = p + 7;
        }
    }

    private List<View> ReadViews(byte[] d, int start)
    {
        var views = new List<View>();
        var offsets = new HashSet<int>();

        bool Add(int at, Matrix3D rotation, double minPosition)
        {
            double scale = ToDouble(d, at + 96);
            var pos = XY(d, at + 106, 1);
            if (!(scale is > 0 and < 10000 && pos.X >= minPosition && pos.Y >= minPosition &&
                pos.X < 10 && pos.Y < 10 && Valid(d, at + 72, 3, 10)))
                return false;
            var view = new View(at, rotation, XYZ(d, at + 72), scale, pos);
            if (at + 227 < d.Length)
            {
                view.Mode = d[at + 211];
                view.ShowEdges = !view.Shaded || d[at + 227] == 1;
            }
            if (views.Count >= 4096)
                throw new System.IO.InvalidDataException();
            views.Add(view);
            offsets.Add(at);
            return true;
        }

        static bool Unit(Vector3D v) => Math.Abs(v.LengthSquared - 1) <= 1e-5 &&
            Math.Abs(v.X) <= 1.000001 && Math.Abs(v.Y) <= 1.000001 && Math.Abs(v.Z) <= 1.000001;

        // An orthonormal 3x3 rotation is followed by translation, scale and position.
        for (int i = start; i < d.Length - 122; i++)
        {
            if ((i & 65535) == 0)
                token.ThrowIfCancellationRequested();
            var x = XYZ(d, i);
            if (!Unit(x))
                continue;
            var y = XYZ(d, i + 24);
            if (!Unit(y) || Math.Abs(Vector3D.DotProduct(x, y)) > 1e-5)
                continue;
            var z = XYZ(d, i + 48);
            if (Unit(z) && Math.Abs(Vector3D.DotProduct(x, z)) <= 1e-5 && Math.Abs(Vector3D.DotProduct(y, z)) <= 1e-5)
                Add(i, new Matrix3D(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1), 0);
        }

        // An omitted identity matrix can be recovered from the repeated position
        // in its companion record. Detail views may have a more distant companion.
        var identity = new byte[72];
        foreach (int index in new[] { 0, 32, 64 })
            GetBytes(1d).CopyTo(identity, index);
        foreach (int j in Find(d, identity, start))
        {
            token.ThrowIfCancellationRequested();
            if (j > d.Length - 96)
                break;
            var repeated = XY(d, j + 80, 1);
            for (int i = j - 410; i >= start && i > j - 8192; i--)
            {
                var pos = XY(d, i + 106, 1);
                if (!SamePosition(pos, repeated) || offsets.Contains(i))
                    continue;
                bool near = i == j - 410;
                if (near ? pos.X <= 0 || pos.Y <= 0 :
                    j > d.Length - 112 || Math.Abs(ToDouble(d, j + 104) - ToDouble(d, i + 96)) > 1e-12 ||
                    views.Any(v => SamePosition(v.Position, pos)))
                    continue;
                if (Add(i, Matrix3D.Identity, near ? 0 : -10))
                    break;
            }
        }
        return views.OrderBy(v => v.Offset).ToList();
    }

    private static bool SamePosition(Point a, Point b) =>
        Math.Abs(a.X - b.X) < 1e-9 && Math.Abs(a.Y - b.Y) < 1e-9;
}
