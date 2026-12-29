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
using System.IO;
using System.Threading;
using System.Windows.Media.Media3D;
using static System.BitConverter;
using static System.Math;

namespace QuickLook.Plugin.ImageViewer.Webview.SolidWorks;

internal sealed partial class Drawing
{
    // Faces reference the original vertex buffers until a view actually needs them.
    private sealed class Face(int start, int end, int vertices, int normals)
    {
        public readonly int Start = start, End = end, Vertices = vertices, Normals = normals;
        public int Color;
    }

    private static readonly byte[] Strips = [4, 0, 0, 0, 8, 0, 0, 0, 2, 0, 0, 0];
    private static readonly byte[] Appearance = [1, 0, 0, 0, 255, 255, 255, 255];

    private static bool IsBuffer(byte[] d, int at, int n) =>
        at <= d.Length - 16 - 12 * n && ToInt32(d, at) == 12 && ToInt32(d, at + 4) == 100 &&
        ToInt32(d, at + 8) == 2 && ToInt32(d, at + 12) == n;

    private List<Face> Faces(byte[] d, int start, int end)
    {
        var faces = new List<Face>();
        for (int i = start; i < end - 16; i++)
        {
            int skip = d.AsSpan(i, end - i).IndexOf(Strips);
            if (skip < 0)
                break;
            i += skip;
            token.ThrowIfCancellationRequested();
            if (i > end - 16)
                break;
            int strips = ToInt32(d, i + 12);
            if (strips is < 1 or > 100000 || i + 16 + strips * 4 > end)
                continue;
            int n = 0;
            for (int k = 0; k < strips; k++)
            {
                int length = ToInt32(d, i + 16 + k * 4);
                if (length < 3 || length > d.Length / 12 - n)
                {
                    n = 0;
                    break;
                }
                n += length;
            }
            int buffer = i + 16 + strips * 4;
            if (n == 0 || !IsBuffer(d, buffer, n))
                continue;
            int next = buffer + 16 + 12 * n;
            int normals = IsBuffer(d, next, n) ? next + 16 : 0;
            if (normals != 0)
                next = normals + 12 * n;
            faces.Add(new Face(i, next, buffer + 16, normals));
            i = next - 1;
        }
        return faces;
    }

    private void ReadMeshes(byte[] d, List<(int Offset, string Part)> paths, Dictionary<string, List<Face>> meshes)
    {
        for (int k = 0; k < paths.Count; k++)
        {
            var (start, part) = paths[k];
            if (meshes.ContainsKey(part))
                continue;
            int end = k + 1 < paths.Count ? paths[k + 1].Offset : d.Length;
            var faces = Faces(d, start, end);
            if (faces.Count == 0)
                continue;
            int fallback = 0xc8c8c8;
            foreach (int pos in Find(d, CStringPrefix, start))
            {
                if (pos >= faces[0].Start)
                    break;
                if (!string.IsNullOrEmpty(CString(d, pos, out int tail)) && tail + 4 <= faces[0].Start &&
                    d[tail] is 2 or 3)
                {
                    fallback = Rgb(d, tail + 1);
                    break;
                }
            }

            // A new MFC appearance may be reused by subsequent faces via a tag.
            var known = new Dictionary<int, int>();
            int pending = -1;
            for (int i = 0; i < faces.Count; i++)
            {
                var face = faces[i];
                face.Color = fallback;
                int until = i + 1 < faces.Count ? faces[i + 1].Start : end;
                if (face.End >= until)
                    continue;
                int offset = d.AsSpan(face.End, until - face.End).IndexOf(Appearance);
                if (offset == -1)
                    continue;
                int tagAt = face.End + offset + 8;
                if (tagAt > until - 2)
                    continue;
                int tag = ToUInt16(d, tagAt);
                if (tag is 0 or 0xffff)
                    continue;
                if ((tag & 0x8000) != 0)
                {
                    if (tagAt <= until - 5)
                        face.Color = pending = Rgb(d, tagAt + 2);
                }
                else
                {
                    if (!known.ContainsKey(tag) && pending >= 0)
                        known.Add(tag, pending);
                    pending = -1;
                    if (known.TryGetValue(tag, out int color))
                        face.Color = color;
                }
            }
            meshes.Add(part, faces);
        }
    }

    private static Vector3D Vertex(byte[] data, int offset)
    {
        var p = new Vector3D(ToSingle(data, offset), ToSingle(data, offset + 4), ToSingle(data, offset + 8));
        if (!(p.LengthSquared < 1e12))
            throw new InvalidDataException();
        return p;
    }

    private int _triangleBudget = 1000000;

    private List<Triangle> ProjectMesh(byte[] d, List<Face> faces, View view)
    {
        var mesh = new List<Triangle>();
        foreach (var face in faces)
        {
            int strips = ToInt32(d, face.Start + 12);
            int offset = 0;
            for (int i = 0; i < strips; i++)
            {
                int n = ToInt32(d, face.Start + 16 + i * 4);
                _triangleBudget -= n - 2;
                if (_triangleBudget < 0)
                    throw new InvalidDataException();
                var a = view.Rotation.Transform(Vertex(d, face.Vertices + offset));
                var b = view.Rotation.Transform(Vertex(d, face.Vertices + offset + 12));
                for (int j = 0; j < n - 2; j++, offset += 12)
                {
                    if ((j & 4095) == 0)
                        token.ThrowIfCancellationRequested();
                    var c = view.Rotation.Transform(Vertex(d, face.Vertices + offset + 24));
                    double light = .8;
                    if (view.Shaded && face.Normals != 0)
                    {
                        int p = face.Normals + offset;
                        var normal = Vertex(d, p) + Vertex(d, p + 12) + Vertex(d, p + 24);
                        light = .35 + .65 * Abs(view.Rotation.Transform(normal).Z) / (normal.Length == 0 ? 1 : normal.Length);
                    }
                    int color = Tint(face.Color, light);
                    mesh.Add((j & 1) == 0 ? new Triangle(a, b, c, color) : new Triangle(b, a, c, color));
                    a = b;
                    b = c;
                }
                offset += 24;
            }
        }
        return mesh;
    }

    private static int Tint(int color, double light)
    {
        int Channel(int shift) => (int)Min(255, Round(((color >> shift) & 255) * light)) << shift;
        return Channel(16) | Channel(8) | Channel(0);
    }

    // A uniform grid bounds the number of projected triangles tested at an edge
    // midpoint. The tolerance accounts for chordal error in the display mesh.
    private sealed class DepthGrid
    {
        private const int N = 96;
        private readonly List<Triangle>[,] _cells = new List<Triangle>[N + 1, N + 1];
        private readonly double _x, _y, _step, _epsilon;

        private int Column(double x) => (int)((x - _x) / _step);
        private int Row(double y) => (int)((y - _y) / _step);

        public DepthGrid(List<Triangle> mesh, CancellationToken cancellation)
        {
            var bounds = Rect3D.Empty;
            foreach (var t in mesh)
            {
                bounds.Union((Point3D)t.A);
                bounds.Union((Point3D)t.B);
                bounds.Union((Point3D)t.C);
            }
            _x = bounds.X;
            _y = bounds.Y;
            double size = Max(1e-9, Max(bounds.SizeX, bounds.SizeY));
            _step = size / N;
            _epsilon = .002 * Max(size, bounds.SizeZ);
            int entries = 0;
            foreach (var t in mesh)
            {
                cancellation.ThrowIfCancellationRequested();
                int left = Column(Min(t.A.X, Min(t.B.X, t.C.X)));
                int right = Column(Max(t.A.X, Max(t.B.X, t.C.X)));
                int top = Row(Min(t.A.Y, Min(t.B.Y, t.C.Y)));
                int bottom = Row(Max(t.A.Y, Max(t.B.Y, t.C.Y)));
                entries += (right - left + 1) * (bottom - top + 1);
                if (entries > 8000000)
                    throw new InvalidDataException();
                for (int x = left; x <= right; x++)
                    for (int y = top; y <= bottom; y++)
                        (_cells[x, y] ??= []).Add(t);
            }
        }

        public bool Hidden(Vector3D p)
        {
            int x = Column(p.X), y = Row(p.Y);
            if (x is < 0 or > N || y is < 0 or > N || _cells[x, y] == null)
                return false;
            foreach (var t in _cells[x, y])
            {
                var a = t.A - t.C;
                var b = t.B - t.C;
                var q = p - t.C;
                double d = b.Y * a.X - b.X * a.Y;
                if (Abs(d) < 1e-18)
                    continue;
                double u = (b.Y * q.X - b.X * q.Y) / d;
                double v = (a.X * q.Y - a.Y * q.X) / d;
                double w = 1 - u - v;
                if (Min(u, Min(v, w)) >= -1e-9 && u * t.A.Z + v * t.B.Z + w * t.C.Z > p.Z + _epsilon)
                    return true;
            }
            return false;
        }
    }
}
